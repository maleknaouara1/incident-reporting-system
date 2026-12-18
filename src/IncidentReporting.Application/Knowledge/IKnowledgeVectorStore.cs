using IncidentReporting.Domain.Enums;

namespace IncidentReporting.Application.Knowledge;

// Nearest-neighbour search over the indexed chunks of the current embedding model
public interface IKnowledgeVectorStore
{
    Task<IReadOnlyList<KnowledgeHit>> SearchAsync(
        float[] query,
        Func<KnowledgeChunkInfo, bool> filter,
        int maxResults,
        CancellationToken cancellationToken = default);

    // The stored vector of a source's first chunk, if it is indexed with the current model
    Task<float[]?> GetVectorAsync(KnowledgeSourceType sourceType, Guid sourceId, CancellationToken cancellationToken = default);

    void ReplaceSource(KnowledgeSourceType sourceType, Guid sourceId, IReadOnlyList<(KnowledgeChunkInfo Info, float[] Vector)> chunks);

    void RemoveSource(KnowledgeSourceType sourceType, Guid sourceId);
}
