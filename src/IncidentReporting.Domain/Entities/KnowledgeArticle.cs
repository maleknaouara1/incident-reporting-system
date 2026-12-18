using IncidentReporting.Domain.Enums;

namespace IncidentReporting.Domain.Entities;

// A runbook, procedure or known fix written by the team
public class KnowledgeArticle
{
    public Guid Id { get; set; }

    public string Title { get; set; } = string.Empty;

    public string Content { get; set; } = string.Empty;

    public IncidentCategory? Category { get; set; }

    public KnowledgeVisibility Visibility { get; set; } = KnowledgeVisibility.Internal;

    public Guid CreatedByUserId { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public Guid? UpdatedByUserId { get; set; }

    public DateTime? UpdatedAtUtc { get; set; }
}
