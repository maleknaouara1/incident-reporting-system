using IncidentReporting.Application.Common.Interfaces.Repositories;
using IncidentReporting.Domain.Entities;
using IncidentReporting.Domain.Enums;
using IncidentReporting.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace IncidentReporting.Infrastructure.Repositories;

public class KnowledgeArticleRepository : IKnowledgeArticleRepository
{
    private readonly AppDbContext _context;

    public KnowledgeArticleRepository(AppDbContext context)
    {
        _context = context;
    }

    public Task<KnowledgeArticle?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        _context.KnowledgeArticles.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public Task<List<KnowledgeArticle>> GetAllAsync(bool includeInternal, CancellationToken cancellationToken = default) =>
        _context.KnowledgeArticles
            .AsNoTracking()
            .Where(x => includeInternal || x.Visibility == KnowledgeVisibility.Public)
            .OrderByDescending(x => x.UpdatedAtUtc ?? x.CreatedAtUtc)
            .ToListAsync(cancellationToken);

    public async Task AddAsync(KnowledgeArticle article, CancellationToken cancellationToken = default)
    {
        _context.KnowledgeArticles.Add(article);
        await _context.SaveChangesAsync(cancellationToken);
    }

    public async Task UpdateAsync(KnowledgeArticle article, CancellationToken cancellationToken = default)
    {
        if (_context.Entry(article).State == EntityState.Detached)
            _context.KnowledgeArticles.Update(article);
        await _context.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteAsync(KnowledgeArticle article, CancellationToken cancellationToken = default)
    {
        _context.KnowledgeArticles.Remove(article);
        await _context.SaveChangesAsync(cancellationToken);
    }
}
