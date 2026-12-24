using IncidentReporting.Application.Telemetry;
using IncidentReporting.Application.Common.Interfaces;
using IncidentReporting.Application.Common.Interfaces.Repositories;
using IncidentReporting.Application.Common.Settings;
using IncidentReporting.Application.Incidents.Services;
using IncidentReporting.Domain.Entities;
using IncidentReporting.Domain.Enums;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace IncidentReporting.Application.Incidents.Sla;

// Finds open incidents that just missed their response or resolution target, records it once
// in their history and publishes incident.sla_breached (n8n escalates from there)
public class SlaMonitor
{
    private readonly IIncidentRepository _incidents;
    private readonly IIncidentService _incidentService;
    private readonly IN8nService _events;
    private readonly SlaSettings _settings;
    private readonly ILogger<SlaMonitor> _logger;

    public SlaMonitor(
        IIncidentRepository incidents,
        IIncidentService incidentService,
        IN8nService events,
        IOptions<SlaSettings> settings,
        ILogger<SlaMonitor> logger)
    {
        _incidents = incidents;
        _incidentService = incidentService;
        _events = events;
        _settings = settings.Value;
        _logger = logger;
    }

    // Returns the number of breaches found
    public async Task<int> CheckAsync(DateTime nowUtc, CancellationToken cancellationToken = default)
    {
        if (!_settings.Enabled)
            return 0;

        var breaches = 0;
        foreach (var incident in await _incidents.GetOpenAsync(cancellationToken))
        {
            var state = SlaPolicy.Evaluate(incident, _settings, nowUtc);
            if (state is null)
                continue;

            var (responseMinutes, resolutionMinutes) = _settings.TargetsFor(incident.Priority);
            var found = new List<(string Kind, int Minutes, DateTime Due)>();

            if (state.ResponseBreached && incident.FirstRespondedAtUtc is null && incident.SlaResponseBreachedAtUtc is null)
            {
                incident.SlaResponseBreachedAtUtc = nowUtc;
                found.Add(("response", responseMinutes, state.ResponseDueAtUtc));
            }

            if (state.ResolutionBreached && incident.SlaResolutionBreachedAtUtc is null)
            {
                incident.SlaResolutionBreachedAtUtc = nowUtc;
                found.Add(("resolution", resolutionMinutes, state.ResolutionDueAtUtc));
            }

            if (found.Count == 0)
                continue;

            foreach (var (kind, minutes, due) in found)
            {
                incident.Histories.Add(new IncidentHistory
                {
                    Id = Guid.NewGuid(),
                    IncidentId = incident.Id,
                    Action = IncidentHistoryAction.SlaBreached,
                    Description = $"{(kind == "response" ? "Response" : "Resolution")} target missed: {Describe(minutes)} for a {incident.Priority} incident (due {due:yyyy-MM-dd HH:mm} UTC).",
                    NewValue = kind,
                    ChangedByUserId = null,
                    CreatedAtUtc = nowUtc
                });
            }

            await _incidents.UpdateAsync(incident, cancellationToken);
            breaches += found.Count;
            foreach (var (kind, _, _) in found)
                AppMetrics.SlaBreaches.Add(1, AppMetrics.Tag("kind", kind), AppMetrics.Tag("priority", incident.Priority));

            var dto = (await _incidentService.GetByIdAsync(incident.Id, cancellationToken)).Data;
            if (dto is null)
                continue;

            foreach (var (kind, minutes, due) in found)
            {
                if (nowUtc - due > TimeSpan.FromMinutes(Math.Max(1, _settings.AlertWindowMinutes)))
                {
                    _logger.LogInformation("SLA {Kind} target of incident {IncidentId} was missed long ago ({Due:u}); recorded without an alert.", kind, incident.Id, due);
                    continue;
                }

                _logger.LogWarning("SLA {Kind} target missed for incident {IncidentId} ({Priority}).", kind, incident.Id, incident.Priority);
                await _events.NotifySlaBreachedAsync(dto, kind, minutes, due, cancellationToken);
            }
        }

        return breaches;
    }

    public static string Describe(int minutes) =>
        minutes % 1440 == 0 ? Plural(minutes / 1440, "day")
        : minutes % 60 == 0 ? Plural(minutes / 60, "hour")
        : Plural(minutes, "minute");

    private static string Plural(int value, string unit) => value == 1 ? $"1 {unit}" : $"{value} {unit}s";
}
