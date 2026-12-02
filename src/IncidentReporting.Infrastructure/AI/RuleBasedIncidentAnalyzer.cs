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
            "compromis", "compromised", "suspect", "suspicious", "spam", "antivirus", "certificat", "certificate",
            "ssl", "tls", "menace", "threat"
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
            "oracle", "mongodb", "sql server", "deadlocks", "transaction", "transactions", "listener", "bdd", "ora"
        }),
        (IncidentCategory.Network, new[]
        {
            "reseau", "network", "vpn", "wifi", "wi-fi", "internet", "dns", "proxy", "firewall", "pare-feu",
            "routeur", "router", "switch", "latence", "latency", "ping", "bande passante", "bandwidth", "ethernet",
            "packet loss", "perte de paquets", "nslookup"
        }),
        (IncidentCategory.Infrastructure, new[]
        {
            "serveur", "server", "disque", "disk", "stockage", "storage", "cpu", "memoire", "memory", "ram", "cloud",
            "machine virtuelle", "virtual machine", "vm", "datacenter", "electricite", "power", "imprimante", "printer",
            "sauvegarde", "backup", "pc", "ordinateur", "laptop", "portable", "poste", "workstation", "scanner",
            "climatisation", "air conditioning", "cooling", "salle serveur", "server room", "messagerie"
        }),
        (IncidentCategory.Application, new[]
        {
            "application", "appli", "logiciel", "software", "site", "website", "page", "bug", "erreur 500", "error 500",
            "ecran", "screen", "bouton", "button", "formulaire", "form", "api", "plugin", "mise a jour", "update",
            "teams", "outlook", "excel", "export", "crm", "erp", "mobile app"
        })
    };

    private static readonly string[] CriticalKeywords =
    {
        "critique", "critical", "production arretee", "production a l'arret", "tous les utilisateurs", "all users",
        "plus personne", "nobody can", "fuite de donnees", "data leak", "data breach", "ransomware", "rancongiciel",
        "panne generale", "totalement hors service", "nobody", "no one", "everyone", "personne ne", "personne n'a",
        "tout le monde", "customers cannot", "clients ne peuvent", "cannot pay", "corrompu", "corrompue", "corrupted",
        "temperature alarm", "alarme de temperature", "cooling", "climatisation", "air conditioning", "breach",
        "ransom", "core switch"
    };

    private static readonly string[] HighKeywords =
    {
        "urgent", "urgence", "bloquant", "blocking", "blocked", "bloque", "panne", "outage", "down", "crash", "plante",
        "impossible", "ne fonctionne plus", "ne marche plus", "hors service", "hs", "arret", "coupure", "inaccessible",
        "unavailable", "asap", "indisponible", "full", "plein", "pleine", "sature", "saturated", "expire", "expired",
        "every workstation", "all workstations", "tous les postes", "aucun poste", "deadlocks", "phishing"
    };

    private static readonly string[] MediumKeywords =
    {
        "lent", "lente", "lenteur", "slow", "erreur", "error", "intermittent", "warning", "degrade", "degraded",
        "ne fonctionne pas", "ne marche pas", "not working", "echec", "failed", "failure", "timeout", "times out",
        "ne demarre plus", "ne se lance plus", "crashes", "echoue", "echouee"
    };

    // Words that say "something is wrong": without one of them (or a security keyword) it's not an incident
    private static readonly string[] ProblemKeywords =
    {
        "incident", "probleme", "problem", "issue", "panne", "outage", "bug", "erreur", "error", "impossible",
        "ne fonctionne pas", "ne fonctionne plus", "ne marche pas", "ne marche plus", "not working", "doesn't work",
        "bloque", "blocked", "down", "crash", "plante", "lent", "lente", "lenteur", "slow", "echec", "failed", "failure",
        "hs", "hors service", "coupure", "inaccessible", "unavailable", "urgent", "alerte", "alert", "anomalie",
        "dysfonctionnement", "broken", "casse", "perdu", "lost", "failing", "fails", "fail", "echoue", "echouee",
        "oublie", "forgot", "forgotten", "denied", "refuse", "full", "plein", "pleine", "sature", "saturated",
        "out of memory", "timeout", "times out", "expire", "expired", "corrompu", "corrompue", "corrupted", "disparu",
        "missing", "never arrives", "n'arrive pas", "ne recois plus", "ne demarre plus", "ne se lance plus",
        "ne s'allume plus", "won't start", "does not start", "loop", "boucle", "packet loss", "perte de paquets",
        "do not resolve", "does not resolve", "error 500", "erreur 500", "stopped", "alarm", "alarme", "deadlock",
        "deadlocks", "cannot", "can't", "unable", "ne peux plus", "ne peut plus", "ne peux pas", "plus d'internet",
        "pas d'internet", "no internet", "no network", "pas de reseau", "eteint", "indisponible", "crashes",
        "ne fait rien", "infected", "infecte", "encrypted", "chiffres", "locked", "verrouille", "suspect", "suspicious"
    };

    // Small, cosmetic or single-device problems: never above Medium unless something critical is said
    private static readonly string[] MinorKeywords =
    {
        "imprimante", "printer", "scanner", "bouton", "button", "formulaire", "cosmetique", "cosmetic", "typo", "faute"
    };

    public const string ModelName = "keyword-rules-v2";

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

        if (priority == IncidentPriority.High && Matches(text, MinorKeywords).Count > 0)
            priority = IncidentPriority.Medium;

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
            IsUrgent = priority >= IncidentPriority.High,
            Provider = "rules",
            Model = ModelName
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
