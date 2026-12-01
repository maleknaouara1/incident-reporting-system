using IncidentReporting.Domain.Enums;

namespace IncidentReporting.Application.Users.Dtos;

public class SetUserSpecialtiesRequest
{
    public List<IncidentCategory> Categories { get; set; } = new();
}
