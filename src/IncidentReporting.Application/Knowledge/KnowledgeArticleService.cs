using IncidentReporting.Application.Common.Interfaces;
using IncidentReporting.Application.Common.Interfaces.Repositories;
using IncidentReporting.Application.Common.Models;
using IncidentReporting.Application.Knowledge.Dtos;
using IncidentReporting.Domain.Entities;
using IncidentReporting.Domain.Enums;

namespace IncidentReporting.Application.Knowledge;

public class KnowledgeArticleService : IKnowledgeArticleService
{
    private const int TitleMin = 3, TitleMax = 200, ContentMin = 10, ContentMax = 20000;

    private readonly IKnowledgeArticleRepository _articles;
    private readonly ICurrentUserService _currentUser;
    private readonly IKnowledgeIndexQueue _indexQueue;

    public KnowledgeArticleService(
        IKnowledgeArticleRepository articles,
        ICurrentUserService currentUser,
        IKnowledgeIndexQueue indexQueue)
    {
        _articles = articles;
        _currentUser = currentUser;
        _indexQueue = indexQueue;
    }

    private bool IsStaff => _currentUser.Role is UserRole.Admin or UserRole.Engineer;

    public async Task<List<KnowledgeArticleDto>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        var articles = await _articles.GetAllAsync(includeInternal: IsStaff, cancellationToken);
        return articles.Select(ToDto).ToList();
    }

    public async Task<ApiResponse<KnowledgeArticleDto>> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var article = await _articles.GetByIdAsync(id, cancellationToken);
        if (article is null || (!IsStaff && article.Visibility != KnowledgeVisibility.Public))
            return NotFound();

        return new ApiResponse<KnowledgeArticleDto> { Success = true, Message = "Article retrieved.", Data = ToDto(article) };
    }

    public async Task<ApiResponse<KnowledgeArticleDto>> CreateAsync(SaveKnowledgeArticleRequest request, CancellationToken cancellationToken = default)
    {
        var errors = Validate(request);
        if (errors.Count > 0)
            return Invalid(errors);

        var article = new KnowledgeArticle
        {
            Id = Guid.NewGuid(),
            Title = request.Title.Trim(),
            Content = request.Content.Trim(),
            Category = request.Category,
            Visibility = request.Visibility,
            CreatedByUserId = _currentUser.UserId,
            CreatedAtUtc = DateTime.UtcNow
        };

        await _articles.AddAsync(article, cancellationToken);
        _indexQueue.EnqueueArticle(article.Id);

        return new ApiResponse<KnowledgeArticleDto> { Success = true, Message = "Article created.", Data = ToDto(article) };
    }

    public async Task<ApiResponse<KnowledgeArticleDto>> UpdateAsync(Guid id, SaveKnowledgeArticleRequest request, CancellationToken cancellationToken = default)
    {
        var article = await _articles.GetByIdAsync(id, cancellationToken);
        if (article is null)
            return NotFound();

        var errors = Validate(request);
        if (errors.Count > 0)
            return Invalid(errors);

        article.Title = request.Title.Trim();
        article.Content = request.Content.Trim();
        article.Category = request.Category;
        article.Visibility = request.Visibility;
        article.UpdatedByUserId = _currentUser.UserId;
        article.UpdatedAtUtc = DateTime.UtcNow;

        await _articles.UpdateAsync(article, cancellationToken);
        _indexQueue.EnqueueArticle(article.Id);

        return new ApiResponse<KnowledgeArticleDto> { Success = true, Message = "Article updated.", Data = ToDto(article) };
    }

    public async Task<ApiResponse<bool>> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var article = await _articles.GetByIdAsync(id, cancellationToken);
        if (article is null)
            return new ApiResponse<bool> { Success = false, Message = "Article not found.", Errors = new List<string> { "No article exists with the provided id." } };

        await _articles.DeleteAsync(article, cancellationToken);
        // The indexer removes the chunks of a source that no longer exists
        _indexQueue.EnqueueArticle(id);

        return new ApiResponse<bool> { Success = true, Message = "Article deleted.", Data = true };
    }

    private static List<string> Validate(SaveKnowledgeArticleRequest request)
    {
        var errors = new List<string>();
        var title = request.Title?.Trim() ?? string.Empty;
        var content = request.Content?.Trim() ?? string.Empty;

        if (title.Length is < TitleMin or > TitleMax)
            errors.Add($"The title must contain between {TitleMin} and {TitleMax} characters.");
        if (content.Length is < ContentMin or > ContentMax)
            errors.Add($"The content must contain between {ContentMin} and {ContentMax} characters.");
        if (!Enum.IsDefined(request.Visibility))
            errors.Add("Unknown visibility.");
        if (request.Category is not null && !Enum.IsDefined(request.Category.Value))
            errors.Add("Unknown category.");

        return errors;
    }

    private static KnowledgeArticleDto ToDto(KnowledgeArticle article) => new()
    {
        Id = article.Id,
        Title = article.Title,
        Content = article.Content,
        Category = article.Category,
        Visibility = article.Visibility,
        CreatedByUserId = article.CreatedByUserId,
        CreatedAtUtc = article.CreatedAtUtc,
        UpdatedAtUtc = article.UpdatedAtUtc
    };

    private static ApiResponse<KnowledgeArticleDto> NotFound() => new()
    {
        Success = false,
        Message = "Article not found.",
        Errors = new List<string> { "No article exists with the provided id." }
    };

    private static ApiResponse<KnowledgeArticleDto> Invalid(List<string> errors) => new()
    {
        Success = false,
        Message = "Invalid article.",
        Errors = errors
    };
}
