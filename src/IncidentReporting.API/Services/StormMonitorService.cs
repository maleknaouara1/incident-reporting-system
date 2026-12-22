using IncidentReporting.Application.Common.Settings;
using IncidentReporting.Application.Incidents.Major;
using Microsoft.Extensions.Options;

namespace IncidentReporting.API.Services;

// Looks for waves of similar reports every minute
public class StormMonitorService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IOptions<StormSettings> _settings;
    private readonly ILogger<StormMonitorService> _logger;

    public StormMonitorService(IServiceScopeFactory scopeFactory, IOptions<StormSettings> settings, ILogger<StormMonitorService> logger)
    {
        _scopeFactory = scopeFactory;
        _settings = settings;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_settings.Value.Enabled)
            return;

        await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken);
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                await scope.ServiceProvider.GetRequiredService<StormDetector>().CheckAsync(DateTime.UtcNow, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Wave detection failed; retrying in a minute.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
