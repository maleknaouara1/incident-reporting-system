using IncidentReporting.Application.Knowledge;
using IncidentReporting.Domain.Entities;
using IncidentReporting.Domain.Enums;
using Xunit;

namespace IncidentReporting.UnitTests.Knowledge;

public class KnowledgeDocumentsTests
{
    [Fact]
    public void AnIncidentDocumentHasItsResolutionButNotTheEmailFooter()
    {
        var incident = new Incident
        {
            Title = "VPN en panne",
            Description = "Le VPN ne marche plus.\n\n--- Reported via email from a@b.test at 2026-11-11 08:00:00Z ---",
            Status = IncidentStatus.Resolved,
            ResolutionNotes = "Certificat renouvelé."
        };

        var text = KnowledgeDocuments.ForIncident(incident);

        Assert.Equal("VPN en panne\nLe VPN ne marche plus.\n\nResolution: Certificat renouvelé.", text.Replace("\r", ""));
    }

    [Fact]
    public void AResolvedIncidentWithoutNotesUsesItsLastComments()
    {
        var incident = new Incident { Status = IncidentStatus.Closed };
        incident.Comments.Add(new IncidentComment { Message = "Je regarde.", CreatedAtUtc = DateTime.UtcNow.AddHours(-3) });
        incident.Comments.Add(new IncidentComment { Message = "Câble remplacé.", CreatedAtUtc = DateTime.UtcNow.AddHours(-2) });
        incident.Comments.Add(new IncidentComment { Message = "Tout fonctionne.", CreatedAtUtc = DateTime.UtcNow.AddHours(-1) });

        Assert.Equal("Câble remplacé. Tout fonctionne.", KnowledgeDocuments.ResolutionOf(incident));
        Assert.Null(KnowledgeDocuments.ResolutionOf(new Incident { Status = IncidentStatus.InProgress, Comments = incident.Comments }));
    }

    [Fact]
    public void LongArticlesAreSplitInOverlappingChunksThatKeepTheTitle()
    {
        var paragraph = string.Join(" ", Enumerable.Repeat("Vérifier la configuration du pare-feu.", 20));
        var article = new KnowledgeArticle { Title = "Pare-feu", Content = string.Join("\n\n", Enumerable.Repeat(paragraph, 6)) };

        var chunks = KnowledgeDocuments.ForArticle(article);

        Assert.True(chunks.Count > 1);
        Assert.All(chunks, chunk => Assert.StartsWith("Pare-feu", chunk));
        Assert.All(chunks, chunk => Assert.True(chunk.Length <= KnowledgeDocuments.ChunkSize + "Pare-feu\n".Length));
    }

    [Fact]
    public void VectorsSurviveTheRoundTripToBytes()
    {
        var vector = new[] { 0.5f, -1.25f, 3f };
        Assert.Equal(vector, KnowledgeDocuments.ToVector(KnowledgeDocuments.ToBytes(vector)));
    }
}
