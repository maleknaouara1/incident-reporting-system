namespace IncidentReporting.Domain;

public static class WellKnownUsers
{
    // The application itself (major incidents, automation)
    public static readonly Guid System = Guid.Empty;

    // Stands for a person whose link to an incident was removed (data retention)
    public static readonly Guid Former = new("ffffffff-ffff-ffff-ffff-ffffffffffff");
}
