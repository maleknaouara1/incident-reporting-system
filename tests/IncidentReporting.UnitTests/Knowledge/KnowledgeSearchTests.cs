using IncidentReporting.Application.Common.Settings;
using IncidentReporting.Application.Knowledge;
using IncidentReporting.Application.Knowledge.Dtos;
using IncidentReporting.Domain.Entities;
using IncidentReporting.Domain.Enums;
using IncidentReporting.Infrastructure.AI;
using IncidentReporting.Infrastructure.Knowledge;
using IncidentReporting.UnitTests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace IncidentReporting.UnitTests.Knowledge;

public class KnowledgeSearchTests
{
    private static readonly Guid Rita = Guid.NewGuid();
    private static readonly Guid Omar = Guid.NewGuid();
    private static readonly Guid Dana = Guid.NewGuid();

    private sealed class Bed
    {
        public SimpleIncidentRepository Incidents { get; } = new();
        public InMemoryArticles Articles { get; } = new();
        public InMemoryChunks Chunks { get; } = new();
        public ListVectorStore Store { get; } = new();
        public InMemoryDecisionLogs Decisions { get; } = new();
        public LocalHashingEmbeddingService Embeddings { get; } = new();
        public FixedCurrentUser User { get; } = new(Dana, UserRole.Engineer);

        public KnowledgeIndexer Indexer => new(Incidents, Articles, Chunks, Store, Embeddings, NullLogger<KnowledgeIndexer>.Instance);

        public KnowledgeSearchService Search => new(
            Store, Embeddings, Incidents, User,
            new LlmResolutionAdvisor(null, Options.Create(new AiSettings()), NullLogger<LlmResolutionAdvisor>.Instance),
            Decisions, NullLogger<KnowledgeSearchService>.Instance);

        public async Task<Incident> AddIncidentAsync(string title, string description, Guid owner,
            IncidentStatus status = IncidentStatus.New, string? resolution = null, DateTime? createdAt = null)
        {
            var incident = new Incident
            {
                Id = Guid.NewGuid(), Title = title, Description = description, CreatedByUserId = owner,
                Status = status, ResolutionNotes = resolution, Category = IncidentCategory.Network,
                CreatedAtUtc = createdAt ?? DateTime.UtcNow
            };
            Incidents.Items.Add(incident);
            await Indexer.IndexIncidentAsync(incident.Id);
            return incident;
        }

        public async Task<KnowledgeArticle> AddArticleAsync(string title, string content, KnowledgeVisibility visibility)
        {
            var article = new KnowledgeArticle { Id = Guid.NewGuid(), Title = title, Content = content, Visibility = visibility, CreatedAtUtc = DateTime.UtcNow };
            Articles.Items.Add(article);
            await Indexer.IndexArticleAsync(article.Id);
            return article;
        }
    }

    [Fact]
    public async Task FindsTheSameProblemDescribedWithOtherWords()
    {
        var bed = new Bed();
        var vpn = await bed.AddIncidentAsync("VPN en panne", "Le VPN ne fonctionne plus, impossible de se connecter.", Rita,
            IncidentStatus.Resolved, "Redémarrage du service IKE sur vpn-gw01.");
        await bed.AddIncidentAsync("Imprimante en panne", "L'imprimante du 2e étage n'imprime plus.", Omar, IncidentStatus.Resolved, "Toner changé.");

        var results = await bed.Search.SearchAsync("Impossible de me connecter au VPN", 5);

        Assert.Equal(vpn.Id, results[0].SourceId);
        Assert.Equal("Redémarrage du service IKE sur vpn-gw01.", results[0].Resolution);
        Assert.DoesNotContain(results, r => r.Title == "Imprimante en panne");
    }

    [Fact]
    public async Task ReportersOnlyFindPublicArticlesAndTheirOwnIncidents()
    {
        var bed = new Bed();
        await bed.AddIncidentAsync("VPN en panne", "Le VPN ne fonctionne plus.", Omar, IncidentStatus.Resolved, "Service IKE relancé.");
        var own = await bed.AddIncidentAsync("VPN lent", "Le VPN est très lent.", Rita);
        await bed.AddArticleAsync("VPN : procédure interne", "Relancer le service IKE sur vpn-gw01 avec le compte root.", KnowledgeVisibility.Internal);
        var help = await bed.AddArticleAsync("VPN : que faire en cas de panne", "Redémarrez le client VPN puis votre ordinateur.", KnowledgeVisibility.Public);

        bed.User.UserId = Rita;
        bed.User.Role = UserRole.Reporter;
        var results = await bed.Search.SearchAsync("VPN en panne", 10);

        Assert.Equal(new[] { help.Id, own.Id }.OrderBy(x => x), results.Select(r => r.SourceId).OrderBy(x => x));
    }

    [Fact]
    public async Task SimilarIncidentsExcludeTheIncidentItselfAndHideOtherIncidentsFromReporters()
    {
        var bed = new Bed();
        var mine = await bed.AddIncidentAsync("VPN en panne", "Le VPN ne fonctionne plus.", Rita);
        var other = await bed.AddIncidentAsync("Panne du VPN", "VPN hors service depuis 9h.", Omar);

        var staffView = await bed.Search.GetSimilarIncidentsAsync(mine.Id, 5);
        Assert.Equal(new[] { other.Id }, staffView.Data!.Select(r => r.SourceId));

        bed.User.UserId = Rita;
        bed.User.Role = UserRole.Reporter;
        var reporterView = await bed.Search.GetSimilarIncidentsAsync(mine.Id, 5);
        Assert.Empty(reporterView.Data!);

        var notTheirs = await bed.Search.GetSimilarIncidentsAsync(other.Id, 5);
        Assert.False(notTheirs.Success);
    }

