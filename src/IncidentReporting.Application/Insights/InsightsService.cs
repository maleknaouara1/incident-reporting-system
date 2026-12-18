using IncidentReporting.Application.Common.Interfaces.Repositories;
using IncidentReporting.Application.Common.Models;
using IncidentReporting.Application.Common.Settings;
using IncidentReporting.Application.Incidents.Sla;
using IncidentReporting.Application.Insights.Dtos;
using IncidentReporting.Application.Knowledge;
using IncidentReporting.Domain.Entities;
using IncidentReporting.Domain.Enums;
using Microsoft.Extensions.Options;

namespace IncidentReporting.Application.Insights;

public class InsightsService
{
    private const int MaxTopicIncidents = 300;
    private const int TopicCount = 6;

    // Words too common in incident reports to name a topic
    private static readonly HashSet<string> GenericTokens = new(StringComparer.Ordinal)
    {
        "down", "error", "login", "app", "slow", "locked", "incident", "problem", "probleme", "issue", "user", "utilisateur",
        "since", "plus", "work", "fonctionne", "marche", "impossible", "test", "major", "website",
        "recoit", "recevoir", "receive", "aucun", "aucune", "toute", "tout", "equipe", "team", "service", "minute", "minutes",
        "heure", "heures", "heur", "minut", "hour", "hours", "every", "chaque", "personne", "everyone", "nobody", "touche", "touchee"
    };

    private readonly IIncidentRepository _incidents;
    private readonly IncidentSimilarity _similarity;
    private readonly ExternalSignalService _signals;
    private readonly SlaSettings _sla;

    public InsightsService(IIncidentRepository incidents, IncidentSimilarity similarity, ExternalSignalService signals, IOptions<SlaSettings> sla)
    {
        _incidents = incidents;
        _similarity = similarity;
        _signals = signals;
        _sla = sla.Value;
    }

    public async Task<TrendsDto> GetTrendsAsync(int days, CancellationToken cancellationToken = default)
    {
        days = Math.Clamp(days <= 0 ? 30 : days, 7, 365);
        var now = DateTime.UtcNow;
        var from = now.Date.AddDays(-(days - 1));
        var previousFrom = from.AddDays(-days);

        var current = await _incidents.GetCreatedBetweenAsync(from, now.AddMinutes(1), cancellationToken);
        var previous = await _incidents.GetCreatedBetweenAsync(previousFrom, from, cancellationToken);
        var resolved = (await _incidents.GetResolvedBetweenAsync(from, now.AddMinutes(1), cancellationToken)).Where(i => !i.IsMajor).ToList();

        // Major incidents group other reports: counted apart so nothing is counted twice
        var reports = current.Where(i => !i.IsMajor).ToList();
        var previousReports = previous.Where(i => !i.IsMajor).ToList();

        return new TrendsDto
        {
            Days = days,
            FromUtc = from,
            Created = reports.Count,
            Resolved = resolved.Count,
            CreatedChangePercent = previousReports.Count == 0 ? null : Math.Round((reports.Count - previousReports.Count) * 100.0 / previousReports.Count, 1),
            MeanHoursToResolve = resolved.Count == 0 ? null : Math.Round(resolved.Average(i => (i.ResolvedAtUtc!.Value - i.CreatedAtUtc).TotalHours), 1),
            SlaResponseCompliance = Compliance(reports, now, response: true),
            SlaResolutionCompliance = Compliance(reports, now, response: false),
            Daily = Enumerable.Range(0, days).Select(offset =>
            {
                var day = from.AddDays(offset);
                return new DailyCountDto
                {
                    Date = DateOnly.FromDateTime(day),
                    Created = reports.Count(i => i.CreatedAtUtc.Date == day),
                    Resolved = resolved.Count(i => i.ResolvedAtUtc!.Value.Date == day)
                };
            }).ToList(),
            Categories = Enum.GetValues<IncidentCategory>()
                .Select(c => new CategoryTrendDto
                {
                    Category = c,
                    Count = reports.Count(i => i.Category == c),
                    PreviousCount = previousReports.Count(i => i.Category == c)
                })
                .Where(c => c.Count > 0 || c.PreviousCount > 0)
                .OrderByDescending(c => c.Count).ThenByDescending(c => c.PreviousCount)
                .ToList(),
            ResolutionByPriority = Enum.GetValues<IncidentPriority>().OrderByDescending(p => p)
                .Select(p =>
                {
                    var group = resolved.Where(i => i.Priority == p).ToList();
                    return new PriorityResolutionDto
                    {
                        Priority = p,
                        Resolved = group.Count,
                        MeanHours = group.Count == 0 ? null : Math.Round(group.Average(i => (i.ResolvedAtUtc!.Value - i.CreatedAtUtc).TotalHours), 1)
                    };
                }).ToList(),
            Topics = await TopicsAsync(reports, now, days, cancellationToken),
            MajorIncidents = current.Where(i => i.IsMajor).OrderByDescending(i => i.CreatedAtUtc).Take(10).Select(Summary).ToList()
        };
    }

