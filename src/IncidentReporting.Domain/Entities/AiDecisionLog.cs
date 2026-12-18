using IncidentReporting.Domain.Enums;

namespace IncidentReporting.Domain.Entities;

// One AI decision, kept so its quality can be measured: what was suggested, by which
// model and prompt, and whether a person later corrected it or found it useful.
public class AiDecisionLog
{
    public Guid Id { get; set; }

    public Guid? IncidentId { get; set; }

    public AiDecisionKind Kind { get; set; }

    // "rules", "openai", "ollama", "extractive"...
    public string Provider { get; set; } = string.Empty;

    public string Model { get; set; } = string.Empty;

    public string PromptVersion { get; set; } = string.Empty;

    public IncidentCategory? SuggestedCategory { get; set; }

    public IncidentPriority? SuggestedPriority { get; set; }

    public double? Confidence { get; set; }

    public int LatencyMs { get; set; }

    // The model was not used (error, invalid answer, suspected prompt injection) and rules decided
    public bool UsedFallback { get; set; }

    public bool InjectionSuspected { get; set; }

    // Final values after people looked at it (equal to the suggestion until someone changes them)
    public IncidentCategory? FinalCategory { get; set; }

    public IncidentPriority? FinalPriority { get; set; }

    public bool Overridden { get; set; }

    public Guid? ReviewedByUserId { get; set; }

    // Suggestion feedback: true = useful, false = not useful, null = no feedback yet
    public bool? Helpful { get; set; }

    public DateTime CreatedAtUtc { get; set; }
}
