namespace IncidentReporting.Domain.Enums;

public enum KnowledgeVisibility
{
    // Every signed-in user (self-service help for Reporters)
    Public = 1,

    // Engineers and Admins only (runbooks, internal procedures)
    Internal = 2
}
