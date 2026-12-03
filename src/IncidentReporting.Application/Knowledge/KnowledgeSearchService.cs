using IncidentReporting.Application.Common.Interfaces;
using IncidentReporting.Application.Common.Interfaces.Repositories;
using IncidentReporting.Application.Common.Models;
using IncidentReporting.Application.Knowledge.Dtos;
using IncidentReporting.Domain.Entities;
using IncidentReporting.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace IncidentReporting.Application.Knowledge;

public class KnowledgeSearchService : IKnowledgeSearchService
{
    public const int MaxResultsLimit = 10;
    private const int SnippetLength = 240;
    private const int SuggestionSources = 4;
    private const double CodeBonus = 0.08;
    private const double MaxCodeBonus = 0.16;
    // Both texts name servers/codes and none match: most likely two different problems
    private const double CodeMismatchPenalty = 0.15;

    private readonly IKnowledgeVectorStore _store;
    private readonly IEmbeddingService _embeddings;
    private readonly IIncidentRepository _incidents;
    private readonly ICurrentUserService _currentUser;
    private readonly IResolutionAdvisor _advisor;
    private readonly IAiDecisionLogRepository _decisions;
    private readonly ILogger<KnowledgeSearchService> _logger;

    public KnowledgeSearchService(
        IKnowledgeVectorStore store,
        IEmbeddingService embeddings,
        IIncidentRepository incidents,
        ICurrentUserService currentUser,
        IResolutionAdvisor advisor,
        IAiDecisionLogRepository decisions,
        ILogger<KnowledgeSearchService> logger)
    {
        _store = store;
        _embeddings = embeddings;
        _incidents = incidents;
        _currentUser = currentUser;
        _advisor = advisor;
        _decisions = decisions;
        _logger = logger;
    }

    public async Task<List<KnowledgeResultDto>> SearchAsync(string query, int maxResults, CancellationToken cancellationToken = default)
    {
        query = query?.Trim() ?? string.Empty;
        if (query.Length < 3)
            return new List<KnowledgeResultDto>();

        var hits = await SearchAsync(query, CanSee, Math.Clamp(maxResults, 1, MaxResultsLimit), _embeddings.RelatedThreshold, cancellationToken);
        return hits.Select(ToDto).ToList();
    }

    public async Task<ApiResponse<List<KnowledgeResultDto>>> GetSimilarIncidentsAsync(Guid incidentId, int maxResults, CancellationToken cancellationToken = default)
    {
        var incident = await _incidents.GetByIdAsync(incidentId, cancellationToken);
        if (incident is null || !CanSee(incident))
            return NotFound<List<KnowledgeResultDto>>();

        var hits = await SearchAsync(
            QueryFor(incident),
            chunk => chunk.SourceType == KnowledgeSourceType.Incident && chunk.SourceId != incident.Id && CanSee(chunk),
            Math.Clamp(maxResults, 1, MaxResultsLimit),
            _embeddings.RelatedThreshold,
            cancellationToken);

        return new ApiResponse<List<KnowledgeResultDto>>
        {
            Success = true,
            Message = "Similar incidents retrieved.",
            Data = hits.Select(ToDto).ToList()
        };
    }

    public async Task<DuplicateMatch?> FindOpenDuplicateAsync(string title, string description, TimeSpan window, CancellationToken cancellationToken = default)
    {
        var since = DateTime.UtcNow - window;
        var hits = await SearchAsync(
            $"{title}\n{description}",
            chunk => chunk.SourceType == KnowledgeSourceType.Incident
                && chunk.IncidentStatus is IncidentStatus.New or IncidentStatus.Assigned or IncidentStatus.InProgress
                && chunk.SourceCreatedAtUtc >= since,
            1,
            _embeddings.DuplicateThreshold,
            cancellationToken);

        var best = hits.FirstOrDefault();
        return best is null ? null : new DuplicateMatch(best.Chunk.SourceId, best.Chunk.Title, Math.Round(best.Score, 3));
    }

    public async Task<ApiResponse<ResolutionSuggestionDto>> GetSuggestionAsync(Guid incidentId, CancellationToken cancellationToken = default)
    {
        var incident = await _incidents.GetByIdAsync(incidentId, cancellationToken);
        if (incident is null)
            return NotFound<ResolutionSuggestionDto>();

        // Solved incidents and articles are the only useful evidence
        var hits = await SearchAsync(
            QueryFor(incident),
            chunk => chunk.SourceId != incident.Id
                && (chunk.SourceType == KnowledgeSourceType.Article || chunk.HasResolution),
            SuggestionSources,
            _embeddings.RelatedThreshold,
            cancellationToken);

        if (hits.Count == 0)
        {
            return new ApiResponse<ResolutionSuggestionDto>
            {
                Success = true,
                Message = "No knowledge found for this incident yet.",
                Data = new ResolutionSuggestionDto
                {
                    Answer = "No similar resolved incident or article was found yet. Once incidents like this one are resolved with notes, suggestions will appear here.",
                    GeneratedBy = "none"
                }
            };
        }

        var sources = hits
            .Select((hit, index) => new AdvisorSource(index + 1, hit.Chunk.SourceType, hit.Chunk.Title, hit.Chunk.Text))
            .ToList();
        var answer = await _advisor.AdviseAsync(incident.Title, incident.Description, sources, cancellationToken);

        var decision = new AiDecisionLog
        {
            Id = Guid.NewGuid(),
            IncidentId = incident.Id,
            Kind = AiDecisionKind.Suggestion,
            Provider = answer.Provider,
            Model = answer.Model,
            PromptVersion = answer.PromptVersion,
            Confidence = Math.Round(hits[0].Score, 3),
            LatencyMs = answer.LatencyMs,
            UsedFallback = answer.UsedFallback,
            InjectionSuspected = answer.InjectionSuspected,
            CreatedAtUtc = DateTime.UtcNow
        };
        await _decisions.AddAsync(decision, cancellationToken);

        return new ApiResponse<ResolutionSuggestionDto>
        {
            Success = true,
            Message = "Suggestion generated.",
            Data = new ResolutionSuggestionDto
            {
                Answer = answer.Answer,
                GeneratedBy = answer.GeneratedBy,
                Model = answer.Model,
                Sources = hits.Select(ToDto).ToList(),
                DecisionId = decision.Id
            }
        };
    }

