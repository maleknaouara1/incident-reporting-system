namespace IncidentReporting.Application.Knowledge;

// Turns text into vectors whose cosine similarity reflects closeness of meaning
public interface IEmbeddingService
{
    // Stored with each vector: vectors from different models are never compared
    string ModelId { get; }

    // true when the text is sent to an outside provider (personal data is masked first)
    bool IsExternal { get; }

    // Score from which two reports are considered the same problem
    double DuplicateThreshold { get; }

    // Score from which reports are grouped into the same wave (between related and duplicate)
    double ClusterThreshold { get; }

    // Score from which a result is worth showing at all
    double RelatedThreshold { get; }

    Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default);
}
