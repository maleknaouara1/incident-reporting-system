namespace IncidentReporting.Domain.Enums;

public enum AiDecisionKind
{
    // Category / priority / "is it an incident" for a new report
    Triage = 1,

    // A proposed resolution built from the knowledge base (RAG)
    Suggestion = 2,

    // A question answered by the Engineer copilot
    Copilot = 3,

    // A reply or post-mortem drafted for an Engineer to edit
    Draft = 4
}
