using IncidentReporting.Application.Copilot.Dtos;

namespace IncidentReporting.Application.Copilot;

public sealed record CopilotAnswer(
    string Answer,
    string Model,
    string Provider,
    IReadOnlyList<string> ToolsUsed,
    IReadOnlyList<CopilotSourceDto> Sources,
    int LatencyMs);

// The language model behind the copilot and the drafts (null answers when none is configured)
public interface ICopilotModel
{
    bool IsAvailable { get; }

    Task<CopilotAnswer> AskAsync(IncidentFacts facts, IReadOnlyList<CopilotMessageDto> conversation, CancellationToken cancellationToken = default);

    // Free text written from the incident facts for a draft; the instruction says what to write
    Task<(string Text, string Model, int LatencyMs)?> WriteAsync(IncidentFacts facts, string instruction, CancellationToken cancellationToken = default);
}
