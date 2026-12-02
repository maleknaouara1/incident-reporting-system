using IncidentReporting.Domain.Enums;

namespace IncidentReporting.Application.Knowledge;

// What the search needs to know about a chunk, kept in memory next to its vector
public sealed class KnowledgeChunkInfo
{
    public Guid Id { get; init; }
    public KnowledgeSourceType SourceType { get; init; }
    public Guid SourceId { get; init; }
    public int ChunkIndex { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Text { get; init; } = string.Empty;
    public KnowledgeVisibility Visibility { get; init; }
    public Guid? OwnerUserId { get; init; }
    public IncidentCategory? Category { get; init; }
    public IncidentStatus? IncidentStatus { get; init; }
    public bool HasResolution { get; init; }
    public DateTime SourceCreatedAtUtc { get; init; }
}

public sealed record KnowledgeHit(KnowledgeChunkInfo Chunk, double Score);
