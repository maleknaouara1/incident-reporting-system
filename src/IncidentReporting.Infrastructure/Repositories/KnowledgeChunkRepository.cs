using IncidentReporting.Application.Common.Interfaces.Repositories;
using IncidentReporting.Domain.Entities;
using IncidentReporting.Domain.Enums;
using IncidentReporting.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace IncidentReporting.Infrastructure.Repositories;

public class KnowledgeChunkRepository : IKnowledgeChunkRepository
{
    private readonly AppDbContext _context;

    public KnowledgeChunkRepository(AppDbContext context)
    {
        _context = context;
    }

    public Task<List<KnowledgeChunk>> GetBySourceAsync(KnowledgeSourceType sourceType, Guid sourceId, CancellationToken cancellationToken = default) =>
        _context.KnowledgeChunks
            .AsNoTracking()
            .Where(x => x.SourceType == sourceType && x.SourceId == sourceId)
            .OrderBy(x => x.ChunkIndex)
            .ToListAsync(cancellationToken);

    public async Task ReplaceSourceAsync(KnowledgeSourceType sourceType, Guid sourceId, IReadOnlyList<KnowledgeChunk> chunks, CancellationToken cancellationToken = default)
    {
        await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);

        await _context.KnowledgeChunks
            .Where(x => x.SourceType == sourceType && x.SourceId == sourceId)
            .ExecuteDeleteAsync(cancellationToken);

        if (chunks.Count > 0)
        {
            _context.KnowledgeChunks.AddRange(chunks);
            await _context.SaveChangesAsync(cancellationToken);
            foreach (var chunk in chunks)
                _context.Entry(chunk).State = EntityState.Detached;
        }

        await transaction.CommitAsync(cancellationToken);
    }

    public Task<List<KnowledgeChunk>> GetAllForModelAsync(string embeddingModel, CancellationToken cancellationToken = default) =>
        _context.KnowledgeChunks
            .AsNoTracking()
            .Where(x => x.EmbeddingModel == embeddingModel)
            .ToListAsync(cancellationToken);

    public async Task<List<(KnowledgeSourceType SourceType, Guid SourceId)>> GetUnindexedSourcesAsync(string embeddingModel, CancellationToken cancellationToken = default)
    {
        var incidents = await _context.Incidents
            .Where(i => !_context.KnowledgeChunks.Any(c =>
                c.SourceType == KnowledgeSourceType.Incident && c.SourceId == i.Id && c.EmbeddingModel == embeddingModel))
            .Select(i => i.Id)
            .ToListAsync(cancellationToken);

        var articles = await _context.KnowledgeArticles
            .Where(a => !_context.KnowledgeChunks.Any(c =>
                c.SourceType == KnowledgeSourceType.Article && c.SourceId == a.Id && c.EmbeddingModel == embeddingModel))
            .Select(a => a.Id)
            .ToListAsync(cancellationToken);

        // Chunks of deleted sources, or of a previous model, are cleaned up too
        var orphans = await _context.KnowledgeChunks
            .Where(c => c.EmbeddingModel != embeddingModel
                || (c.SourceType == KnowledgeSourceType.Incident && !_context.Incidents.Any(i => i.Id == c.SourceId))
                || (c.SourceType == KnowledgeSourceType.Article && !_context.KnowledgeArticles.Any(a => a.Id == c.SourceId)))
            .Select(c => new { c.SourceType, c.SourceId })
            .Distinct()
            .ToListAsync(cancellationToken);

        return articles.Select(id => (KnowledgeSourceType.Article, id))
            .Concat(incidents.Select(id => (KnowledgeSourceType.Incident, id)))
            .Concat(orphans.Select(o => (o.SourceType, o.SourceId)))
            .Distinct()
            .ToList();
    }
}
