namespace IncidentReporting.Domain.Entities;

// An event waiting to be delivered to n8n (outbox): kept until delivered, retried with backoff
public class IntegrationEvent
{
    public Guid Id { get; set; }

    // e.g. incident.created, incident.sla_breached
    public string Type { get; set; } = string.Empty;

    public Guid? IncidentId { get; set; }

    // The exact JSON body that is sent (and signed)
    public string PayloadJson { get; set; } = string.Empty;

    public DateTime OccurredAtUtc { get; set; }

    public int Attempts { get; set; }

    public DateTime NextAttemptAtUtc { get; set; }

    public DateTime? DeliveredAtUtc { get; set; }

    // Set when delivery was given up after the last attempt
    public DateTime? FailedAtUtc { get; set; }

    public int? LastStatusCode { get; set; }

    public string? LastError { get; set; }
}
