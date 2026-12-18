using IncidentReporting.Domain.Enums;

namespace IncidentReporting.Application.Incidents.Dtos;

public class UpdateIncidentStatusRequest
{
    public IncidentStatus Status { get; set; }

    // What fixed it (used when moving to Resolved); reused by the knowledge base
    public string? ResolutionNotes { get; set; }
}
