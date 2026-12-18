using IncidentReporting.Application.Incidents.Dtos;
using IncidentReporting.Domain.Entities;

namespace IncidentReporting.Application.Common.Interfaces.Repositories;

public interface IIncidentRepository
{
    Task<Incident> AddAsync(Incident incident, CancellationToken cancellationToken = default);

    Task<Incident?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    Task<List<Incident>> GetAllAsync(CancellationToken cancellationToken = default);

    Task<(List<Incident> Items, int TotalCount)> GetPagedAsync(
        GetIncidentsRequest request,
        CancellationToken cancellationToken = default);

    Task<Incident> UpdateAsync(Incident incident, CancellationToken cancellationToken = default);

    Task<List<IncidentHistory>> GetHistoryByIncidentIdAsync(
        Guid incidentId,
        CancellationToken cancellationToken = default);

    Task<Incident?> GetBySourceMessageIdAsync(
        string sourceMessageId,
        CancellationToken cancellationToken = default);

    // Every incident not yet Resolved or Closed
    Task<List<Incident>> GetOpenAsync(CancellationToken cancellationToken = default);

    Task<int> CountCreatedSinceAsync(DateTime sinceUtc, CancellationToken cancellationToken = default);

    // Incidents created in [fromUtc, toUtc), read only
    Task<List<Incident>> GetCreatedBetweenAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default);

    // Incidents resolved in [fromUtc, toUtc), read only
    Task<List<Incident>> GetResolvedBetweenAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default);

    // Tracked: resolving a major incident resolves its children
    Task<List<Incident>> GetChildrenAsync(Guid parentIncidentId, CancellationToken cancellationToken = default);

    Task<int> CountResolvedSinceAsync(DateTime sinceUtc, CancellationToken cancellationToken = default);

    // Number of Assigned or In Progress incidents per assignee (a measure of current workload)
    Task<Dictionary<Guid, int>> GetOpenAssignmentCountsAsync(
        CancellationToken cancellationToken = default);
}
