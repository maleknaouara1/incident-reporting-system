using IncidentReporting.Application.Common.Interfaces.Repositories;
using IncidentReporting.Application.Common.Models;
using IncidentReporting.Application.Common.Settings;
using IncidentReporting.Application.Incidents.Sla;
using IncidentReporting.Application.Integrations.Dtos;
using IncidentReporting.Domain.Entities;
using IncidentReporting.Domain.Enums;
using Microsoft.Extensions.Options;

namespace IncidentReporting.Application.Integrations;

public class AutomationService
{
    private const int MaxNoteLength = 500;

    private readonly IIncidentRepository _incidents;
    private readonly IIntegrationEventRepository _events;
    private readonly IntegrationEventPublisher _publisher;
    private readonly N8nSettings _n8n;
    private readonly IntegrationSettings _integration;
    private readonly SlaSettings _sla;
    private readonly FrontendSettings _frontend;

    public AutomationService(
        IIncidentRepository incidents,
        IIntegrationEventRepository events,
        IntegrationEventPublisher publisher,
        IOptions<N8nSettings> n8n,
        IOptions<IntegrationSettings> integration,
        IOptions<SlaSettings> sla,
        IOptions<FrontendSettings> frontend)
    {
        _incidents = incidents;
        _events = events;
        _publisher = publisher;
        _n8n = n8n.Value;
        _integration = integration.Value;
        _sla = sla.Value;
        _frontend = frontend.Value;
    }

    // What n8n posts to a channel every morning
    public async Task<DigestDto> GetDigestAsync(int hours, CancellationToken cancellationToken = default)
    {
        var period = Math.Clamp(hours <= 0 ? 24 : hours, 1, 24 * 31);
        var now = DateTime.UtcNow;
        var since = now.AddHours(-period);
        var open = await _incidents.GetOpenAsync(cancellationToken);

        return new DigestDto
        {
            GeneratedAtUtc = now,
            PeriodHours = period,
            Created = await _incidents.CountCreatedSinceAsync(since, cancellationToken),
            Resolved = await _incidents.CountResolvedSinceAsync(since, cancellationToken),
            Open = open.Count,
            Unassigned = open.Count(i => i.AssignedToUserId is null),
            OpenByPriority = Enum.GetValues<IncidentPriority>()
                .OrderByDescending(p => p)
                .ToDictionary(p => p.ToString(), p => open.Count(i => i.Priority == p)),
            OpenByCategory = open.GroupBy(i => i.Category)
                .OrderByDescending(g => g.Count())
                .ToDictionary(g => g.Key.ToString(), g => g.Count()),
            SlaBreached = open
                .Where(i => SlaPolicy.Evaluate(i, _sla, now) is { } s && (s.ResolutionBreached || (s.ResponseBreached && i.FirstRespondedAtUtc is null)))
                .OrderByDescending(i => i.Priority).ThenBy(i => i.CreatedAtUtc)
                .Take(10).Select(ToDigest).ToList(),
            OldestUnassigned = open.Where(i => i.AssignedToUserId is null)
                .OrderBy(i => i.CreatedAtUtc).Take(5).Select(ToDigest).ToList(),
            AppUrl = _frontend.BaseUrl.TrimEnd('/')
        };
    }

    // n8n reports what it did ("alert sent to Slack"); recorded in the history, with no human author
    public async Task<ApiResponse<bool>> AddNoteAsync(Guid incidentId, AutomationNoteRequest request, CancellationToken cancellationToken = default)
    {
        var message = request.Message?.Trim() ?? string.Empty;
        if (message.Length == 0)
            return new ApiResponse<bool> { Success = false, Message = "Invalid note.", Errors = new List<string> { "The message is required." } };
        if (message.Length > MaxNoteLength)
            message = message[..MaxNoteLength];

        var incident = await _incidents.GetByIdAsync(incidentId, cancellationToken);
        if (incident is null)
            return new ApiResponse<bool> { Success = false, Message = "Incident not found.", Errors = new List<string> { "No incident exists with the provided id." } };

        incident.Histories.Add(new IncidentHistory
        {
            Id = Guid.NewGuid(),
            IncidentId = incident.Id,
            Action = IncidentHistoryAction.AutomationNote,
            Description = message,
            ChangedByUserId = null,
            CreatedAtUtc = DateTime.UtcNow
        });
        await _incidents.UpdateAsync(incident, cancellationToken);

        return new ApiResponse<bool> { Success = true, Message = "Note recorded.", Data = true };
    }

    public async Task<AutomationStatusDto> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var status = await _events.GetStatusAsync(DateTime.UtcNow.AddDays(-7), cancellationToken);
        status.Enabled = _n8n.IsEnabled;
        status.WebhookConfigured = !string.IsNullOrWhiteSpace(_n8n.WebhookUrl);
        status.SigningConfigured = !string.IsNullOrWhiteSpace(_n8n.SigningSecret);
        status.InboundKeyConfigured = !string.IsNullOrWhiteSpace(_integration.ApiKey);
        return status;
    }

    public async Task<ApiResponse<bool>> RetryAsync(Guid eventId, CancellationToken cancellationToken = default)
    {
        var integrationEvent = await _events.GetByIdAsync(eventId, cancellationToken);
        if (integrationEvent is null || integrationEvent.DeliveredAtUtc is not null)
            return new ApiResponse<bool> { Success = false, Message = "Event not found or already delivered." };

        integrationEvent.FailedAtUtc = null;
        integrationEvent.Attempts = 0;
        integrationEvent.NextAttemptAtUtc = DateTime.UtcNow;
        await _events.UpdateAsync(integrationEvent, cancellationToken);
        return new ApiResponse<bool> { Success = true, Message = "The event will be sent again.", Data = true };
    }

    public async Task<ApiResponse<bool>> SendTestAsync(CancellationToken cancellationToken = default)
    {
        if (!_n8n.IsEnabled)
            return new ApiResponse<bool> { Success = false, Message = "Automation is disabled (n8n:IsEnabled is false)." };

        await _publisher.PublishTestAsync(cancellationToken);
        return new ApiResponse<bool> { Success = true, Message = "Test event queued.", Data = true };
    }

    private DigestIncidentDto ToDigest(Incident incident) => new()
    {
        Id = incident.Id,
        Reference = incident.Id.ToString()[..8],
        Title = incident.Title,
        Priority = incident.Priority.ToString(),
        Status = incident.Status.ToString(),
        CreatedAtUtc = incident.CreatedAtUtc,
        Url = $"{_frontend.BaseUrl.TrimEnd('/')}/incidents/{incident.Id}"
    };
}
