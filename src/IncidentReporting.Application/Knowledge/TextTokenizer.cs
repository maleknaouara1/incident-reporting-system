using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace IncidentReporting.Application.Knowledge;

// French/English tokenizer for incident text: lowercase, no accents, no stop words,
// light stemming and a small FR/EN vocabulary so "panne" and "outage" meet.
public static partial class TextTokenizer
{
    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        // English
        "the", "a", "an", "and", "or", "but", "is", "are", "was", "were", "be", "been", "it", "its", "this", "that",
        "these", "those", "to", "of", "in", "on", "at", "for", "with", "from", "by", "as", "we", "you", "they", "he",
        "she", "i", "my", "our", "your", "me", "us", "can", "cannot", "not", "no", "do", "does", "did", "have", "has",
        "had", "will", "would", "could", "should", "please", "hello", "hi", "thanks", "thank", "since", "when", "there",
        "what", "which", "who", "all", "any", "some", "more", "very", "just", "also", "so", "if", "then", "than", "into",
        "about", "again", "still", "now", "today", "morning",
        // French
        "le", "la", "les", "un", "une", "des", "du", "de", "d", "l", "et", "ou", "mais", "est", "sont", "etait", "ete",
        "il", "elle", "ils", "elles", "on", "nous", "vous", "je", "j", "tu", "me", "m", "te", "se", "s", "ce", "cet",
        "cette", "ces", "ca", "cela", "qui", "que", "qu", "quoi", "dont", "dans", "sur", "sous", "pour", "par", "avec",
        "sans", "en", "au", "aux", "mon", "ma", "mes", "notre", "nos", "votre", "vos", "leur", "leurs", "son", "sa", "ses",
        "ne", "pas", "plus", "tres", "aussi", "si", "a", "y", "bonjour", "merci", "svp", "depuis", "ce", "matin",
        "aujourd", "hui", "encore", "toujours", "tout", "tous", "toute", "toutes", "fait", "faire", "avoir", "etre",
        "peux", "peut", "pouvez", "arrive", "n", "c"
    };

    // Different words, same meaning: mapped to one token before matching
    private static readonly Dictionary<string, string> Synonyms = new(StringComparer.Ordinal)
    {
        ["panne"] = "down", ["outage"] = "down", ["hs"] = "down", ["inaccessible"] = "down", ["unreachable"] = "down",
        ["unavailable"] = "down", ["indisponible"] = "down", ["crash"] = "down", ["plante"] = "down", ["tombe"] = "down",
        ["lent"] = "slow", ["lente"] = "slow", ["lenteur"] = "slow", ["lenteurs"] = "slow", ["latence"] = "slow", ["latency"] = "slow",
        ["connexion"] = "login", ["connection"] = "login", ["connecter"] = "login", ["logon"] = "login", ["signin"] = "login", ["authentification"] = "login", ["authentication"] = "login",
        ["mdp"] = "password", ["passe"] = "password", ["pwd"] = "password",
        ["imprimante"] = "printer", ["impression"] = "printer", ["imprimer"] = "printer", ["print"] = "printer",
        ["reseau"] = "network", ["wifi"] = "network", ["internet"] = "network",
        ["bdd"] = "database", ["db"] = "database", ["sql"] = "database", ["donnee"] = "database", ["donnees"] = "database",
        ["serveur"] = "server", ["serveurs"] = "server",
        ["courriel"] = "email", ["mail"] = "email", ["messagerie"] = "email", ["outlook"] = "email", ["mails"] = "email",
        ["acces"] = "access", ["droits"] = "access", ["permission"] = "access", ["permissions"] = "access",
        ["erreur"] = "error", ["errors"] = "error", ["echec"] = "error", ["failed"] = "error", ["failure"] = "error", ["fail"] = "error",
        ["bloque"] = "locked", ["blocked"] = "locked", ["verrouille"] = "locked", ["lockout"] = "locked",
        ["ecran"] = "screen", ["moniteur"] = "screen", ["monitor"] = "screen",
        ["ordinateur"] = "computer", ["pc"] = "computer", ["laptop"] = "computer", ["portable"] = "computer",
        ["fuite"] = "leak", ["piratage"] = "breach", ["pirate"] = "breach", ["hacked"] = "breach", ["phishing"] = "phishing", ["hameconnage"] = "phishing",
        ["sauvegarde"] = "backup", ["disque"] = "disk", ["stockage"] = "disk", ["storage"] = "disk",
        ["application"] = "app", ["appli"] = "app", ["logiciel"] = "app", ["software"] = "app",
        ["site"] = "website", ["web"] = "website"
    };

    // Multi-word expressions with one meaning, rewritten before splitting into words
    private static readonly (Regex Pattern, string Replacement)[] Phrases =
    {
        (new Regex(@"\bhors[ -]service\b", RegexOptions.Compiled), " down "),
        (new Regex(@"\bne (fonctionne|marche|repond) (plus|pas)\b", RegexOptions.Compiled), " down "),
        (new Regex(@"\b(not|isn't|is not|doesn't|does not) work(ing|s)?\b", RegexOptions.Compiled), " down "),
        (new Regex(@"\bmots? de passe\b", RegexOptions.Compiled), " password "),
        (new Regex(@"\bbases? de donnees\b", RegexOptions.Compiled), " database "),
        (new Regex(@"\bacces refuse\b|\baccess denied\b", RegexOptions.Compiled), " access locked "),
        (new Regex(@"\bpas d'internet\b|\bplus d'internet\b|\bno internet\b", RegexOptions.Compiled), " network down "),
        (new Regex(@"\bcompte (bloque|verrouille)\b|\baccount locked\b|\blocked out\b", RegexOptions.Compiled), " access locked ")
    };

    private static readonly string[] Suffixes = { "ements", "ement", "ations", "ation", "ing", "ed", "es", "s", "x" };

    public static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        var decomposed = text.ToLowerInvariant().Replace('\u2019', '\'').Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                builder.Append(c);
        }
        return builder.ToString();
    }

    // Meaningful words of the text, in order
    public static List<string> Tokens(string? text)
    {
        var tokens = new List<string>();
        var normalized = Normalize(text);
        foreach (var (pattern, replacement) in Phrases)
            normalized = pattern.Replace(normalized, replacement);

        foreach (Match match in WordPattern().Matches(normalized))
        {
            var word = match.Value.Trim('-', '_', '.');
            if (word.Length < 2 || StopWords.Contains(word))
                continue;

            if (Synonyms.TryGetValue(word, out var canonical))
            {
                tokens.Add(canonical);
                continue;
            }

            var stem = Stem(word);
            tokens.Add(Synonyms.TryGetValue(stem, out canonical) ? canonical : stem);
        }
        return tokens;
    }

    // Error codes, host names, IP addresses: identifiers that tell one problem from another
    // (srv-db01, ora-12541, 0x80070005, err_connection_refused, 10.0.0.12)
    public static HashSet<string> CodeTokens(string? text)
    {
        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in WordPattern().Matches(Normalize(text)))
        {
            var word = match.Value.Trim('-', '_', '.');
            if (word.Length < 4)
                continue;

            var hasDigit = word.Any(char.IsDigit);
            var hasLetter = word.Any(char.IsLetter);
            if ((hasDigit && hasLetter) || (hasLetter && word.Contains('_')) || IsIpV4(word))
                codes.Add(word);
        }
        return codes;
    }

    private static bool IsIpV4(string word)
    {
        var parts = word.Split('.');
        return parts.Length == 4 && parts.All(p => p.Length is > 0 and <= 3 && p.All(char.IsDigit) && int.Parse(p) <= 255);
    }

    private static string Stem(string word)
    {
        if (word.Any(char.IsDigit))
            return word;

        foreach (var suffix in Suffixes)
        {
            if (word.EndsWith(suffix, StringComparison.Ordinal) && word.Length - suffix.Length >= 4)
                return word[..^suffix.Length];
        }
        return word;
    }

    [GeneratedRegex(@"[\p{L}\p{N}][\p{L}\p{N}_.\-]*")]
    private static partial Regex WordPattern();
}
