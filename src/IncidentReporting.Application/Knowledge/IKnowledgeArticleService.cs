using IncidentReporting.Application.Common.Models;
using IncidentReporting.Application.Knowledge.Dtos;

namespace IncidentReporting.Application.Knowledge;

public interface IKnowledgeArticleService
{
    Task<List<KnowledgeArticleDto>> GetAllAsync(CancellationToken cancellationToken = default);

    Task<ApiResponse<KnowledgeArticleDto>> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    Task<ApiResponse<KnowledgeArticleDto>> CreateAsync(SaveKnowledgeArticleRequest request, CancellationToken cancellationToken = default);

    Task<ApiResponse<KnowledgeArticleDto>> UpdateAsync(Guid id, SaveKnowledgeArticleRequest request, CancellationToken cancellationToken = default);

    Task<ApiResponse<bool>> DeleteAsync(Guid id, CancellationToken cancellationToken = default);
}
