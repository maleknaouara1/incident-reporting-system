using IncidentReporting.Domain.Enums;
using IncidentReporting.Infrastructure.AI;
using Xunit;

namespace IncidentReporting.UnitTests;

public class RuleBasedIncidentAnalyzerTests
{
    private readonly RuleBasedIncidentAnalyzer _analyzer = new();

    [Theory]
    [InlineData("VPN en panne", "Depuis ce matin le VPN ne fonctionne plus, impossible de se connecter au réseau.", IncidentCategory.Network, IncidentPriority.High)]
    [InlineData("Mot de passe", "Mon compte est bloqué après plusieurs essais de mot de passe.", IncidentCategory.Access, IncidentPriority.High)]
    [InlineData("Lenteur base", "Les requêtes SQL sur la base de données sont très lentes.", IncidentCategory.Database, IncidentPriority.Medium)]
    [InlineData("Phishing", "J'ai reçu un email suspect de phishing, j'ai cliqué sur le lien.", IncidentCategory.Security, IncidentPriority.High)]
    [InlineData("Server down", "The file server is down for all users.", IncidentCategory.Infrastructure, IncidentPriority.Critical)]
    [InlineData("Bug on the site", "Error 500 on the checkout page when I click the button.", IncidentCategory.Application, IncidentPriority.Medium)]
    public async Task ClassifiesFrenchAndEnglishIncidents(string subject, string body, IncidentCategory category, IncidentPriority priority)
    {
        var result = await _analyzer.AnalyzeIncidentAsync(subject, body);

        Assert.True(result.IsIncident);
        Assert.Equal(category, result.SuggestedCategory);
        Assert.Equal(priority, result.SuggestedPriority);
    }

    [Theory]
    [InlineData("Merci", "Merci pour votre aide hier, tout est parfait.")]
    [InlineData("Weekly newsletter", "Here are this week's company news and upcoming events.")]
    [InlineData("Réunion", "Pouvons-nous déplacer la réunion de demain à 14h ?")]
    public async Task IgnoresMessagesThatAreNotIncidents(string subject, string body)
    {
        var result = await _analyzer.AnalyzeIncidentAsync(subject, body);

        Assert.False(result.IsIncident);
    }

    [Fact]
    public async Task MatchesWholeWordsOnly()
    {
        // "db" and "app" must not be found inside other words
        var result = await _analyzer.AnalyzeIncidentAsync("Feedback", "Happy customers, the dashboard feedback is great.");

        Assert.False(result.IsIncident);
        Assert.Equal(IncidentCategory.Other, result.SuggestedCategory);
    }

    [Fact]
    public async Task SecurityIsAlwaysAtLeastHighPriority()
    {
        var result = await _analyzer.AnalyzeIncidentAsync("Question", "I think my laptop has a virus.");

        Assert.True(result.IsIncident);
        Assert.Equal(IncidentCategory.Security, result.SuggestedCategory);
        Assert.True(result.SuggestedPriority >= IncidentPriority.High);
    }

    [Fact]
    public async Task ReportsALowerConfidenceThanAnAi()
    {
        var result = await _analyzer.AnalyzeIncidentAsync("Erreur", "Erreur sur l'imprimante");

        Assert.Equal(0.6, result.ConfidenceScore);
        Assert.Contains("Rule-based triage", result.Summary);
    }
}