    public async Task<ApiResponse<RelatedIncidentsDto>> GetRelatedAsync(Guid incidentId, CancellationToken cancellationToken = default)
    {
        var incident = await _incidents.GetByIdAsync(incidentId, cancellationToken);
        if (incident is null)
            return new ApiResponse<RelatedIncidentsDto> { Success = false, Message = "Incident not found.", Errors = new List<string> { "No incident exists with the provided id." } };

        var parent = incident.ParentIncidentId is Guid parentId ? await _incidents.GetByIdAsync(parentId, cancellationToken) : null;
        var children = incident.IsMajor ? await _incidents.GetChildrenAsync(incident.Id, cancellationToken) : new List<Incident>();

        return new ApiResponse<RelatedIncidentsDto>
        {
            Success = true,
            Message = "Related incidents retrieved.",
            Data = new RelatedIncidentsDto
            {
                Parent = parent is null ? null : Summary(parent),
                Children = children.OrderBy(c => c.CreatedAtUtc).Select(Summary).ToList(),
                ExternalSignals = await _signals.GetRelatedAsync(incident, cancellationToken)
            }
        };
    }

    // Share of incidents that met the target, among those where it is decided (done, or overdue)
    private double? Compliance(List<Incident> incidents, DateTime now, bool response)
    {
        var decided = 0;
        var met = 0;
        foreach (var incident in incidents)
        {
            var state = SlaPolicy.Evaluate(incident, _sla, now);
            if (state is null) return null;

            var done = response ? (incident.FirstRespondedAtUtc ?? incident.ResolvedAtUtc) is not null : incident.ResolvedAtUtc is not null;
            var breached = response ? state.ResponseBreached : state.ResolutionBreached;
            if (!done && !breached) continue;

            decided++;
            if (!breached) met++;
        }
        return decided == 0 ? null : Math.Round((double)met / decided, 3);
    }

    // Recurring problems: incidents grouped by meaning, named by their most frequent words
    private async Task<List<TopicDto>> TopicsAsync(List<Incident> reports, DateTime now, int days, CancellationToken cancellationToken)
    {
        var sample = reports.OrderByDescending(i => i.CreatedAtUtc).Take(MaxTopicIncidents).ToList();
        if (sample.Count < 2)
            return new List<TopicDto>();

        var vectors = await _similarity.VectorsAsync(sample, cancellationToken);
        var threshold = _similarity.TopicThreshold;
        var clusters = new List<List<Incident>>();
        foreach (var incident in sample.OrderBy(i => i.CreatedAtUtc))
        {
            var cluster = clusters.FirstOrDefault(c =>
                IncidentSimilarity.Similarity(incident, vectors[incident.Id], c[0], vectors[c[0].Id]) >= threshold);
            if (cluster is null) clusters.Add(new List<Incident> { incident });
            else cluster.Add(incident);
        }

        var recentSince = now.AddDays(-7);
        return clusters
            .Where(c => c.Count >= 2)
            .Select(c =>
            {
                var recent = c.Count(i => i.CreatedAtUtc >= recentSince);
                return new TopicDto
                {
                    Label = Label(c),
                    Count = c.Count,
                    Recent = recent,
                    Emerging = days > 7 && recent >= 2 && recent >= c.Count * 0.6,
                    Examples = c.OrderByDescending(i => i.CreatedAtUtc).Take(3).Select(Summary).ToList()
                };
            })
            .OrderByDescending(t => t.Count).ThenByDescending(t => t.Recent)
            .Take(TopicCount)
            .ToList();
    }

    private static string Label(List<Incident> cluster)
    {
        var words = cluster
            // The email-intake signature (sender, date) is not part of the problem
            .SelectMany(i => TextTokenizer.Tokens(IncidentSimilarity.Text(i)).Distinct())
            .Where(t => t.Length >= 3 && !GenericTokens.Contains(t) && !t.Any(char.IsDigit))
            .GroupBy(t => t)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key)
            .Take(3)
            .Select(g => g.Key)
            .ToList();
        return words.Count > 0 ? string.Join(" · ", words) : cluster[0].Title;
    }

    public static IncidentSummaryDto Summary(Incident incident) => new()
    {
        Id = incident.Id,
        Title = incident.Title,
        Priority = incident.Priority,
        Status = incident.Status,
        Category = incident.Category,
        CreatedByUserId = incident.CreatedByUserId,
        CreatedAtUtc = incident.CreatedAtUtc
    };
}
