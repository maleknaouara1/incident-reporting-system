using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using IncidentReporting.Domain.Entities;
using IncidentReporting.Domain.Enums;

namespace IncidentReporting.Application.Knowledge;

// What gets indexed for each source, and how long texts are cut into chunks
public static partial class KnowledgeDocuments
{
    public const int ChunkSize = 1200;
    public const int ChunkOverlap = 150;
    private const int DescriptionLimit = 2000;

    public static string ForIncident(Incident incident)
    {
        var description = EmailFooter().Replace(incident.Description ?? string.Empty, string.Empty).Trim();
        if (description.Length > DescriptionLimit)
            description = description[..DescriptionLimit];

        var builder = new StringBuilder();
        builder.AppendLine(incident.Title.Trim());
        builder.AppendLine(description);

        var resolution = ResolutionOf(incident);
        if (!string.IsNullOrWhiteSpace(resolution))
        {
            builder.AppendLine();
            builder.Append("Resolution: ").AppendLine(resolution);
        }

        return builder.ToString().Trim();
    }

    // Resolution notes, or for an older resolved incident without notes its last comments
    public static string? ResolutionOf(Incident incident)
    {
        if (!string.IsNullOrWhiteSpace(incident.ResolutionNotes))
            return incident.ResolutionNotes.Trim();

        if (incident.Status is not (IncidentStatus.Resolved or IncidentStatus.Closed) || incident.Comments.Count == 0)
            return null;

        var lastComments = incident.Comments
            .OrderByDescending(c => c.CreatedAtUtc)
            .Take(2)
            .OrderBy(c => c.CreatedAtUtc)
            .Select(c => c.Message.Trim());
        return string.Join(" ", lastComments);
    }

    public static List<string> ForArticle(KnowledgeArticle article) =>
        Split($"{article.Title.Trim()}\n{article.Content.Trim()}", article.Title.Trim());

    // Paragraph-aware chunks of about ChunkSize characters, each starting with the title for context
    public static List<string> Split(string text, string title)
    {
        var chunks = new List<string>();
        if (text.Length <= ChunkSize)
        {
            chunks.Add(text);
            return chunks;
        }

        var start = 0;
        while (start < text.Length)
        {
            var length = Math.Min(ChunkSize, text.Length - start);
            var end = start + length;
            if (end < text.Length)
            {
                // Prefer to cut at a paragraph, then a sentence, then a space
                var window = text.Substring(start, length);
                var cut = window.LastIndexOf("\n\n", StringComparison.Ordinal);
                if (cut < ChunkSize / 2) cut = window.LastIndexOf(". ", StringComparison.Ordinal) + 1;
                if (cut < ChunkSize / 2) cut = window.LastIndexOf(' ');
                if (cut >= ChunkSize / 2) end = start + cut;
            }

            var piece = text[start..end].Trim();
            if (piece.Length > 0)
                chunks.Add(chunks.Count == 0 ? piece : $"{title}\n{piece}");

            if (end >= text.Length) break;
            start = Math.Max(end - ChunkOverlap, start + 1);
        }
        return chunks;
    }

    public static string Hash(string text)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(bytes);
    }

    public static byte[] ToBytes(float[] vector)
    {
        var bytes = new byte[vector.Length * sizeof(float)];
        Buffer.BlockCopy(vector, 0, bytes, 0, bytes.Length);
        return bytes;
    }

    public static float[] ToVector(byte[] bytes)
    {
        var vector = new float[bytes.Length / sizeof(float)];
        Buffer.BlockCopy(bytes, 0, vector, 0, vector.Length * sizeof(float));
        return vector;
    }

    [GeneratedRegex(@"\s*--- Reported via email from .*? ---\s*$", RegexOptions.Singleline)]
    private static partial Regex EmailFooter();
}
