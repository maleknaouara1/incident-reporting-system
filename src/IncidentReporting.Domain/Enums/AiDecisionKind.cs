namespace IncidentReporting.Domain.Enums;

public enum AiDecisionKind
{
    // Category / priority / "is it an incident" for a new report
    Triage = 1,

    // A proposed resolution built from the knowledge base (RAG)
    Suggestion = 2
}
