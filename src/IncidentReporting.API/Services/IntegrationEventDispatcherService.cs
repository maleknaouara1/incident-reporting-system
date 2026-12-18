using IncidentReporting.Application.Common.Interfaces.Repositories;
using IncidentReporting.Application.Common.Settings;
using IncidentReporting.Infrastructure.Integrations;
using Microsoft.Extensions.Options;

namespace IncidentReporting.API.Services;

// Sends due outbox events every few seconds and prunes old delivered ones once an hour
public class IntegrationEventDispatcherService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan CleanupInterval = TimeSpan.FromHours(1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IOptions<N8nSettings> _settings;
    private readonly ILogger<IntegrationEventDispatcherService> _logger;

    public IntegrationEventDispatcherService(IServiceScopeFactory scopeFactory, IOptions<N8nSettings> settings, ILogger<IntegrationEventDispatcherService> logger)
    {
        _scopeFactory = scopeFactory;
        _settings = settings;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_settings.Value.IsEnabled)
        {
            _logger.LogInformation("n8n automation is disabled; no events will be sent.");
            return;
        }

        var nextCleanup = DateTime.UtcNow;
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var dispatcher = scope.ServiceProvider.GetRequiredService<IntegrationEventDispatcher>();
                // Keep going while full batches come back
                while (await dispatcher.DispatchDueAsync(stoppingToken) == IntegrationEventDispatcher.BatchSize) { }

                if (DateTime.UtcNow >= nextCleanup)
                {
                    var events = scope.ServiceProvider.GetRequiredService<IIntegrationEventRepository>();
                    var cutoff = DateTime.UtcNow.AddDays(-Math.Max(1, _settings.Value.RetentionDays));
                    var removed = await events.DeleteDeliveredBeforeAsync(cutoff, stoppingToken);
                    if (removed > 0)
                        _logger.LogInformation("Removed {Count} delivered event(s) older than {Cutoff:u}.", removed, cutoff);
                    nextCleanup = DateTime.UtcNow + CleanupInterval;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Event dispatch failed; retrying shortly.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
