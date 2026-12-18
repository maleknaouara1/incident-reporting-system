using IncidentReporting.Domain.Enums;

namespace IncidentReporting.Application.Insights.Dtos;

public class IncidentSummaryDto
{
    public Guid Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public IncidentPriority Priority { get; set; }
    public IncidentStatus Status { get; set; }
    public IncidentCategory Category { get; set; }
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

public class RelatedIncidentsDto
{
    public IncidentSummaryDto? Parent { get; set; }
    public List<IncidentSummaryDto> Children { get; set; } = new();
    // Outside events active when the incident was reported and naming what it mentions
    public List<ExternalSignalDto> ExternalSignals { get; set; } = new();
}

public class ExternalSignalDto
{
    public Guid Id { get; set; }
    public ExternalSignalKind Kind { get; set; }
    public string Source { get; set; } = string.Empty;
    public string ExternalKey { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string Severity { get; set; } = string.Empty;
    public string? Url { get; set; }
    public List<string> Components { get; set; } = new();
    public bool Relevant { get; set; }
    public DateTime StartedAtUtc { get; set; }
    public DateTime? ResolvedAtUtc { get; set; }
}

public class ExternalSignalBatchRequest
{
    public string Source { get; set; } = string.Empty;
    public ExternalSignalKind Kind { get; set; }

    // true: the list is everything currently active for this source; others get resolved
    public bool ReplaceActive { get; set; }

    public List<ExternalSignalItem> Signals { get; set; } = new();
}

public class ExternalSignalItem
{
    public string ExternalKey { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string Severity { get; set; } = string.Empty;
    public string? Url { get; set; }
    public List<string> Components { get; set; } = new();
    public DateTime? StartedAtUtc { get; set; }
    public DateTime? ResolvedAtUtc { get; set; }
}

public class ExternalSignalBatchResult
{
    public int Created { get; set; }
    public int Updated { get; set; }
    public int Resolved { get; set; }
    public int Alerted { get; set; }
}

public class WatchDto
{
    public List<ExternalSignalDto> ProviderIncidents { get; set; } = new();
    public List<ExternalSignalDto> Vulnerabilities { get; set; } = new();
    public List<string> TechnologyWatchlist { get; set; } = new();
}

public class TrendsDto
{
    public int Days { get; set; }
    public DateTime FromUtc { get; set; }
    public int Created { get; set; }
    public int Resolved { get; set; }
    // Change against the previous period of the same length, in percent (null without data)
    public double? CreatedChangePercent { get; set; }
    public double? MeanHoursToResolve { get; set; }
    public double? SlaResponseCompliance { get; set; }
    public double? SlaResolutionCompliance { get; set; }
    public List<DailyCountDto> Daily { get; set; } = new();
    public List<CategoryTrendDto> Categories { get; set; } = new();
    public List<PriorityResolutionDto> ResolutionByPriority { get; set; } = new();
    public List<TopicDto> Topics { get; set; } = new();
    public List<IncidentSummaryDto> MajorIncidents { get; set; } = new();
}

public class DailyCountDto
{
    public DateOnly Date { get; set; }
    public int Created { get; set; }
    public int Resolved { get; set; }
}

public class CategoryTrendDto
{
    public IncidentCategory Category { get; set; }
    public int Count { get; set; }
    public int PreviousCount { get; set; }
}

public class PriorityResolutionDto
{
    public IncidentPriority Priority { get; set; }
    public int Resolved { get; set; }
    public double? MeanHours { get; set; }
}

// A recurring problem: similar incidents grouped by meaning
public class TopicDto
{
    public string Label { get; set; } = string.Empty;
    public int Count { get; set; }
    // Of which in the last 7 days
    public int Recent { get; set; }
    public bool Emerging { get; set; }
    public List<IncidentSummaryDto> Examples { get; set; } = new();
}
