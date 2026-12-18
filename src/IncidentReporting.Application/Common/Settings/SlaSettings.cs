using IncidentReporting.Domain.Enums;

namespace IncidentReporting.Application.Common.Settings;

// Service level targets, in calendar minutes from the moment the incident is reported.
// Response = someone starts working on it (In Progress); resolution = Resolved.
public class SlaSettings
{
    public const string SectionName = "Sla";

    public bool Enabled { get; set; } = true;

    // Alerts only for breaches this recent. Older ones (an existing backlog on first start, or
    // after a long outage) are still recorded in the history, but quietly: no alert storm.
    public int AlertWindowMinutes { get; set; } = 60;

    public int CriticalResponseMinutes { get; set; } = 15;
    public int CriticalResolutionMinutes { get; set; } = 240;
    public int HighResponseMinutes { get; set; } = 60;
    public int HighResolutionMinutes { get; set; } = 480;
    public int MediumResponseMinutes { get; set; } = 240;
    public int MediumResolutionMinutes { get; set; } = 1440;
    public int LowResponseMinutes { get; set; } = 480;
    public int LowResolutionMinutes { get; set; } = 4320;

    public (int ResponseMinutes, int ResolutionMinutes) TargetsFor(IncidentPriority priority) => priority switch
    {
        IncidentPriority.Critical => (CriticalResponseMinutes, CriticalResolutionMinutes),
        IncidentPriority.High => (HighResponseMinutes, HighResolutionMinutes),
        IncidentPriority.Medium => (MediumResponseMinutes, MediumResolutionMinutes),
        _ => (LowResponseMinutes, LowResolutionMinutes)
    };
}
