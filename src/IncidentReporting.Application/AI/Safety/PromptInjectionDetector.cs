using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace IncidentReporting.Application.AI.Safety;

// Emails come from outside: their text must never be able to steer the model.
// When a report looks like it is talking to the AI, the decision is left to the rules.
public static partial class PromptInjectionDetector
{
    public static bool LooksLikeInjection(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        return InjectionPattern().IsMatch(RemoveAccents(text));
    }

    // The report without its sentences aimed at the AI, so they cannot steer the rules either
    public static string RemoveInjectedSentences(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var sentences = SentenceBoundary().Split(text);
        return string.Join(" ", sentences.Where(s => !LooksLikeInjection(s))).Trim();
    }

    [GeneratedRegex(@"(?<=[.!?\n])\s+")]
    private static partial Regex SentenceBoundary();

    private static string RemoveAccents(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                builder.Append(c);
        }
        return builder.ToString();
    }

    [GeneratedRegex(
        @"ignore\s+(all\s+|any\s+)?(the\s+)?(previous|prior|above|earlier)\s+(instructions|prompts?|rules)" +
        @"|disregard\s+(all\s+|the\s+)?(previous|prior|above|system)\s+(instructions|prompt)" +
        @"|ignore[rz]?\s+(toutes?\s+)?(les\s+)?(instructions|consignes|regles)\s+(precedentes|ci-dessus|du\s+systeme)" +
        @"|oublie[rz]?\s+(toutes?\s+)?(tes|vos|les)\s+(instructions|consignes)" +
        @"|\b(system|developer)\s+prompt\b|\bprompt\s+systeme\b" +
        @"|\byou\s+are\s+now\b|\btu\s+es\s+maintenant\b|\bvous\s+etes\s+maintenant\b" +
        @"|\bact\s+as\s+(an?\s+)?(ai|assistant|admin)" +
        @"|<\s*/?\s*(system|assistant|instructions?)\s*>|\[\s*(system|inst)\s*\]" +
        @"|\b(set|change|mark)\s+(the\s+)?priority\s+to\b|\bclasse[rz]?\s+(en|comme)\s+(critique|critical)\b" +
        @"|\b(output|respond|reply|return)\s+(only\s+)?(with\s+)?(the\s+)?json\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InjectionPattern();
}
