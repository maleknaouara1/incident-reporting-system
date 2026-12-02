using IncidentReporting.Application.Common.Models;
using IncidentReporting.Application.Knowledge.Dtos;

namespace IncidentReporting.Application.Knowledge;

public interface IKnowledgeSearchService
{
    // Self-service search for the signed-in user (only what that user may see)
    Task<List<KnowledgeResultDto>> SearchAsync(string query, int maxResults, CancellationToken cancellationToken = default);

    Task<ApiResponse<List<KnowledgeResultDto>>> GetSimilarIncidentsAsync(Guid incidentId, int maxResults, CancellationToken cancellationToken = default);

    // System use (email intake): an open, recent incident about the same problem
    Task<DuplicateMatch?> FindOpenDuplicateAsync(string title, string description, TimeSpan window, CancellationToken cancellationToken = default);

    Task<ApiResponse<ResolutionSuggestionDto>> GetSuggestionAsync(Guid incidentId, CancellationToken cancellationToken = default);

    Task<ApiResponse<bool>> RecordSuggestionFeedbackAsync(Guid incidentId, SuggestionFeedbackRequest request, CancellationToken cancellationToken = default);
}
