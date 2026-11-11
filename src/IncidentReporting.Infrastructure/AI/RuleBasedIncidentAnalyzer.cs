using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using IncidentReporting.Application.AI;
using IncidentReporting.Application.AI.Dtos;
using IncidentReporting.Domain.Enums;

namespace IncidentReporting.Infrastructure.AI;

// Keyword triage in French and English. Used when no AI key is configured and as the
// fallback when the AI call fails. Matches whole words on accent-free lowercase text.
public class RuleBasedIncidentAnalyzer : IAiIncidentAnalyzer
{
    private const double Confidence = 0.6;

    // Checked in this order when scores tie: the more sensitive category wins
    private static readonly (IncidentCategory Category, string[] Keywords)[] CategoryRules =
    {
        (IncidentCategory.Security, new[]
        {
            "securite", "security", "piratage", "pirate", "hack", "hacked", "hacker", "phishing", "hameconnage",
            "virus", "malware", "ransomware", "rancongiciel", "intrusion", "breach", "fuite de donnees", "data leak",
            "compromis", "compromised", "suspect", "suspicious", "spam"
        }),
        (IncidentCategory.Access, new[]
        {
            "mot de passe", "password", "acces", "access", "login", "identifiant", "compte bloque", "compte verrouille",
            "account locked", "locked out", "permission", "permissions", "droits", "authentification", "authentication",
            "2fa", "mfa", "badge", "sso"
        }),
        (IncidentCategory.Database, new[]
        {
            "base de donnees", "database", "sql", "requete", "query", "deadlock", "mysql", "postgres", "postgresql",
            "oracle", "mongodb", "sql server"
        }),
        (IncidentCategory.Network, new[]
        {
            "reseau", "network", "vpn", "wifi", "wi-fi", "internet", "dns", "proxy", "firewall", "pare-feu",
            "routeur", "router", "switch", "latence", "latency", "ping", "bande passante", "bandwidth", "ethernet"
        }),
        (IncidentCategory.Infrastructure, new[]
        {
            "serveur", "server", "disque", "disk", "stockage", "storage", "cpu", "memoire", "memory", "ram", "cloud",
            "machine virtuelle", "virtual machine", "vm", "datacenter", "electricite", "power", "imprimante", "printer",
            "sauvegarde", "backup"
        }),
        (IncidentCategory.Application, new[]
        {
            "application", "appli", "logiciel", "software", "site", "website", "page", "bug", "erreur 500", "error 500",
            "ecran", "screen", "bouton", "button", "formulaire", "form", "api", "plugin", "mise a jour", "update"
        })
    };

    private static readonly string[] CriticalKeywords =
    {
        "critique", "critical", "production arretee", "production a l'arret", "tous les utilisateurs", "all users",
        "plus personne", "nobody can", "fuite de donnees", "data leak", "data breach", "ransomware", "rancongiciel",
        "panne generale", "totalement hors service"
    };

    private static readonly string[] HighKeywords =
    {
        "urgent", "urgence", "bloquant", "blocking", "blocked", "bloque", "panne", "outage", "down", "crash", "plante",
        "impossible", "ne fonctionne plus", "ne marche plus", "hors service", "hs", "arret", "coupure", "inaccessible",
        "unavailable", "asap"
    };

    private static readonly string[] MediumKeywords =
    {
        "lent", "lente", "lenteur", "slow", "erreur", "error", "intermittent", "warning", "degrade", "degraded",
        "ne fonctionne pas", "ne marche pas", "not working", "echec", "failed", "failure"
    };

    // Words that say "something is wrong": without one of them (or a security keyword) it's not an incident
    private static readonly string[] ProblemKeywords =
    {
        "incident", "probleme", "problem", "issue", "panne", "outage", "bug", "erreur", "error", "impossible",
        "ne fonctionne pas", "ne fonctionne plus", "ne marche pas", "ne marche plus", "not working", "doesn't work",
        "bloque", "blocked", "down", "crash", "plante", "lent", "lente", "lenteur", "slow", "echec", "failed", "failure",
        "hs", "hors service", "coupure", "inaccessible", "unavailable", "urgent", "alerte", "alert", "anomalie",
        "dysfonctionnement", "broken", "casse", "perdu", "lost"
    };

    private static readonly Dictionary<string, Regex> PatternCache = new();

    public Task<AiAnalysisResultDto> AnalyzeIncidentAsync(string title, string description, CancellationToken cancellationToken = default)
    {
        var text = Normalize($"{title}\n{description}");

        var matchedPhrases = new List<string>();

        var (category, categoryMatches) = PickCategory(text);
        matchedPhrases.AddRange(categoryMatches);

        var priority = IncidentPriority.Low;
        var critical = Matches(text, CriticalKeywords);
        var high = Matches(text, HighKeywords);
        var medium = Matches(text, MediumKeywords);

        if (critical.Count > 0) priority = IncidentPriority.Critical;
        else if (high.Count > 0) priority = IncidentPriority.High;
        else if (medium.Count > 0) priority = IncidentPriority.Medium;

        // Security issues are never treated as minor
        if (category == IncidentCategory.Security && priority < IncidentPriority.High)
            priority = IncidentPriority.High;

        var problems = Matches(text, ProblemKeywords);
        var isIncident = problems.Count > 0 || category == IncidentCategory.Security;

        matchedPhrases.AddRange(critical.Concat(high).Concat(medium).Concat(problems));
        var keyPhrases = matchedPhrases.Distinct().Take(8).ToList();

        var result = new AiAnalysisResultDto
        {
            IsIncident = isIncident,
            Summary = isIncident
                ? $"Rule-based triage: {category} issue, {priority} priority" +
                  (keyPhrases.Count > 0 ? $" (matched: {string.Join(", ", keyPhrases)})." : ".")
                : "Rule-based triage: no sign of an incident in this message.",
            SuggestedCategory = category,
            SuggestedPriority = priority,
            ConfidenceScore = Confidence,
            Sentiment = priority >= IncidentPriority.High ? "Negative" : "Neutral",
            KeyPhrases = keyPhrases,
            IsUrgent = priority >= IncidentPriority.High
        };

        return Task.FromResult(result);
    }

    private static (IncidentCategory Category, List<string> Matches) PickCategory(string text)
    {
        var best = (Category: IncidentCategory.Other, Matches: new List<string>());

        foreach (var (category, keywords) in CategoryRules)
        {
            var found = Matches(text, keywords);
            // Strictly greater keeps the earlier (more sensitive) category on ties
            if (found.Count > best.Matches.Count)
                best = (category, found);
        }

        return best;
    }

    private static List<string> Matches(string text, IEnumerable<string> keywords) =>
        keywords.Where(keyword => Pattern(keyword).IsMatch(text)).ToList();

    private static Regex Pattern(string keyword)
    {
        lock (PatternCache)
        {
            if (!PatternCache.TryGetValue(keyword, out var regex))
            {
                // Whole words only, so "db" never matches inside another word
                regex = new Regex($@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(keyword)}(?![\p{{L}}\p{{N}}])",
                    RegexOptions.CultureInvariant | RegexOptions.Compiled);
                PatternCache[keyword] = regex;
            }
            return regex;
        }
    }

    // Lowercase, accents removed and typographic apostrophes unified
    internal static string Normalize(string input)
    {
        var decomposed = input.ToLowerInvariant().Replace('’', '\'').Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                builder.Append(c);
        }
        return builder.ToString().Normalize(NormalizationForm.FormC);
    }
}
