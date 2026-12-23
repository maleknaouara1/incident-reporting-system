using System.Diagnostics.Metrics;

namespace IncidentReporting.Application.Telemetry;

// Business metrics, exported with OpenTelemetry when an endpoint is configured (no cost otherwise).
// Tags stay low-cardinality and never hold ids, names or text.
public static class AppMetrics
{
    public const string MeterName = "IncidentReporting";

    private static readonly Meter Meter = new(MeterName);

    public static readonly Counter<long> IncidentsCreated = Meter.CreateCounter<long>("incidents.created", description: "Incidents reported");
    public static readonly Counter<long> SlaBreaches = Meter.CreateCounter<long>("sla.breaches", description: "SLA targets missed");
    public static readonly Counter<long> MajorIncidents = Meter.CreateCounter<long>("major_incidents.detected", description: "Waves turned into a major incident");
    public static readonly Counter<long> AiDecisions = Meter.CreateCounter<long>("ai.decisions", description: "AI decisions by kind and provider");
    public static readonly Histogram<double> AiLatency = Meter.CreateHistogram<double>("ai.latency", "ms", "Latency of AI model calls");
    public static readonly Counter<long> EventDeliveries = Meter.CreateCounter<long>("automation.deliveries", description: "Deliveries to n8n by result");

    public static KeyValuePair<string, object?> Tag(string key, object? value) => new(key, value?.ToString() ?? "none");
}
