using IncidentReporting.Application.Common.Models;
using IncidentReporting.Application.Knowledge;
using IncidentReporting.Application.Knowledge.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace IncidentReporting.API.Controllers;

[ApiController]
[Route("api/knowledge")]
[Authorize]
public class KnowledgeController : ControllerBase
{
    private const string StaffRoles = "Admin,Engineer";

    private readonly IKnowledgeSearchService _search;
    private readonly IKnowledgeArticleService _articles;
    private readonly KnowledgeIndexer _indexer;

    public KnowledgeController(IKnowledgeSearchService search, IKnowledgeArticleService articles, KnowledgeIndexer indexer)
    {
        _search = search;
        _articles = articles;
        _indexer = indexer;
    }

    // Self-service: known fixes for a problem before (or while) reporting it
    [HttpPost("search")]
    [EnableRateLimiting("knowledge")]
    public async Task<ActionResult<ApiResponse<List<KnowledgeResultDto>>>> Search(
        KnowledgeSearchRequest request,
        CancellationToken cancellationToken)
    {
        var results = await _search.SearchAsync(request.Query, request.MaxResults, cancellationToken);
        return Ok(new ApiResponse<List<KnowledgeResultDto>> { Success = true, Message = "Search completed.", Data = results });
    }

    [HttpGet("articles")]
    public async Task<ActionResult<ApiResponse<List<KnowledgeArticleDto>>>> GetArticles(CancellationToken cancellationToken)
    {
        var articles = await _articles.GetAllAsync(cancellationToken);
        return Ok(new ApiResponse<List<KnowledgeArticleDto>> { Success = true, Message = "Articles retrieved.", Data = articles });
    }

    [HttpGet("articles/{id:guid}")]
    public async Task<ActionResult<ApiResponse<KnowledgeArticleDto>>> GetArticle(Guid id, CancellationToken cancellationToken)
    {
        var response = await _articles.GetByIdAsync(id, cancellationToken);
        return response.Success ? Ok(response) : NotFound(response);
    }

    [HttpPost("articles")]
    [Authorize(Roles = StaffRoles)]
    public async Task<ActionResult<ApiResponse<KnowledgeArticleDto>>> CreateArticle(
        SaveKnowledgeArticleRequest request,
        CancellationToken cancellationToken)
    {
        var response = await _articles.CreateAsync(request, cancellationToken);
        return response.Success ? Ok(response) : BadRequest(response);
    }

    [HttpPut("articles/{id:guid}")]
    [Authorize(Roles = StaffRoles)]
    public async Task<ActionResult<ApiResponse<KnowledgeArticleDto>>> UpdateArticle(
        Guid id,
        SaveKnowledgeArticleRequest request,
        CancellationToken cancellationToken)
    {
        var response = await _articles.UpdateAsync(id, request, cancellationToken);
        if (response.Success) return Ok(response);
        return response.Message == "Article not found." ? NotFound(response) : BadRequest(response);
    }

    [HttpDelete("articles/{id:guid}")]
    [Authorize(Roles = StaffRoles)]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteArticle(Guid id, CancellationToken cancellationToken)
    {
        var response = await _articles.DeleteAsync(id, cancellationToken);
        return response.Success ? Ok(response) : NotFound(response);
    }

    // Indexes whatever is missing now instead of waiting for the periodic catch-up
    [HttpPost("reindex")]
    [Authorize(Roles = "Admin")]
    public async Task<ActionResult<ApiResponse<int>>> Reindex(CancellationToken cancellationToken)
    {
        var count = await _indexer.BackfillAsync(cancellationToken);
        return Ok(new ApiResponse<int> { Success = true, Message = $"{count} source(s) indexed.", Data = count });
    }
}
