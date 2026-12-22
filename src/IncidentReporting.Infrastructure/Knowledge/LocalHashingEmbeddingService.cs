using System.Text;
using IncidentReporting.Application.Knowledge;

namespace IncidentReporting.Infrastructure.Knowledge;

// Embeddings computed on the server, without any model or outside call: words, word pairs and
// word pieces are hashed into a fixed-size vector ("hashing trick"). Less clever than a neural
// model about meaning, but free, private, deterministic and good at "same problem, other words"
// thanks to the FR/EN vocabulary of TextTokenizer.
public sealed class LocalHashingEmbeddingService : IEmbeddingService
{
    // v2: French/English expressions ("hors service", "mot de passe"). A new version re-indexes everything.
    public const string Model = "local-hash-v2";
    public const int Dimensions = 1024;

    private const float WordWeight = 1.0f;
    private const float PairWeight = 0.6f;
    private const float PieceWeight = 0.15f;
    private const int PieceLength = 4;

    public string ModelId => Model;

    public bool IsExternal => false;

    public double DuplicateThreshold => 0.6;

    public double RelatedThreshold => 0.18;

    public double ClusterThreshold => 0.5;

    public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<float[]>>(texts.Select(Embed).ToList());

    public static float[] Embed(string text)
    {
        var weights = new Dictionary<string, float>(StringComparer.Ordinal);
        var tokens = TextTokenizer.Tokens(text);

        for (var i = 0; i < tokens.Count; i++)
        {
            Add(weights, "w:" + tokens[i], WordWeight);
            if (i + 1 < tokens.Count)
                Add(weights, "p:" + tokens[i] + " " + tokens[i + 1], PairWeight);

            // Pieces of longer words catch spelling and inflection differences
            var token = tokens[i];
            if (token.Length > PieceLength)
            {
                for (var j = 0; j + PieceLength <= token.Length; j++)
                    Add(weights, "c:" + token.Substring(j, PieceLength), PieceWeight);
            }
        }

        var vector = new float[Dimensions];
        foreach (var (feature, weight) in weights)
        {
            var hash = Fnv1a(feature);
            var index = (int)(hash % Dimensions);
            var sign = (hash >> 63) == 0 ? 1f : -1f;
            // Repeating a word helps, but less and less
            vector[index] += sign * MathF.Sqrt(weight);
        }

        Normalize(vector);
        return vector;
    }

    private static void Add(Dictionary<string, float> weights, string feature, float weight) =>
        weights[feature] = weights.TryGetValue(feature, out var current) ? current + weight : weight;

    private static ulong Fnv1a(string value)
    {
        var hash = 14695981039346656037UL;
        foreach (var b in Encoding.UTF8.GetBytes(value))
        {
            hash ^= b;
            hash *= 1099511628211UL;
        }
        return hash;
    }

    internal static void Normalize(float[] vector)
    {
        double sum = 0;
        foreach (var v in vector) sum += v * v;
        if (sum <= 0) return;
        var norm = (float)Math.Sqrt(sum);
        for (var i = 0; i < vector.Length; i++) vector[i] /= norm;
    }
}
