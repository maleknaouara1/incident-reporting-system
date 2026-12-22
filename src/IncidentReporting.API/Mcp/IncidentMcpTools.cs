using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using IncidentReporting.Application.AI.Safety;
using IncidentReporting.Application.Incidents.Dtos;
using IncidentReporting.Application.Incidents.Services;
using IncidentReporting.Application.Insights;
using IncidentReporting.Application.Knowledge;
using IncidentReporting.Domain.Enums;
using ModelContextProtocol.Server;

namespace IncidentReporting.API.Mcp;

// Read-only tools for AI assistants. Every result is masked for personal data and every call is logged.
[McpServerToolType]
public sealed class IncidentMcpTools
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        // Read by an AI assistant, never put in a web page
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly IIncidentService _incidents;
    private readonly IKnowledgeSearchService _knowledge;
    private readonly InsightsService _insights;
    private readonly ExternalSignalService _signals;
    private readonly ILogger<IncidentMcpTools> _logger;

    public IncidentMcpTools(IIncidentService incidents, IKnowledgeSearchService knowledge, InsightsService insights, ExternalSignalService signals, ILogger<IncidentMcpTools> logger)
    {
        _incidents = incidents;
        _knowledge = knowledge;
        _insights = insights;
        _signals = signals;
        _logger = logger;
    }

    [McpServerTool(Name = "search_incidents", ReadOnly = true, OpenWorld = false)]
    [Description("List incidents, newest first. Filter by words in the title or description, status (New, Assigned, InProgress, Resolved, Closed) and priority (Low, Medium, High, Critical).")]
    public async Task<string> SearchIncidents(
        [Description("Words to look for, e.g. 'VPN' or an error code")] string? query = null,
        [Description("New, Assigned, InProgress, Resolved or Closed")] string? status = null,
        [Description("Low, Medium, High or Critical")] string? priority = null,
        [Description("At most 50")] int limit = 10,
        CancellationToken cancellationToken = default)
    {
        Audit("search_incidents", query);
        var request = new GetIncidentsRequest
        {
            Search = query,
            Status = Enum.TryParse<IncidentStatus>(status, true, out var s) ? s : null,
            Priority = Enum.TryParse<IncidentPriority>(priority, true, out var p) ? p : null,
            PageSize = Math.Clamp(limit, 1, 50)
        };
        var page = (await _incidents.GetAllAsync(request, cancellationToken)).Data;
        return Serialize(new
        {
            total = page?.TotalCount ?? 0,
            incidents = page?.Items.Select(Summary)
        });
    }

    [McpServerTool(Name = "get_incident", ReadOnly = true, OpenWorld = false)]
    [Description("Everything about one incident: description, status, SLA, resolution, comments, history, major incident links and outside events.")]
    public async Task<string> GetIncident(
        [Description("The incident id (a GUID)")] string id,
        CancellationToken cancellationToken = default)
    {
        Audit("get_incident", id);
        if (!Guid.TryParse(id, out var incidentId))
            return Serialize(new { error = "The id must be a GUID; use search_incidents to find it." });

        var incident = (await _incidents.GetByIdAsync(incidentId, cancellationToken)).Data;
        if (incident is null)
            return Serialize(new { error = "Incident not found." });

        var timeline = (await _incidents.GetTimelineAsync(incidentId, cancellationToken)).Data ?? new();
        var related = (await _insights.GetRelatedAsync(incidentId, cancellationToken)).Data;
        return Serialize(new
        {
            incident = Summary(incident),
            description = PiiRedactor.Redact(incident.Description),
            resolutionNotes = incident.ResolutionNotes is null ? null : PiiRedactor.Redact(incident.ResolutionNotes),
            sla = new { incident.SlaResponseDueAtUtc, incident.SlaResolutionDueAtUtc, incident.SlaResponseBreached, incident.SlaResolutionBreached },
            comments = incident.Comments.OrderBy(c => c.CreatedAtUtc).TakeLast(10).Select(c => new { c.CreatedAtUtc, message = PiiRedactor.Redact(c.Message) }),
            history = timeline.OrderBy(h => h.CreatedAtUtc).TakeLast(20).Select(h => new { h.CreatedAtUtc, action = h.Action.ToString(), description = h.Description is null ? null : PiiRedactor.Redact(h.Description) }),
            parent = related?.Parent?.Id,
            groupedReports = related?.Children.Select(c => new { c.Id, c.Title, c.Status }),
            outsideEvents = related?.ExternalSignals.Select(s => new { s.Source, s.Title, s.Severity, s.StartedAtUtc, s.ResolvedAtUtc, s.Url })
        });
    }

    [McpServerTool(Name = "search_knowledge", ReadOnly = true, OpenWorld = false)]
    [Description("Search solved incidents and team articles by meaning (symptom, error message). Returns how similar problems were fixed.")]
    public async Task<string> SearchKnowledge(
        [Description("A symptom or error message")] string query,
        [Description("At most 10")] int limit = 5,
        CancellationToken cancellationToken = default)
    {
        Audit("search_knowledge", query);
        var results = await _knowledge.SearchAsync(query, Math.Clamp(limit, 1, 10), cancellationToken);
        return Serialize(results.Select(r => new
        {
            kind = r.SourceType == KnowledgeSourceType.Article ? "article" : "incident",
            id = r.SourceId,
            r.Title,
            snippet = PiiRedactor.Redact(r.Snippet),
            resolution = r.Resolution is null ? null : PiiRedactor.Redact(r.Resolution),
            similarity = r.Score
        }));
    }

    [McpServerTool(Name = "get_trends", ReadOnly = true, OpenWorld = false)]
    [Description("Incident trends over a period: counts, change, time to resolve, SLA compliance, categories, recurring problems, major incidents.")]
    public async Task<string> GetTrends(
        [Description("Period in days, 7 to 365")] int days = 30,
        CancellationToken cancellationToken = default)
    {
        Audit("get_trends", days.ToString());
        var t = await _insights.GetTrendsAsync(days, cancellationToken);
        return Serialize(new
        {
            t.Days, t.Created, t.Resolved, t.CreatedChangePercent, t.MeanHoursToResolve, t.SlaResponseCompliance, t.SlaResolutionCompliance,
            categories = t.Categories, resolutionByPriority = t.ResolutionByPriority,
            topics = t.Topics.Select(x => new { x.Label, x.Count, x.Recent, x.Emerging }),
            majorIncidents = t.MajorIncidents.Select(m => new { m.Id, m.Title, m.Status })
        });
    }

    [McpServerTool(Name = "get_outside_watch", ReadOnly = true, OpenWorld = false)]
    [Description("Provider outages in progress (status pages) and recently exploited vulnerabilities, those matching the company's technologies first.")]
    public async Task<string> GetOutsideWatch(CancellationToken cancellationToken = default)
    {
        Audit("get_outside_watch", null);
        var watch = await _signals.GetWatchAsync(cancellationToken);
        return Serialize(new
        {
            providerIncidents = watch.ProviderIncidents.Select(s => new { s.Source, s.Title, s.Severity, s.StartedAtUtc, s.Url, s.Relevant }),
            vulnerabilities = watch.Vulnerabilities.Take(20).Select(s => new { s.ExternalKey, s.Title, s.Severity, s.StartedAtUtc, s.Url, s.Relevant }),
            watch.TechnologyWatchlist
        });
    }

    private static object Summary(IncidentDto i) => new
    {
        i.Id,
        reference = i.Id.ToString()[..8],
        title = PiiRedactor.Redact(i.Title),
        i.Status,
        i.Priority,
        i.Category,
        i.Source,
        i.IsMajor,
        i.ParentIncidentId,
        assigned = i.AssignedToUserId is not null,
        i.CreatedAtUtc,
        i.ResolvedAtUtc
    };

    private void Audit(string tool, string? argument) =>
        _logger.LogInformation("MCP tool {Tool} called ({Argument}).", tool, argument is null ? "-" : argument.Length > 80 ? argument[..80] : argument);

    private static string Serialize(object value) => JsonSerializer.Serialize(value, Json);
}
