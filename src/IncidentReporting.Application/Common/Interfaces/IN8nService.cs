using IncidentReporting.Application.Incidents.Dtos;
using IncidentReporting.Domain.Enums;

namespace IncidentReporting.Application.Common.Interfaces;

// Publishes incident events for automation (n8n): alerts, escalations, sync with other tools
public interface IN8nService
{
    Task NotifyIncidentCreatedAsync(IncidentDto incident, CancellationToken cancellationToken = default);

    Task NotifyIncidentAssignedAsync(IncidentDto incident, CancellationToken cancellationToken = default);

    Task NotifyIncidentStatusChangedAsync(
        IncidentDto incident,
        IncidentStatus oldStatus,
        CancellationToken cancellationToken = default);

    // kind: "response" or "resolution"
    Task NotifySlaBreachedAsync(
        IncidentDto incident,
        string kind,
        int targetMinutes,
        DateTime dueAtUtc,
        CancellationToken cancellationToken = default) => Task.CompletedTask;

    Task NotifyMajorIncidentAsync(
        IncidentDto majorIncident,
        int childCount,
        int reporterCount,
        CancellationToken cancellationToken = default) => Task.CompletedTask;

    Task NotifyRegulatoryDeadlineAsync(
        IncidentDto incident,
        string step,
        DateTime dueAtUtc,
        bool overdue,
        CancellationToken cancellationToken = default) => Task.CompletedTask;

    Task NotifyExternalSignalAsync(
        Insights.Dtos.ExternalSignalDto signal,
        CancellationToken cancellationToken = default) => Task.CompletedTask;
}
