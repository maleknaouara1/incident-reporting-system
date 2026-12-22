using System.Text;
using IncidentReporting.Application.AI.Safety;
using IncidentReporting.Application.Common.Interfaces.Repositories;
using IncidentReporting.Application.Common.Settings;
using IncidentReporting.Application.Incidents.Sla;
using IncidentReporting.Domain.Entities;
using IncidentReporting.Domain.Enums;
using Microsoft.Extensions.Options;

namespace IncidentReporting.Application.Copilot;

public sealed record TimelineEntry(DateTime AtUtc, string Text);

// Facts about an incident, computed from the data (never by a model): what the copilot and the
// drafts are grounded on. Personal data is masked before anything is sent to a model.
public sealed class IncidentFacts
{
    public required Incident Incident { get; init; }
    public string Reference => Incident.Id.ToString()[..8];
    public string? AssigneeName { get; init; }
    public string ReporterLabel { get; init; } = string.Empty;
    public List<TimelineEntry> Timeline { get; init; } = new();
    public List<string> Comments { get; init; } = new();
    public int GroupedReports { get; init; }
    public SlaState? Sla { get; init; }
    public TimeSpan? TimeToResolve => Incident.ResolvedAtUtc - Incident.CreatedAtUtc;
}

public class IncidentContextBuilder
{
    private const int MaxTimeline = 20;
    private const int MaxComments = 10;

    private readonly IIncidentRepository _incidents;
    private readonly IUserRepository _users;
    private readonly SlaSettings _sla;

    public IncidentContextBuilder(IIncidentRepository incidents, IUserRepository users, IOptions<SlaSettings> sla)
    {
        _incidents = incidents;
        _users = users;
        _sla = sla.Value;
    }

    public async Task<IncidentFacts?> BuildAsync(Guid incidentId, CancellationToken cancellationToken)
    {
        var incident = await _incidents.GetByIdAsync(incidentId, cancellationToken);
        if (incident is null)
            return null;

        var names = (await _users.GetAllAsync(cancellationToken)).ToDictionary(u => u.Id, u => u.FullName);
        string Name(Guid? id) => id is null ? "the system" : id == Guid.Empty ? "the system" : names.TryGetValue(id.Value, out var n) ? n : "a user";

        var history = await _incidents.GetHistoryByIncidentIdAsync(incident.Id, cancellationToken);
        var children = incident.IsMajor ? await _incidents.GetChildrenAsync(incident.Id, cancellationToken) : new List<Incident>();

        return new IncidentFacts
        {
            Incident = incident,
            AssigneeName = incident.AssignedToUserId is Guid a ? Name(a) : null,
            ReporterLabel = incident.CreatedByUserId == Guid.Empty ? "the system (wave detection)" : Name(incident.CreatedByUserId),
            Timeline = history
                .OrderBy(h => h.CreatedAtUtc)
                .TakeLast(MaxTimeline)
                .Select(h => new TimelineEntry(h.CreatedAtUtc, Describe(h, Name)))
                .ToList(),
            Comments = incident.Comments
                .OrderBy(c => c.CreatedAtUtc)
                .TakeLast(MaxComments)
                .Select(c => $"{c.CreatedAtUtc:yyyy-MM-dd HH:mm} {Name(c.AuthorUserId)}: {c.Message}")
                .ToList(),
            GroupedReports = children.Count,
            Sla = SlaPolicy.Evaluate(incident, _sla, DateTime.UtcNow)
        };
    }

    // The incident as data for a model: wrapped in tags, personal data masked, tags inside neutralized
    public static string ToPrompt(IncidentFacts facts)
    {
        var i = facts.Incident;
        var builder = new StringBuilder();
        builder.AppendLine($"Reference: #{facts.Reference}");
        builder.AppendLine($"Title: {i.Title}");
        builder.AppendLine($"Status: {i.Status} · Priority: {i.Priority} · Category: {i.Category} · Source: {i.Source}");
        builder.AppendLine($"Reported: {i.CreatedAtUtc:yyyy-MM-dd HH:mm} UTC by {facts.ReporterLabel} · Assigned to: {facts.AssigneeName ?? "nobody"}");
        if (facts.Sla is { } sla)
            builder.AppendLine($"SLA: response due {sla.ResponseDueAtUtc:yyyy-MM-dd HH:mm} ({(sla.ResponseBreached ? "missed" : "ok")}), resolution due {sla.ResolutionDueAtUtc:yyyy-MM-dd HH:mm} ({(sla.ResolutionBreached ? "missed" : "ok")})");
        if (i.IsMajor) builder.AppendLine($"Major incident grouping {facts.GroupedReports} reports.");
        if (i.ParentIncidentId is Guid parent) builder.AppendLine($"Part of major incident #{parent.ToString()[..8]}.");
        builder.AppendLine("Description:");
        builder.AppendLine(Truncate(i.Description, 3000));
        if (!string.IsNullOrWhiteSpace(i.ResolutionNotes))
            builder.AppendLine($"Resolution notes: {i.ResolutionNotes}");
        if (facts.Comments.Count > 0)
        {
            builder.AppendLine("Comments:");
            facts.Comments.ForEach(c => builder.AppendLine("- " + Truncate(c, 500)));
        }
        builder.AppendLine("History:");
        facts.Timeline.ForEach(t => builder.AppendLine($"- {t.AtUtc:yyyy-MM-dd HH:mm} {t.Text}"));

        var text = PiiRedactor.Redact(builder.ToString())
            .Replace("<incident>", "", StringComparison.OrdinalIgnoreCase)
            .Replace("</incident>", "", StringComparison.OrdinalIgnoreCase);
        return $"<incident>\n{text}</incident>";
    }

    public static bool HasInjection(IncidentFacts facts) =>
        PromptInjectionDetector.LooksLikeInjection($"{facts.Incident.Title}\n{facts.Incident.Description}\n{string.Join("\n", facts.Comments)}");

    private static string Describe(IncidentHistory h, Func<Guid?, string> name)
    {
        var who = h.ChangedByUserId is Guid id ? $" by {name(id)}" : "";
        return h.Action switch
        {
            IncidentHistoryAction.Created => $"Reported{who}",
            IncidentHistoryAction.Assigned => h.ChangedByUserId is null ? h.Description ?? "Assigned" : $"Assigned to {name(Guid.TryParse(h.NewValue, out var a) ? a : null)}{who}",
            IncidentHistoryAction.StatusChanged => $"Status {h.OldValue} -> {h.NewValue}{who}",
            IncidentHistoryAction.CommentAdded => $"Comment{who}",
            _ => (h.Description ?? h.Action.ToString()) + who
        };
    }

    private static string Truncate(string text, int max) => text.Length > max ? text[..max] + "..." : text;
}
