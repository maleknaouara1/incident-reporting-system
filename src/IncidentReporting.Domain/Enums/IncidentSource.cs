namespace IncidentReporting.Domain.Enums;

public enum IncidentSource
{
    Manual = 1,
    Email = 2,

    // Created by the application itself (e.g. a major incident grouping a wave of reports)
    Detected = 3
}
