using IncidentReporting.Domain.Entities;

namespace IncidentReporting.Application.Common.Interfaces.Repositories;

public interface IKnowledgeArticleRepository
{
    Task<KnowledgeArticle?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    Task<List<KnowledgeArticle>> GetAllAsync(bool includeInternal, CancellationToken cancellationToken = default);

    Task AddAsync(KnowledgeArticle article, CancellationToken cancellationToken = default);

    Task UpdateAsync(KnowledgeArticle article, CancellationToken cancellationToken = default);

    Task DeleteAsync(KnowledgeArticle article, CancellationToken cancellationToken = default);
}
