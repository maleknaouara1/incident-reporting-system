namespace IncidentReporting.Domain.Enums;

public enum ExternalSignalKind
{
    // An outage announced on a provider's status page (GitHub, Cloudflare...)
    ProviderStatus = 1,

    // A vulnerability known to be exploited (CISA KEV catalog)
    Vulnerability = 2
}
