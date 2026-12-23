using IncidentReporting.Domain.Enums;

namespace IncidentReporting.Domain.Entities;

public class Incident
{
    public Guid Id { get; set; }

    public string Title { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    public IncidentPriority Priority { get; set; }

    public IncidentStatus Status { get; set; }

    public IncidentCategory Category { get; set; }

    public Guid CreatedByUserId { get; set; }

    public Guid? AssignedToUserId { get; set; }

    public IncidentSource Source { get; set; } = IncidentSource.Manual;

    public string? SourceMessageId { get; set; }

    // A major incident groups a wave of reports about the same problem (its children)
    public bool IsMajor { get; set; }

    public Guid? ParentIncidentId { get; set; }

    // Detached from a major incident by staff: never grouped automatically again
    public bool ExcludedFromStorms { get; set; }

    // Personal data was masked by the retention policy
    public DateTime? AnonymizedAtUtc { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime? UpdatedAtUtc { get; set; }

    public DateTime? ResolvedAtUtc { get; set; }

    // First time someone started working on it (moved to In Progress): the SLA response time
    public DateTime? FirstRespondedAtUtc { get; set; }

    // When each SLA target was found missed (set once, so a breach is reported once)
    public DateTime? SlaResponseBreachedAtUtc { get; set; }

    public DateTime? SlaResolutionBreachedAtUtc { get; set; }

    public DateTime? ClosedAtUtc { get; set; }

    // What fixed it, written when the incident is resolved; feeds the knowledge base
    public string? ResolutionNotes { get; set; }

    // AI fields
    public string? AiSummary { get; set; }

    public string? AiSuggestedResolution { get; set; }

    public double? AiConfidenceScore { get; set; }

    // Navigation
    public List<IncidentComment> Comments { get; set; } = new();
    public List<IncidentHistory> Histories { get; set; } = new();
    public List<IncidentAttachment> Attachments { get; set; } = new();
}