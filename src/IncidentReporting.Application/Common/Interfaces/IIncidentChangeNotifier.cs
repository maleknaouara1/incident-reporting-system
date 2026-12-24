namespace IncidentReporting.Application.Common.Interfaces;

// Tells connected browsers that an incident changed. Only the id is sent: the browser reloads it
// through the API, where access rights are enforced.
public interface IIncidentChangeNotifier
{
    Task IncidentsChangedAsync(IReadOnlyCollection<IncidentChange> changes, CancellationToken cancellationToken = default);
}

public sealed record IncidentChange(Guid IncidentId, Guid CreatedByUserId, bool IsNew);
