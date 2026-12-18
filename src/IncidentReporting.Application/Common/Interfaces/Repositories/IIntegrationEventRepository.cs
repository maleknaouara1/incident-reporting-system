using IncidentReporting.Application.Integrations.Dtos;
using IncidentReporting.Domain.Entities;

namespace IncidentReporting.Application.Common.Interfaces.Repositories;

public interface IIntegrationEventRepository
{
    Task AddAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken = default);

    Task<IntegrationEvent?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    // Not delivered, not given up, and due now; oldest first
    Task<List<IntegrationEvent>> GetDueAsync(DateTime nowUtc, int take, CancellationToken cancellationToken = default);

    Task UpdateAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken = default);

    Task<int> DeleteDeliveredBeforeAsync(DateTime cutoffUtc, CancellationToken cancellationToken = default);

    Task<AutomationStatusDto> GetStatusAsync(DateTime sinceUtc, CancellationToken cancellationToken = default);
}
