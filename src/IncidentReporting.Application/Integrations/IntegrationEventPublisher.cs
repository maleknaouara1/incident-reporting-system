using System.Text.Json;
using System.Text.Json.Serialization;
using IncidentReporting.Application.AI.Safety;
using IncidentReporting.Application.Common.Interfaces;
using IncidentReporting.Application.Common.Interfaces.Repositories;
using IncidentReporting.Application.Common.Settings;
using IncidentReporting.Application.Incidents.Dtos;
using IncidentReporting.Domain.Entities;
using IncidentReporting.Domain.Enums;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace IncidentReporting.Application.Integrations;

// Writes incident events to the outbox; IntegrationEventDispatcher delivers them to n8n,
// signed and retried. Saving the event never fails the action that caused it.
public class IntegrationEventPublisher : IN8nService
{
    public const int SchemaVersion = 1;
    private const int ExcerptLength = 300;

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly IIntegrationEventRepository _events;
    private readonly IUserRepository _users;
    private readonly N8nSettings _settings;
    private readonly FrontendSettings _frontend;
    private readonly ILogger<IntegrationEventPublisher> _logger;

    public IntegrationEventPublisher(
        IIntegrationEventRepository events,
        IUserRepository users,
        IOptions<N8nSettings> settings,
        IOptions<FrontendSettings> frontend,
        ILogger<IntegrationEventPublisher> logger)
    {
        _events = events;
        _users = users;
        _settings = settings.Value;
        _frontend = frontend.Value;
        _logger = logger;
    }

    public Task NotifyIncidentCreatedAsync(IncidentDto incident, CancellationToken cancellationToken = default) =>
        PublishAsync(IntegrationEventTypes.IncidentCreated, incident, null, cancellationToken);

    public Task NotifyIncidentAssignedAsync(IncidentDto incident, CancellationToken cancellationToken = default) =>
        PublishAsync(IntegrationEventTypes.IncidentAssigned, incident, null, cancellationToken);

    public Task NotifyIncidentStatusChangedAsync(IncidentDto incident, IncidentStatus oldStatus, CancellationToken cancellationToken = default) =>
        PublishAsync(IntegrationEventTypes.IncidentStatusChanged, incident, new { oldStatus }, cancellationToken);

    public Task NotifySlaBreachedAsync(IncidentDto incident, string kind, int targetMinutes, DateTime dueAtUtc, CancellationToken cancellationToken = default) =>
        PublishAsync(IntegrationEventTypes.IncidentSlaBreached, incident, new { sla = new { kind, targetMinutes, dueAtUtc } }, cancellationToken);

    public Task NotifyMajorIncidentAsync(IncidentDto majorIncident, int childCount, int reporterCount, CancellationToken cancellationToken = default) =>
        PublishAsync(IntegrationEventTypes.MajorIncidentDetected, majorIncident, new { wave = new { reports = childCount, reporters = reporterCount } }, cancellationToken);

    public Task NotifyRegulatoryDeadlineAsync(IncidentDto incident, string step, DateTime dueAtUtc, bool overdue, CancellationToken cancellationToken = default) =>
        PublishAsync(IntegrationEventTypes.RegulatoryDeadline, incident, new { regulatory = new { step, dueAtUtc, overdue } }, cancellationToken);

    public async Task NotifyExternalSignalAsync(Insights.Dtos.ExternalSignalDto signal, CancellationToken cancellationToken = default)
    {
        if (!_settings.IsEnabled)
            return;

        try
        {
            await SaveAsync(IntegrationEventTypes.ExternalSignal, null, new { signal }, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Could not record the external signal event for {Source} {Key}.", signal.Source, signal.ExternalKey);
        }
    }

    // A harmless event to check the whole chain from the Automation page
    public Task PublishTestAsync(CancellationToken cancellationToken = default) =>
        SaveAsync(IntegrationEventTypes.Test, null, new { message = "Test event from the Incident Reporting API" }, cancellationToken);

    private async Task PublishAsync(string type, IncidentDto incident, object? extra, CancellationToken cancellationToken)
    {
        if (!_settings.IsEnabled)
            return;

        if (_settings.SkipNotifyForEmailOrigin && incident.Source == IncidentSource.Email)
            return;

        try
        {
            var assignee = incident.AssignedToUserId is Guid id ? await _users.GetByIdAsync(id, cancellationToken) : null;
            var data = new Dictionary<string, object?>
            {
                ["incident"] = new
                {
                    incident.Id,
                    reference = incident.Id.ToString()[..8],
                    incident.Title,
                    // Chat tools are outside the company: personal data is masked
                    excerpt = Excerpt(incident.Description),
                    incident.Priority,
                    incident.Status,
                    incident.Category,
                    incident.Source,
                    incident.AssignedToUserId,
                    assignedToName = assignee?.FullName,
                    incident.CreatedAtUtc,
                    incident.SlaResponseDueAtUtc,
                    incident.SlaResolutionDueAtUtc,
                    url = $"{_frontend.BaseUrl.TrimEnd('/')}/incidents/{incident.Id}"
                }
            };

            if (extra is not null)
            {
                foreach (var property in JsonSerializer.SerializeToElement(extra, JsonOptions).EnumerateObject())
                    data[property.Name] = property.Value;
            }

            await SaveAsync(type, incident.Id, data, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Could not record the {EventType} event for incident {IncidentId}.", type, incident.Id);
        }
    }

    private async Task SaveAsync(string type, Guid? incidentId, object data, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var id = Guid.NewGuid();
        var envelope = new
        {
            id,
            type,
            version = SchemaVersion,
            occurredAtUtc = now,
            data
        };

        await _events.AddAsync(new IntegrationEvent
        {
            Id = id,
            Type = type,
            IncidentId = incidentId,
            PayloadJson = JsonSerializer.Serialize(envelope, JsonOptions),
            OccurredAtUtc = now,
            NextAttemptAtUtc = now
        }, cancellationToken);
    }

    private static string Excerpt(string description)
    {
        var text = PiiRedactor.Redact(description);
        var footer = text.IndexOf("--- Reported via email", StringComparison.Ordinal);
        if (footer >= 0) text = text[..footer];
        text = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length > ExcerptLength ? text[..ExcerptLength].TrimEnd() + "..." : text;
    }
}

public static class IntegrationEventTypes
{
    public const string IncidentCreated = "incident.created";
    public const string IncidentAssigned = "incident.assigned";
    public const string IncidentStatusChanged = "incident.status_changed";
    public const string IncidentSlaBreached = "incident.sla_breached";
    public const string MajorIncidentDetected = "incident.major_detected";
    public const string ExternalSignal = "external.signal";
    public const string RegulatoryDeadline = "incident.regulatory_deadline";
    public const string Test = "test.ping";
}
