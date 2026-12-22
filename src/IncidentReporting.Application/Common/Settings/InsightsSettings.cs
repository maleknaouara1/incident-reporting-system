namespace IncidentReporting.Application.Common.Settings;

public class InsightsSettings
{
    public const string SectionName = "Insights";

    // Vendors / products the company uses ("Microsoft", "Fortinet", "Cisco"...):
    // an exploited vulnerability that mentions one of them is flagged and alerted
    // Comma separated, so it fits in one environment variable: "Microsoft, Fortinet, GitHub"
    public string TechnologyWatchlist { get; set; } = string.Empty;

    public IEnumerable<string> Terms() =>
        TechnologyWatchlist.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(t => t.Length >= 2)
            .Distinct(StringComparer.OrdinalIgnoreCase);
}
