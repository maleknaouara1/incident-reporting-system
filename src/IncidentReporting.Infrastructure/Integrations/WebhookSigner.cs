using System.Security.Cryptography;
using System.Text;

namespace IncidentReporting.Infrastructure.Integrations;

// HMAC-SHA256 over "{timestamp}.{body}", hex encoded, sent as "sha256=<hex>".
// The receiver recomputes it with the shared secret and rejects old timestamps (replays).
public static class WebhookSigner
{
    public const string SignatureHeader = "X-IR-Signature";
    public const string TimestampHeader = "X-IR-Timestamp";
    public const string EventIdHeader = "X-IR-Event-Id";
    public const string EventTypeHeader = "X-IR-Event";

    public static string Sign(string secret, long timestamp, string body)
    {
        var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{timestamp}.{body}"));
        return "sha256=" + Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static bool Verify(string secret, long timestamp, string body, string signature, DateTimeOffset now, TimeSpan tolerance)
    {
        if (Math.Abs(now.ToUnixTimeSeconds() - timestamp) > tolerance.TotalSeconds)
            return false;

        var expected = Encoding.UTF8.GetBytes(Sign(secret, timestamp, body));
        var provided = Encoding.UTF8.GetBytes(signature ?? string.Empty);
        return expected.Length == provided.Length && CryptographicOperations.FixedTimeEquals(expected, provided);
    }
}
