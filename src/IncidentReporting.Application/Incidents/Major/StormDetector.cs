using IncidentReporting.Application.Telemetry;
using IncidentReporting.Application.Common.Interfaces;
using IncidentReporting.Application.Common.Interfaces.Repositories;
using IncidentReporting.Application.Common.Settings;
using IncidentReporting.Application.Incidents.Services;
using IncidentReporting.Application.Insights;
using IncidentReporting.Application.Knowledge;
using IncidentReporting.Domain.Entities;
using IncidentReporting.Domain.Enums;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace IncidentReporting.Application.Incidents.Major;

// Turns a wave of similar reports into one major incident: the reports become its children,
// it is assigned and announced once; later reports of the same problem join it automatically
public class StormDetector
{
    private const int DescriptionExcerpt = 1500;

    private readonly IIncidentRepository _incidents;
    private readonly IIncidentService _incidentService;
    private readonly IncidentSimilarity _similarity;
    private readonly IN8nService _events;
    private readonly IKnowledgeIndexQueue? _indexQueue;
    private readonly StormSettings _settings;
    private readonly ILogger<StormDetector> _logger;

    public StormDetector(
        IIncidentRepository incidents,
        IIncidentService incidentService,
        IncidentSimilarity similarity,
        IN8nService events,
        IOptions<StormSettings> settings,
        ILogger<StormDetector> logger,
        IKnowledgeIndexQueue? indexQueue = null)
    {
        _incidents = incidents;
        _incidentService = incidentService;
        _similarity = similarity;
        _events = events;
        _settings = settings.Value;
        _logger = logger;
        _indexQueue = indexQueue;
    }

    // Returns the number of incidents linked to a major incident
    public async Task<int> CheckAsync(DateTime nowUtc, CancellationToken cancellationToken = default)
    {
        if (!_settings.Enabled)
            return 0;

        var open = await _incidents.GetOpenAsync(cancellationToken);
        var since = nowUtc.AddMinutes(-Math.Max(1, _settings.WindowMinutes));
        var candidates = open
            .Where(i => !i.IsMajor && i.ParentIncidentId is null && !i.ExcludedFromStorms
                && i.Source != IncidentSource.Detected && i.CreatedAtUtc >= since)
            .OrderBy(i => i.CreatedAtUtc)
            .ToList();
        if (candidates.Count == 0)
            return 0;

        var majors = open.Where(i => i.IsMajor).ToList();
        // A major incident is described by the reports it already groups, not by its generated text
        var membersOf = majors.ToDictionary(m => m.Id, m => open.Where(i => i.ParentIncidentId == m.Id).Append(m).ToList());
        var vectors = await _similarity.VectorsAsync(candidates.Concat(membersOf.Values.SelectMany(x => x)).Distinct().ToList(), cancellationToken);
        var threshold = _similarity.ClusterThreshold;
        double Sim(Incident a, Incident b) => IncidentSimilarity.Similarity(a, vectors[a.Id], b, vectors[b.Id]);

        var linked = 0;

        // Reports of a problem that already has a major incident join it
        foreach (var candidate in candidates.ToList())
        {
            var best = majors
                .Select(major => (Major: major, Score: membersOf[major.Id].Max(member => Sim(candidate, member))))
                .Where(x => x.Score >= threshold)
                .OrderByDescending(x => x.Score)
                .FirstOrDefault();
            if (best.Major is null)
                continue;

            await LinkAsync(candidate, best.Major, nowUtc, cancellationToken);
            candidates.Remove(candidate);
            linked++;
        }

        // The rest are grouped; a big enough group from several people is a wave
        var clusters = new List<List<Incident>>();
        foreach (var candidate in candidates)
        {
            var cluster = clusters.FirstOrDefault(c => c.Any(member => Sim(candidate, member) >= threshold));
            if (cluster is null) clusters.Add(new List<Incident> { candidate });
            else cluster.Add(candidate);
        }

        foreach (var cluster in clusters)
        {
            var reporters = cluster.Select(i => i.CreatedByUserId).Distinct().Count();
            if (cluster.Count < Math.Max(2, _settings.MinIncidents) || reporters < Math.Max(1, _settings.MinReporters))
                continue;

            var major = await CreateMajorAsync(cluster, reporters, nowUtc, cancellationToken);
            linked += cluster.Count;
            AppMetrics.MajorIncidents.Add(1);

            var assigned = await _incidentService.AutoAssignAsync(major.Id, cancellationToken);
            var dto = assigned.Data ?? (await _incidentService.GetByIdAsync(major.Id, cancellationToken)).Data;
            if (dto is not null)
                await _events.NotifyMajorIncidentAsync(dto, cluster.Count, reporters, cancellationToken);
            _indexQueue?.EnqueueIncident(major.Id);
        }

        return linked;
    }

