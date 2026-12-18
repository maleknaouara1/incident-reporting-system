using IncidentReporting.Domain.Entities;
using IncidentReporting.Domain.Enums;

namespace IncidentReporting.Application.Common.Interfaces.Repositories;

public interface IKnowledgeChunkRepository
{
    Task<List<KnowledgeChunk>> GetBySourceAsync(KnowledgeSourceType sourceType, Guid sourceId, CancellationToken cancellationToken = default);

    Task ReplaceSourceAsync(KnowledgeSourceType sourceType, Guid sourceId, IReadOnlyList<KnowledgeChunk> chunks, CancellationToken cancellationToken = default);

    Task<List<KnowledgeChunk>> GetAllForModelAsync(string embeddingModel, CancellationToken cancellationToken = default);

    // Incidents and articles with no chunk for this model yet (new, or indexed with another model)
    Task<List<(KnowledgeSourceType SourceType, Guid SourceId)>> GetUnindexedSourcesAsync(string embeddingModel, CancellationToken cancellationToken = default);
}
