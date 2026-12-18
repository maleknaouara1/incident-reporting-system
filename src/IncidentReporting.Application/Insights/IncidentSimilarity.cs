using IncidentReporting.Application.AI.Safety;
using IncidentReporting.Application.Knowledge;
using IncidentReporting.Domain.Entities;
using IncidentReporting.Domain.Enums;

namespace IncidentReporting.Application.Insights;

// Vectors for a set of incidents (stored ones when indexed, computed otherwise) and their similarity
public class IncidentSimilarity
{
    private readonly IEmbeddingService _embeddings;
    private readonly IKnowledgeVectorStore _store;

    public IncidentSimilarity(IEmbeddingService embeddings, IKnowledgeVectorStore store)
    {
        _embeddings = embeddings;
        _store = store;
    }

    public double ClusterThreshold => _embeddings.ClusterThreshold;

    public double TopicThreshold => (_embeddings.RelatedThreshold + _embeddings.ClusterThreshold) / 2;

    public async Task<Dictionary<Guid, float[]>> VectorsAsync(IReadOnlyCollection<Incident> incidents, CancellationToken cancellationToken)
    {
        var vectors = new Dictionary<Guid, float[]>();
        var missing = new List<Incident>();

        foreach (var incident in incidents)
        {
            var stored = await _store.GetVectorAsync(KnowledgeSourceType.Incident, incident.Id, cancellationToken);
            if (stored is not null) vectors[incident.Id] = stored;
            else missing.Add(incident);
        }

        if (missing.Count > 0)
        {
            var texts = missing.Select(Text).Select(t => _embeddings.IsExternal ? PiiRedactor.Redact(t) : t).ToList();
            var computed = await _embeddings.EmbedAsync(texts, cancellationToken);
            for (var i = 0; i < missing.Count; i++)
                vectors[missing[i].Id] = computed[i];
        }

        return vectors;
    }

    // Cosine similarity adjusted for error codes / host names (different servers are different problems)
    public static double Similarity(Incident a, float[] va, Incident b, float[] vb)
    {
        if (va.Length != vb.Length) return 0;
        double dot = 0;
        for (var i = 0; i < va.Length; i++) dot += va[i] * vb[i];
        return KnowledgeSearchService.AdjustForIdentifiers(dot, TextTokenizer.CodeTokens(Text(a)), Text(b));
    }

    public static string Text(Incident incident) => KnowledgeDocuments.ForIncident(new Incident
    {
        Title = incident.Title,
        Description = incident.Description,
        Status = IncidentStatus.New
    });
}
