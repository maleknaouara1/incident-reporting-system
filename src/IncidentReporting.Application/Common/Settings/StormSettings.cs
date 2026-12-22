namespace IncidentReporting.Application.Common.Settings;

// A wave of similar reports in a short time becomes one major incident
public class StormSettings
{
    public const string SectionName = "Storms";

    public bool Enabled { get; set; } = true;

    // Reports considered together
    public int WindowMinutes { get; set; } = 30;

    public int MinIncidents { get; set; } = 3;

    // From different people: one person reporting three times is not a wave
    public int MinReporters { get; set; } = 2;
}
