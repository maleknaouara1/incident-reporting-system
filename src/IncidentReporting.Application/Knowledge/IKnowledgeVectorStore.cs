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

    void ReplaceSource(KnowledgeSourceType sourceType, Guid sourceId, IReadOnlyList<(KnowledgeChunkInfo Info, float[] Vector)> chunks);

    void RemoveSource(KnowledgeSourceType sourceType, Guid sourceId);
}
