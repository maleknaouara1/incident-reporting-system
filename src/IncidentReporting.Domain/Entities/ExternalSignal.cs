using IncidentReporting.Domain.Enums;

namespace IncidentReporting.Domain.Entities;

// Something happening outside the company that may explain or cause incidents,
// pushed by n8n from public feeds. One row per (Source, ExternalKey).
public class ExternalSignal
{
    public Guid Id { get; set; }

    public ExternalSignalKind Kind { get; set; }

    // "GitHub", "Cloudflare", "CISA KEV"...
    public string Source { get; set; } = string.Empty;

    // The feed's own id (status page incident id, CVE id)
    public string ExternalKey { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string? Description { get; set; }

    // Provider impact (minor, major, critical) or "exploited" / "ransomware"
    public string Severity { get; set; } = string.Empty;

    public string? Url { get; set; }

    // Affected components, or vendor and product for a vulnerability (comma separated)
    public string Components { get; set; } = string.Empty;

    // Matches the company's technology watchlist
    public bool Relevant { get; set; }

    public DateTime StartedAtUtc { get; set; }

    public DateTime? ResolvedAtUtc { get; set; }

    public DateTime FirstSeenAtUtc { get; set; }

    public DateTime LastSeenAtUtc { get; set; }
}
