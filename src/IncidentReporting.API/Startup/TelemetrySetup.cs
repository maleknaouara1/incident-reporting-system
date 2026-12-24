using IncidentReporting.API.Realtime;
using IncidentReporting.Application.Telemetry;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace IncidentReporting.API.Startup;

public static class TelemetrySetup
{
    // Off unless Telemetry:OtlpEndpoint is set (any OpenTelemetry backend: Grafana, Datadog, Azure...)
    public static void AddTelemetry(this WebApplicationBuilder builder)
    {
        var endpoint = builder.Configuration["Telemetry:OtlpEndpoint"];
        if (string.IsNullOrWhiteSpace(endpoint))
            return;

        builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService("incident-reporting-api"))
            .UseOtlpExporter(OpenTelemetry.Exporter.OtlpExportProtocol.Grpc, new Uri(endpoint))
            .WithMetrics(metrics => metrics
                .AddMeter(AppMetrics.MeterName)
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation())
            .WithTracing(tracing => tracing
                // Health probes are noise; the live-update URL carries an access token
                .AddAspNetCoreInstrumentation(options => options.Filter = context =>
                    !context.Request.Path.StartsWithSegments("/api/health") && !context.Request.Path.StartsWithSegments(IncidentHub.Path))
                .AddHttpClientInstrumentation());
    }
}
