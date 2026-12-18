using System.Numerics;
using IncidentReporting.Application.Common.Interfaces.Repositories;
using IncidentReporting.Application.Knowledge;
using IncidentReporting.Domain.Enums;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace IncidentReporting.Infrastructure.Knowledge;

// Exact nearest-neighbour search in memory, loaded once from the KnowledgeChunks table.
// Fast enough for tens of thousands of chunks on one API instance; with several instances or
// much more data, swap this class for SQL Server 2025 VECTOR columns or Qdrant (same interface).
public sealed class InMemoryKnowledgeVectorStore : IKnowledgeVectorStore
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IEmbeddingService _embeddings;
    private readonly ILogger<InMemoryKnowledgeVectorStore> _logger;
    private readonly SemaphoreSlim _loadLock = new(1, 1);
    private readonly object _sync = new();

    private Dictionary<(KnowledgeSourceType, Guid), List<(KnowledgeChunkInfo Info, float[] Vector)>> _sources = new();
    private bool _loaded;

    public InMemoryKnowledgeVectorStore(IServiceScopeFactory scopeFactory, IEmbeddingService embeddings, ILogger<InMemoryKnowledgeVectorStore> logger)
    {
        _scopeFactory = scopeFactory;
        _embeddings = embeddings;
        _logger = logger;
    }

    public async Task<IReadOnlyList<KnowledgeHit>> SearchAsync(float[] query, Func<KnowledgeChunkInfo, bool> filter, int maxResults, CancellationToken cancellationToken = default)
    {
        await EnsureLoadedAsync(cancellationToken);

        List<(KnowledgeChunkInfo Info, float[] Vector)> snapshot;
        lock (_sync)
            snapshot = _sources.Values.SelectMany(chunks => chunks).ToList();

        return snapshot
            .Where(chunk => chunk.Vector.Length == query.Length && filter(chunk.Info))
            .Select(chunk => new KnowledgeHit(chunk.Info, Dot(query, chunk.Vector)))
            .OrderByDescending(hit => hit.Score)
            .Take(maxResults)
            .ToList();
    }

    public async Task<float[]?> GetVectorAsync(KnowledgeSourceType sourceType, Guid sourceId, CancellationToken cancellationToken = default)
    {
        await EnsureLoadedAsync(cancellationToken);
        lock (_sync)
            return _sources.TryGetValue((sourceType, sourceId), out var chunks) && chunks.Count > 0
                ? chunks.OrderBy(c => c.Info.ChunkIndex).First().Vector
                : null;
    }

    public void ReplaceSource(KnowledgeSourceType sourceType, Guid sourceId, IReadOnlyList<(KnowledgeChunkInfo Info, float[] Vector)> chunks)
    {
        lock (_sync)
        {
            if (chunks.Count == 0)
                _sources.Remove((sourceType, sourceId));
            else
                _sources[(sourceType, sourceId)] = chunks.ToList();
        }
    }

    public void RemoveSource(KnowledgeSourceType sourceType, Guid sourceId)
    {
        lock (_sync)
            _sources.Remove((sourceType, sourceId));
    }

    private async Task EnsureLoadedAsync(CancellationToken cancellationToken)
    {
        if (_loaded) return;

        await _loadLock.WaitAsync(cancellationToken);
        try
        {
            if (_loaded) return;

            using var scope = _scopeFactory.CreateScope();
            var repository = scope.ServiceProvider.GetRequiredService<IKnowledgeChunkRepository>();
            var chunks = await repository.GetAllForModelAsync(_embeddings.ModelId, cancellationToken);

            var loaded = chunks
                .GroupBy(chunk => (chunk.SourceType, chunk.SourceId))
                .ToDictionary(
                    group => group.Key,
                    group => group.Select(chunk => (KnowledgeIndexer.ToInfo(chunk), KnowledgeDocuments.ToVector(chunk.Embedding))).ToList());

            lock (_sync)
            {
                // Sources indexed while loading are newer than what the database returned
                foreach (var (key, value) in _sources)
                    loaded[key] = value;
                _sources = loaded;
            }

            _loaded = true;
            _logger.LogInformation("Knowledge vector store loaded: {Chunks} chunk(s) for {Model}.", chunks.Count, _embeddings.ModelId);
        }
        finally
        {
            _loadLock.Release();
        }
    }

    private static double Dot(float[] a, float[] b)
    {
        var sum = 0f;
        var i = 0;
        var width = Vector<float>.Count;
        for (; i <= a.Length - width; i += width)
            sum += Vector.Dot(new Vector<float>(a, i), new Vector<float>(b, i));
        for (; i < a.Length; i++)
            sum += a[i] * b[i];
        return sum;
    }
}
