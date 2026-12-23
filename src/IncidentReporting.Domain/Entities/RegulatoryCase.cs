namespace IncidentReporting.Domain.Entities;

// NIS2 (directive 2022/2555, article 23) follow-up of an incident declared significant.
// The application tracks deadlines and proofs; people send the notifications to the authority.
public class RegulatoryCase
{
    public Guid Id { get; set; }

    public Guid IncidentId { get; set; }

    // When the organisation became aware that the incident is significant: starts every deadline
    public DateTime AwareAtUtc { get; set; }

    public string Reason { get; set; } = string.Empty;

    public Guid DeclaredByUserId { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime? EarlyWarningSentAtUtc { get; set; }
    public string? EarlyWarningReference { get; set; }

    public DateTime? NotificationSentAtUtc { get; set; }
    public string? NotificationReference { get; set; }

    public DateTime? FinalReportSentAtUtc { get; set; }
    public string? FinalReportReference { get; set; }

    // Declared by mistake, or found not significant after all
    public DateTime? WithdrawnAtUtc { get; set; }
    public string? WithdrawnReason { get; set; }

    // Reminders already published ("early_warning:soon", "notification:overdue"...), comma separated
    public string RemindersSent { get; set; } = string.Empty;
}
