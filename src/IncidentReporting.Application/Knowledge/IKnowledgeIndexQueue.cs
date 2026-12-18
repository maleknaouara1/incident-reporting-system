namespace IncidentReporting.Application.Knowledge;

// Asks the background indexer to (re)index a source; never blocks the caller
public interface IKnowledgeIndexQueue
{
    void EnqueueIncident(Guid incidentId);

    void EnqueueArticle(Guid articleId);
}
