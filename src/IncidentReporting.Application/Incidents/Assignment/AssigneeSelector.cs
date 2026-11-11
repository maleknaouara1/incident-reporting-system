using IncidentReporting.Domain.Entities;
using IncidentReporting.Domain.Enums;

namespace IncidentReporting.Application.Incidents.Assignment;

public sealed record AssigneeChoice(ApplicationUser User, int OpenIncidents, bool IsSpecialist);

// Picks who gets an incident automatically:
// 1. active Engineers who handle the incident's category, otherwise every active Engineer;
// 2. among them, the one with the fewest Assigned / In Progress incidents;
// 3. ties broken by name, then id, so the choice is stable and predictable.
public static class AssigneeSelector
{
    public static AssigneeChoice? Choose(
        IEnumerable<ApplicationUser> users,
        IncidentCategory category,
        IReadOnlyDictionary<Guid, int> openIncidentsByUser)
    {
        var engineers = users
            .Where(user => user.IsActive && user.Role == UserRole.Engineer)
            .ToList();

        if (engineers.Count == 0)
            return null;

        var specialists = engineers
            .Where(user => user.Specialties.Any(specialty => specialty.Category == category))
            .ToList();

        var pool = specialists.Count > 0 ? specialists : engineers;

        var chosen = pool
            .OrderBy(user => openIncidentsByUser.GetValueOrDefault(user.Id))
            .ThenBy(user => user.FullName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(user => user.Id)
            .First();

        return new AssigneeChoice(chosen, openIncidentsByUser.GetValueOrDefault(chosen.Id), specialists.Count > 0);
    }
}
