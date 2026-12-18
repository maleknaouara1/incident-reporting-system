using IncidentReporting.Domain.Entities;
using IncidentReporting.Domain.Enums;

namespace IncidentReporting.Application.Common.Interfaces.Repositories;

public interface IExternalSignalRepository
{
    Task<List<ExternalSignal>> GetBySourceAsync(string source, ExternalSignalKind kind, CancellationToken cancellationToken = default);

    Task AddAsync(ExternalSignal signal, CancellationToken cancellationToken = default);

    Task SaveChangesAsync(CancellationToken cancellationToken = default);

    // Provider outages not resolved, and vulnerabilities first seen since the given time
    Task<List<ExternalSignal>> GetWatchListAsync(DateTime vulnerabilitiesSinceUtc, CancellationToken cancellationToken = default);

    // Signals active at some point in [fromUtc, toUtc]
    Task<List<ExternalSignal>> GetActiveBetweenAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default);
}
