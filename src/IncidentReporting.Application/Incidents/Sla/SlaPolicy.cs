using IncidentReporting.Application.Common.Settings;
using IncidentReporting.Domain.Entities;
using IncidentReporting.Domain.Enums;

namespace IncidentReporting.Application.Incidents.Sla;

public sealed record SlaState(
    DateTime ResponseDueAtUtc,
    DateTime ResolutionDueAtUtc,
    bool ResponseBreached,
    bool ResolutionBreached);

public static class SlaPolicy
{
    public static SlaState? Evaluate(Incident incident, SlaSettings settings, DateTime nowUtc)
    {
        if (!settings.Enabled)
            return null;

        var (responseMinutes, resolutionMinutes) = settings.TargetsFor(incident.Priority);
        var responseDue = incident.CreatedAtUtc.AddMinutes(responseMinutes);
        var resolutionDue = incident.CreatedAtUtc.AddMinutes(resolutionMinutes);

        // Met if done before the due time; missed if done late or still not done past it
        var respondedAt = incident.FirstRespondedAtUtc ?? incident.ResolvedAtUtc;
        var responseBreached = respondedAt is DateTime responded ? responded > responseDue : nowUtc > responseDue;
        var resolutionBreached = incident.ResolvedAtUtc is DateTime resolved ? resolved > resolutionDue : nowUtc > resolutionDue;

        return new SlaState(responseDue, resolutionDue, responseBreached, resolutionBreached);
    }

    public static bool IsOpen(Incident incident) =>
        incident.Status is not (IncidentStatus.Resolved or IncidentStatus.Closed);
}