    private async Task<Incident> CreateMajorAsync(List<Incident> cluster, int reporters, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var seed = cluster[0];
        var excerpt = seed.Description.Length > DescriptionExcerpt ? seed.Description[..DescriptionExcerpt] + "..." : seed.Description;
        var major = new Incident
        {
            Id = Guid.NewGuid(),
            Title = Truncate($"Major incident: {seed.Title}", 200),
            Description = Truncate(
                $"Detected automatically: {cluster.Count} similar reports from {reporters} people between " +
                $"{cluster.Min(i => i.CreatedAtUtc):HH:mm} and {cluster.Max(i => i.CreatedAtUtc):HH:mm} UTC." +
                $"{Environment.NewLine}{Environment.NewLine}First report: {excerpt}", 4000),
            // Several people affected: never below High
            Priority = (IncidentPriority)Math.Max((int)IncidentPriority.High, cluster.Max(i => (int)i.Priority)),
            Category = cluster.GroupBy(i => i.Category).OrderByDescending(g => g.Count()).First().Key,
            Status = IncidentStatus.New,
            // No person created it
            CreatedByUserId = Guid.Empty,
            Source = IncidentSource.Detected,
            IsMajor = true,
            CreatedAtUtc = nowUtc
        };
        major.Histories.Add(new IncidentHistory
        {
            Id = Guid.NewGuid(),
            IncidentId = major.Id,
            Action = IncidentHistoryAction.MajorIncidentDetected,
            Description = $"Wave detected: {cluster.Count} similar reports from {reporters} people in {Math.Max(1, _settings.WindowMinutes)} minutes. They are linked to this incident and will be resolved with it.",
            NewValue = cluster.Count.ToString(),
            ChangedByUserId = null,
            CreatedAtUtc = nowUtc
        });

        await _incidents.AddAsync(major, cancellationToken);
        foreach (var child in cluster)
            await LinkAsync(child, major, nowUtc, cancellationToken, announceOnMajor: false);

        _logger.LogWarning("Major incident {MajorId} created for a wave of {Count} reports from {Reporters} people.", major.Id, cluster.Count, reporters);
        return major;
    }

    private async Task LinkAsync(Incident child, Incident major, DateTime nowUtc, CancellationToken cancellationToken, bool announceOnMajor = true)
    {
        child.ParentIncidentId = major.Id;
        child.UpdatedAtUtc = nowUtc;
        child.Histories.Add(new IncidentHistory
        {
            Id = Guid.NewGuid(),
            IncidentId = child.Id,
            Action = IncidentHistoryAction.LinkedToMajorIncident,
            Description = $"Linked to major incident #{major.Id.ToString()[..8]}: the same problem was reported by several people.",
            NewValue = major.Id.ToString(),
            ChangedByUserId = null,
            CreatedAtUtc = nowUtc
        });
        await _incidents.UpdateAsync(child, cancellationToken);

        if (announceOnMajor)
        {
            major.Histories.Add(new IncidentHistory
            {
                Id = Guid.NewGuid(),
                IncidentId = major.Id,
                Action = IncidentHistoryAction.LinkedToMajorIncident,
                Description = $"Another report joined this incident: #{child.Id.ToString()[..8]} {Truncate(child.Title, 120)}.",
                NewValue = child.Id.ToString(),
                ChangedByUserId = null,
                CreatedAtUtc = nowUtc
            });
            await _incidents.UpdateAsync(major, cancellationToken);
        }
    }

    private static string Truncate(string text, int max) => text.Length > max ? text[..max] : text;
}
