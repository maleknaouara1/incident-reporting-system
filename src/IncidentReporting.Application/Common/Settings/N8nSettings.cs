namespace IncidentReporting.Application.Common.Settings;

// Events sent to an n8n webhook (alerts, escalations, sync with other tools)
public class N8nSettings
{
    public const string SectionName = "n8n";

    public string WebhookUrl { get; set; } = string.Empty;

    public bool IsEnabled { get; set; }

    // Every event is signed with it (X-IR-Signature); events are not sent without it
    public string SigningSecret { get; set; } = string.Empty;

    // Delivery attempts before an event is marked failed (backoff 30 s, 1 min, 2 min... up to 1 h)
    public int MaxAttempts { get; set; } = 8;

    // Delivered events are deleted after this many days
    public int RetentionDays { get; set; } = 30;

    // Legacy: for the old n8n email-triage flow, which could loop on its own notifications
    public bool SkipNotifyForEmailOrigin { get; set; }
}
