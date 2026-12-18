using IncidentReporting.Domain.Enums;

namespace IncidentReporting.Application.Knowledge.Dtos;

public class KnowledgeResultDto
{
    public KnowledgeSourceType SourceType { get; set; }

    public Guid SourceId { get; set; }

    public string Title { get; set; } = string.Empty;

    public string Snippet { get; set; } = string.Empty;

    // How the problem was solved (resolved incidents only)
    public string? Resolution { get; set; }

    // Cosine similarity, 0 to 1
    public double Score { get; set; }

    public IncidentCategory? Category { get; set; }

    public IncidentStatus? Status { get; set; }

    public DateTime CreatedAtUtc { get; set; }
}

public class KnowledgeSearchRequest
{
    public string Query { get; set; } = string.Empty;

    public int MaxResults { get; set; } = 5;
}

public class ResolutionSuggestionDto
{
    public string Answer { get; set; } = string.Empty;

    // "llm", "extractive" or "none"
    public string GeneratedBy { get; set; } = string.Empty;

    public string Model { get; set; } = string.Empty;

    // Numbered as cited in the answer: Sources[0] is [1]
    public List<KnowledgeResultDto> Sources { get; set; } = new();

    // To send feedback on this suggestion
    public Guid? DecisionId { get; set; }
}

public class SuggestionFeedbackRequest
{
    public Guid DecisionId { get; set; }

    public bool Helpful { get; set; }
}

public class KnowledgeArticleDto
{
    public Guid Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public IncidentCategory? Category { get; set; }
    public KnowledgeVisibility Visibility { get; set; }
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? UpdatedAtUtc { get; set; }
}

public class SaveKnowledgeArticleRequest
{
    public string Title { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public IncidentCategory? Category { get; set; }
    public KnowledgeVisibility Visibility { get; set; } = KnowledgeVisibility.Internal;
}

public sealed record DuplicateMatch(Guid IncidentId, string Title, double Score);
