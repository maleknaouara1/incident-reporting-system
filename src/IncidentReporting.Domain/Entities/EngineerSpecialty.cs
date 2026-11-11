using IncidentReporting.Domain.Enums;

namespace IncidentReporting.Domain.Entities;

// A category an Engineer handles; used to route auto-assigned incidents
public class EngineerSpecialty
{
    public Guid UserId { get; set; }

    public IncidentCategory Category { get; set; }
}
