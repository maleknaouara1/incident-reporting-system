using IncidentReporting.Application.Common.Settings;
using IncidentReporting.Application.Knowledge;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace IncidentReporting.Infrastructure.Knowledge;

// Embeddings from an OpenAI-compatible model (text-embedding-3-small, nomic-embed-text on Ollama...)
public sealed class RemoteEmbeddingService : IEmbeddingService
{
    private const int BatchSize = 64;

    private readonly IEmbeddingGenerator<string, Embedding<float>> _generator;

    public RemoteEmbeddingService(IEmbeddingGenerator<string, Embedding<float>> generator, IOptions<AiSettings> settings)
    {
        _generator = generator;
        ModelId = $"{settings.Value.ProviderName}:{settings.Value.EmbeddingModel}";
        // Neural embeddings score related texts higher than the hashing ones
        DuplicateThreshold = settings.Value.ProviderName == "ollama" ? 0.88 : 0.85;
        RelatedThreshold = 0.4;
        ClusterThreshold = 0.75;
    }

    public string ModelId { get; }

    public bool IsExternal => true;

    public double DuplicateThreshold { get; }

    public double RelatedThreshold { get; }

    public double ClusterThreshold { get; }

    public async Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
    {
        var vectors = new List<float[]>(texts.Count);
        foreach (var batch in texts.Chunk(BatchSize))
        {
            var embeddings = await _generator.GenerateAsync(batch, cancellationToken: cancellationToken);
            foreach (var embedding in embeddings)
            {
                var vector = embedding.Vector.ToArray();
                LocalHashingEmbeddingService.Normalize(vector);
                vectors.Add(vector);
            }
        }
        return vectors;
    }
}
