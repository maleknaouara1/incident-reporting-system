using System.Text;
using IncidentReporting.Domain.Enums;

namespace IncidentReporting.Application.Knowledge;

// Answer without a language model: quotes how the most similar cases were solved
public static class ExtractiveResolutionComposer
{
    public const string Name = "extractive";
    private const int QuoteLength = 400;

    public static AdvisorAnswer Compose(IReadOnlyList<AdvisorSource> sources, bool usedFallback = false, bool injectionSuspected = false)
    {
        var builder = new StringBuilder("Similar cases were handled like this:");
        foreach (var source in sources)
        {
            builder.AppendLine();
            builder.Append($"[{source.Number}] {source.Title}: {Quote(source)}");
        }

        return new AdvisorAnswer(builder.ToString(), Name, Name, "extractive-v1", "", 0, usedFallback, injectionSuspected);
    }

    private static string Quote(AdvisorSource source)
    {
        var text = source.Text;
        if (source.SourceType == KnowledgeSourceType.Incident)
        {
            var index = text.IndexOf("Resolution:", StringComparison.Ordinal);
            if (index >= 0)
                text = text[(index + "Resolution:".Length)..];
        }
        else
        {
            // Skip the repeated title line of article chunks
            var newline = text.IndexOf('\n');
            if (newline >= 0 && text[..newline].Trim() == source.Title.Trim())
                text = text[(newline + 1)..];
        }

        text = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length > QuoteLength ? text[..QuoteLength].TrimEnd() + "..." : text;
    }
}
