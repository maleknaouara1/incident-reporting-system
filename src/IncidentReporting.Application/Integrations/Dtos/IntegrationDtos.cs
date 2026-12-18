using IncidentReporting.Domain.Enums;

namespace IncidentReporting.Application.Integrations.Dtos;

public class AutomationStatusDto
{
    public bool Enabled { get; set; }
    public bool WebhookConfigured { get; set; }
    public bool SigningConfigured { get; set; }
    public bool InboundKeyConfigured { get; set; }
    public DateTime SinceUtc { get; set; }
    public int Pending { get; set; }
    public int Delivered { get; set; }
    public int Failed { get; set; }
    public DateTime? LastDeliveredAtUtc { get; set; }
    public List<IntegrationEventSummaryDto> Recent { get; set; } = new();
}

public class IntegrationEventSummaryDto
{
    public Guid Id { get; set; }
    public string Type { get; set; } = string.Empty;
    public Guid? IncidentId { get; set; }
    public DateTime OccurredAtUtc { get; set; }
    // "pending", "delivered" or "failed"
    public string State { get; set; } = string.Empty;
    public int Attempts { get; set; }
    public DateTime? NextAttemptAtUtc { get; set; }
    public int? LastStatusCode { get; set; }
    public string? LastError { get; set; }
}

public class DigestDto
{
    public DateTime GeneratedAtUtc { get; set; }
    public int PeriodHours { get; set; }
    public int Created { get; set; }
    public int Resolved { get; set; }
    public int Open { get; set; }
    public int Unassigned { get; set; }
    public Dictionary<string, int> OpenByPriority { get; set; } = new();
    public Dictionary<string, int> OpenByCategory { get; set; } = new();
    public List<DigestIncidentDto> SlaBreached { get; set; } = new();
    public List<DigestIncidentDto> OldestUnassigned { get; set; } = new();
    public string AppUrl { get; set; } = string.Empty;
}

public class DigestIncidentDto
{
    public Guid Id { get; set; }
    public string Reference { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    // Names, not numbers: read by people in chat messages
    public string Priority { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; }
    public string Url { get; set; } = string.Empty;
}

public class AutomationNoteRequest
{
    // What the automation did, e.g. "Alert sent to Slack and Telegram"
    public string Message { get; set; } = string.Empty;
}
