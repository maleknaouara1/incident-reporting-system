namespace IncidentReporting.Application.Common.Settings;

// Inbound calls from n8n (digest, activity notes), authenticated by X-Integration-Key
public class IntegrationSettings
{
    public const string SectionName = "Integrations";

    public string ApiKey { get; set; } = string.Empty;
}
