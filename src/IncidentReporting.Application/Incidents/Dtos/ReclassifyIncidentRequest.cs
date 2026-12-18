using IncidentReporting.Domain.Enums;

namespace IncidentReporting.Application.Incidents.Dtos;

public class ReclassifyIncidentRequest
{
    public IncidentCategory Category { get; set; }

    public IncidentPriority Priority { get; set; }
}
