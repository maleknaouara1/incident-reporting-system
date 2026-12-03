using IncidentReporting.Domain.Enums;

namespace IncidentReporting.Application.Knowledge;

public sealed record AdvisorSource(int Number, KnowledgeSourceType SourceType, string Title, string Text);

public sealed record AdvisorAnswer(
    string Answer,
    string GeneratedBy,
    string Provider,
    string Model,
    string PromptVersion,
    int LatencyMs,
    bool UsedFallback,
    bool InjectionSuspected);

// Writes a proposed resolution for an incident from retrieved sources (the "G" of RAG)
public interface IResolutionAdvisor
{
    Task<AdvisorAnswer> AdviseAsync(string title, string description, IReadOnlyList<AdvisorSource> sources, CancellationToken cancellationToken = default);
}
