using IncidentReporting.Domain.Enums;

namespace IncidentReporting.Domain.Entities;

// A piece of an incident or article with its embedding, used for semantic search (RAG).
// Access fields are copied here so search results can be filtered without extra queries.
public class KnowledgeChunk
{
    public Guid Id { get; set; }

    public KnowledgeSourceType SourceType { get; set; }

    public Guid SourceId { get; set; }

    public int ChunkIndex { get; set; }

    public string Title { get; set; } = string.Empty;

    public string Text { get; set; } = string.Empty;

    // float32 vector, little-endian
    public byte[] Embedding { get; set; } = Array.Empty<byte>();

    // Vectors from different models are not comparable: re-indexed when the model changes
    public string EmbeddingModel { get; set; } = string.Empty;

    // Hash of the indexed text: unchanged sources are not embedded again
    public string ContentHash { get; set; } = string.Empty;

    public KnowledgeVisibility Visibility { get; set; }

    // Incident creator: Reporters only find their own incidents
    public Guid? OwnerUserId { get; set; }

    public IncidentCategory? Category { get; set; }

    public IncidentStatus? IncidentStatus { get; set; }

    public bool HasResolution { get; set; }

    public DateTime SourceCreatedAtUtc { get; set; }

    public DateTime IndexedAtUtc { get; set; }
}
