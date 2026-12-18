using IncidentReporting.Application.AI.Quality;
using IncidentReporting.Domain.Entities;
using IncidentReporting.Domain.Enums;

namespace IncidentReporting.Application.Common.Interfaces.Repositories;

public interface IAiDecisionLogRepository
{
    Task AddAsync(AiDecisionLog log, CancellationToken cancellationToken = default);

    Task<AiDecisionLog?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    Task<AiDecisionLog?> GetLatestAsync(Guid incidentId, AiDecisionKind kind, CancellationToken cancellationToken = default);

    Task UpdateAsync(AiDecisionLog log, CancellationToken cancellationToken = default);

    Task<AiQualityReportDto> GetQualityReportAsync(DateTime sinceUtc, CancellationToken cancellationToken = default);
}
