using IncidentReporting.Domain.Entities;

namespace IncidentReporting.Application.Common.Interfaces.Repositories;

public interface IRegulatoryCaseRepository
{
    Task<RegulatoryCase?> GetByIncidentAsync(Guid incidentId, CancellationToken cancellationToken = default);

    // Not withdrawn and final report not sent yet
    Task<List<RegulatoryCase>> GetOpenAsync(CancellationToken cancellationToken = default);

    Task AddAsync(RegulatoryCase regulatoryCase, CancellationToken cancellationToken = default);

    Task SaveAsync(CancellationToken cancellationToken = default);
}