    public async Task<ApiResponse<bool>> RecordSuggestionFeedbackAsync(Guid incidentId, SuggestionFeedbackRequest request, CancellationToken cancellationToken = default)
    {
        var decision = await _decisions.GetByIdAsync(request.DecisionId, cancellationToken);
        if (decision is null || decision.IncidentId != incidentId || decision.Kind != AiDecisionKind.Suggestion)
            return NotFound<bool>();

        decision.Helpful = request.Helpful;
        decision.ReviewedByUserId = _currentUser.UserId;
        await _decisions.UpdateAsync(decision, cancellationToken);

        return new ApiResponse<bool> { Success = true, Message = "Thanks for the feedback.", Data = true };
    }

    // Best chunk per source, ranked by similarity plus a bonus for shared error codes / host names
    private async Task<List<KnowledgeHit>> SearchAsync(
        string query,
        Func<KnowledgeChunkInfo, bool> filter,
        int maxResults,
        double threshold,
        CancellationToken cancellationToken)
    {
        float[] vector;
        try
        {
            vector = (await _embeddings.EmbedAsync(new[] { query }, cancellationToken))[0];
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Search is a help, never a blocker
            _logger.LogError(ex, "Knowledge search failed while embedding the query.");
            return new List<KnowledgeHit>();
        }

        var candidates = await _store.SearchAsync(vector, filter, maxResults * 5, cancellationToken);
        var queryCodes = TextTokenizer.CodeTokens(query);

        return candidates
            .Select(hit => hit with { Score = AdjustForIdentifiers(hit.Score, queryCodes, hit.Chunk.Text) })
            .GroupBy(hit => (hit.Chunk.SourceType, hit.Chunk.SourceId))
            .Select(group => group.MaxBy(hit => hit.Score)!)
            .Where(hit => hit.Score >= threshold)
            .OrderByDescending(hit => hit.Score)
            .Take(maxResults)
            .ToList();
    }

    public static double AdjustForIdentifiers(double score, HashSet<string> queryCodes, string text)
    {
        if (queryCodes.Count == 0)
            return score;

        var codes = TextTokenizer.CodeTokens(text);
        if (codes.Count == 0)
            return score;

        var shared = codes.Count(queryCodes.Contains);
        return shared == 0
            ? Math.Max(0, score - CodeMismatchPenalty)
            : Math.Min(1, score + Math.Min(MaxCodeBonus, shared * CodeBonus));
    }

    private static string QueryFor(Incident incident) => $"{incident.Title}\n{incident.Description}";

    private bool IsStaff => _currentUser.Role is UserRole.Admin or UserRole.Engineer;

    // Reporters see public articles and their own incidents; staff see everything
    private bool CanSee(KnowledgeChunkInfo chunk) =>
        IsStaff
        || (chunk.SourceType == KnowledgeSourceType.Article && chunk.Visibility == KnowledgeVisibility.Public)
        || (chunk.SourceType == KnowledgeSourceType.Incident && chunk.OwnerUserId == _currentUser.UserId);

    private bool CanSee(Incident incident) => IsStaff || incident.CreatedByUserId == _currentUser.UserId;

    private static KnowledgeResultDto ToDto(KnowledgeHit hit)
    {
        var text = hit.Chunk.Text;
        string? resolution = null;
        var resolutionIndex = text.IndexOf("\nResolution: ", StringComparison.Ordinal);
        if (hit.Chunk.SourceType == KnowledgeSourceType.Incident && resolutionIndex >= 0)
        {
            resolution = text[(resolutionIndex + "\nResolution: ".Length)..].Trim();
            text = text[..resolutionIndex];
        }

        // The first line is the title
        var newline = text.IndexOf('\n');
        var body = newline >= 0 ? text[(newline + 1)..] : text;
        body = string.Join(' ', body.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        return new KnowledgeResultDto
        {
            SourceType = hit.Chunk.SourceType,
            SourceId = hit.Chunk.SourceId,
            Title = hit.Chunk.Title,
            Snippet = body.Length > SnippetLength ? body[..SnippetLength].TrimEnd() + "..." : body,
            Resolution = resolution,
            Score = Math.Round(hit.Score, 3),
            Category = hit.Chunk.Category,
            Status = hit.Chunk.IncidentStatus,
            CreatedAtUtc = hit.Chunk.SourceCreatedAtUtc
        };
    }

    private static ApiResponse<T> NotFound<T>() => new()
    {
        Success = false,
        Message = "Incident not found.",
        Errors = new List<string> { "No incident exists with the provided id." }
    };
}
