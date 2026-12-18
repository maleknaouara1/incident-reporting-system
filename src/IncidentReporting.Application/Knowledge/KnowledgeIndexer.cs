using IncidentReporting.Application.AI.Safety;
using IncidentReporting.Application.Common.Interfaces.Repositories;
using IncidentReporting.Domain.Entities;
using IncidentReporting.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace IncidentReporting.Application.Knowledge;

// Keeps the knowledge chunks (text + embedding) in step with incidents and articles
public class KnowledgeIndexer
{
    private readonly IIncidentRepository _incidents;
    private readonly IKnowledgeArticleRepository _articles;
    private readonly IKnowledgeChunkRepository _chunks;
    private readonly IKnowledgeVectorStore _store;
    private readonly IEmbeddingService _embeddings;
    private readonly ILogger<KnowledgeIndexer> _logger;

    public KnowledgeIndexer(
        IIncidentRepository incidents,
        IKnowledgeArticleRepository articles,
        IKnowledgeChunkRepository chunks,
        IKnowledgeVectorStore store,
        IEmbeddingService embeddings,
        ILogger<KnowledgeIndexer> logger)
    {
        _incidents = incidents;
        _articles = articles;
        _chunks = chunks;
        _store = store;
        _embeddings = embeddings;
        _logger = logger;
    }

    public async Task IndexIncidentAsync(Guid incidentId, CancellationToken cancellationToken = default)
    {
        var incident = await _incidents.GetByIdAsync(incidentId, cancellationToken);
        if (incident is null)
        {
            await RemoveAsync(KnowledgeSourceType.Incident, incidentId, cancellationToken);
            return;
        }

        var text = KnowledgeDocuments.ForIncident(incident);
        var template = new KnowledgeChunk
        {
            SourceType = KnowledgeSourceType.Incident,
            SourceId = incident.Id,
            Title = Truncate(incident.Title, 200),
            Visibility = KnowledgeVisibility.Internal,
            OwnerUserId = incident.CreatedByUserId,
            Category = incident.Category,
            IncidentStatus = incident.Status,
            HasResolution = !string.IsNullOrWhiteSpace(KnowledgeDocuments.ResolutionOf(incident)),
            SourceCreatedAtUtc = incident.CreatedAtUtc
        };

        await IndexAsync(template, new List<string> { text }, cancellationToken);
    }

    public async Task IndexArticleAsync(Guid articleId, CancellationToken cancellationToken = default)
    {
        var article = await _articles.GetByIdAsync(articleId, cancellationToken);
        if (article is null)
        {
            await RemoveAsync(KnowledgeSourceType.Article, articleId, cancellationToken);
            return;
        }

        var template = new KnowledgeChunk
        {
            SourceType = KnowledgeSourceType.Article,
            SourceId = article.Id,
            Title = Truncate(article.Title, 200),
            Visibility = article.Visibility,
            Category = article.Category,
            HasResolution = true,
            SourceCreatedAtUtc = article.CreatedAtUtc
        };

        await IndexAsync(template, KnowledgeDocuments.ForArticle(article), cancellationToken);
    }

    // Indexes every incident and article that has no chunk for the current model
    public async Task<int> BackfillAsync(CancellationToken cancellationToken = default)
    {
        var sources = await _chunks.GetUnindexedSourcesAsync(_embeddings.ModelId, cancellationToken);
        var indexed = 0;
        foreach (var (sourceType, sourceId) in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (sourceType == KnowledgeSourceType.Incident)
                    await IndexIncidentAsync(sourceId, cancellationToken);
                else
                    await IndexArticleAsync(sourceId, cancellationToken);
                indexed++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Could not index {SourceType} {SourceId}; it will be retried.", sourceType, sourceId);
            }
        }

        if (indexed > 0)
            _logger.LogInformation("Knowledge base: {Count} source(s) indexed with {Model}.", indexed, _embeddings.ModelId);
        return indexed;
    }

    private async Task IndexAsync(KnowledgeChunk template, List<string> texts, CancellationToken cancellationToken)
    {
        texts = texts.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => Truncate(t, 4000)).ToList();
        var hash = KnowledgeDocuments.Hash(_embeddings.ModelId + "\n" + string.Join("\n\u241E\n", texts)
            + $"|{template.Visibility}|{template.Category}|{template.IncidentStatus}|{template.OwnerUserId}");

        var existing = await _chunks.GetBySourceAsync(template.SourceType, template.SourceId, cancellationToken);
        if (existing.Count == texts.Count && existing.All(c => c.ContentHash == hash && c.EmbeddingModel == _embeddings.ModelId))
            return;

        // Personal data never leaves the server for an outside embedding provider
        var inputs = _embeddings.IsExternal ? texts.Select(PiiRedactor.Redact).ToList() : texts;
        var vectors = await _embeddings.EmbedAsync(inputs, cancellationToken);

        var now = DateTime.UtcNow;
        var chunks = texts.Select((text, index) => new KnowledgeChunk
        {
            Id = Guid.NewGuid(),
            SourceType = template.SourceType,
            SourceId = template.SourceId,
            ChunkIndex = index,
            Title = template.Title,
            Text = text,
            Embedding = KnowledgeDocuments.ToBytes(vectors[index]),
            EmbeddingModel = _embeddings.ModelId,
            ContentHash = hash,
            Visibility = template.Visibility,
            OwnerUserId = template.OwnerUserId,
            Category = template.Category,
            IncidentStatus = template.IncidentStatus,
            HasResolution = template.HasResolution,
            SourceCreatedAtUtc = template.SourceCreatedAtUtc,
            IndexedAtUtc = now
        }).ToList();

        await _chunks.ReplaceSourceAsync(template.SourceType, template.SourceId, chunks, cancellationToken);
        _store.ReplaceSource(template.SourceType, template.SourceId,
            chunks.Select((c, i) => (ToInfo(c), vectors[i])).ToList());
    }

    private async Task RemoveAsync(KnowledgeSourceType sourceType, Guid sourceId, CancellationToken cancellationToken)
    {
        await _chunks.ReplaceSourceAsync(sourceType, sourceId, Array.Empty<KnowledgeChunk>(), cancellationToken);
        _store.RemoveSource(sourceType, sourceId);
    }

    public static KnowledgeChunkInfo ToInfo(KnowledgeChunk chunk) => new()
    {
        Id = chunk.Id,
        SourceType = chunk.SourceType,
        SourceId = chunk.SourceId,
        ChunkIndex = chunk.ChunkIndex,
        Title = chunk.Title,
        Text = chunk.Text,
        Visibility = chunk.Visibility,
        OwnerUserId = chunk.OwnerUserId,
        Category = chunk.Category,
        IncidentStatus = chunk.IncidentStatus,
        HasResolution = chunk.HasResolution,
        SourceCreatedAtUtc = chunk.SourceCreatedAtUtc
    };

    private static string Truncate(string text, int max) => text.Length > max ? text[..max] : text;
}