    [Fact]
    public async Task ADuplicateIsAnOpenRecentIncidentAboutTheSameProblem()
    {
        var bed = new Bed();
        var open = await bed.AddIncidentAsync("VPN en panne", "Le VPN ne fonctionne plus depuis ce matin, impossible de se connecter.", Omar, IncidentStatus.InProgress);

        var match = await bed.Search.FindOpenDuplicateAsync("Panne VPN", "Impossible de me connecter au VPN, il ne fonctionne plus.", TimeSpan.FromHours(72));

        Assert.Equal(open.Id, match?.IncidentId);
    }

    [Fact]
    public async Task ResolvedOldOrMerelyRelatedIncidentsAreNotDuplicates()
    {
        var bed = new Bed();
        await bed.AddIncidentAsync("VPN en panne", "Le VPN ne fonctionne plus.", Omar, IncidentStatus.Resolved, "IKE relancé.");
        await bed.AddIncidentAsync("VPN en panne", "Le VPN ne fonctionne plus.", Omar, createdAt: DateTime.UtcNow.AddDays(-5));
        await bed.AddIncidentAsync("Lenteur du VPN", "Le VPN est très lent l'après-midi.", Omar);

        var match = await bed.Search.FindOpenDuplicateAsync("VPN en panne", "Le VPN ne fonctionne plus.", TimeSpan.FromHours(72));

        Assert.Null(match);
    }

    [Fact]
    public async Task TwoServersAreTwoProblemsEvenWithTheSameWords()
    {
        var bed = new Bed();
        await bed.AddIncidentAsync("Serveur SRV-WEB02 inaccessible", "Le serveur SRV-WEB02 ne répond plus.", Omar);
        var db = await bed.AddIncidentAsync("SRV-DB01 down", "ORA-12541 when connecting to SRV-DB01.", Omar);

        var match = await bed.Search.FindOpenDuplicateAsync("Serveur SRV-DB01 inaccessible", "Le serveur SRV-DB01 ne répond plus, erreur ORA-12541.", TimeSpan.FromHours(72));

        Assert.Equal(db.Id, match?.IncidentId);
    }

    [Fact]
    public async Task ASuggestionCitesResolvedIncidentsAndArticlesAndIsLogged()
    {
        var bed = new Bed();
        var solved = await bed.AddIncidentAsync("VPN en panne", "Le VPN ne fonctionne plus.", Omar, IncidentStatus.Resolved, "Redémarrage du service IKE.");
        await bed.AddIncidentAsync("VPN en panne aussi", "Le VPN ne fonctionne plus.", Omar); // not solved: no evidence
        var current = await bed.AddIncidentAsync("Panne VPN", "Plus aucun accès VPN.", Rita);

        var response = await bed.Search.GetSuggestionAsync(current.Id);

        Assert.True(response.Success);
        Assert.Equal("extractive", response.Data!.GeneratedBy);
        Assert.Equal(solved.Id, response.Data.Sources[0].SourceId);
        Assert.Contains("Redémarrage du service IKE.", response.Data.Answer);
        var log = Assert.Single(bed.Decisions.Logs);
        Assert.Equal(AiDecisionKind.Suggestion, log.Kind);
        Assert.Equal(response.Data.DecisionId, log.Id);

        var feedback = await bed.Search.RecordSuggestionFeedbackAsync(current.Id, new SuggestionFeedbackRequest { DecisionId = log.Id, Helpful = true });
        Assert.True(feedback.Success);
        Assert.True(log.Helpful);

        var wrongIncident = await bed.Search.RecordSuggestionFeedbackAsync(solved.Id, new SuggestionFeedbackRequest { DecisionId = log.Id, Helpful = false });
        Assert.False(wrongIncident.Success);
    }

    [Fact]
    public async Task WithNothingToCiteTheSuggestionSaysSo()
    {
        var bed = new Bed();
        var current = await bed.AddIncidentAsync("Écran noir", "Mon écran reste noir.", Rita);

        var response = await bed.Search.GetSuggestionAsync(current.Id);

        Assert.Equal("none", response.Data!.GeneratedBy);
        Assert.Empty(response.Data.Sources);
        Assert.Empty(bed.Decisions.Logs);
    }

    [Fact]
    public async Task AnUnchangedSourceIsNotEmbeddedAgainAndADeletedOneDisappears()
    {
        var bed = new Bed();
        var article = await bed.AddArticleAsync("VPN", "Redémarrez le client VPN puis votre ordinateur.", KnowledgeVisibility.Public);
        var writes = bed.Chunks.Writes;

        await bed.Indexer.IndexArticleAsync(article.Id);
        Assert.Equal(writes, bed.Chunks.Writes);

        bed.Articles.Items.Clear();
        await bed.Indexer.IndexArticleAsync(article.Id);
        Assert.Empty(bed.Chunks.Items);
        Assert.Empty(await bed.Search.SearchAsync("client VPN", 5));
    }
}
