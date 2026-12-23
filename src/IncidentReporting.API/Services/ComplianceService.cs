using IncidentReporting.Application.Common.Settings;
using IncidentReporting.Application.Privacy;
using IncidentReporting.Application.Regulatory;
using Microsoft.Extensions.Options;

namespace IncidentReporting.API.Services;

// NIS2 reminders every 5 minutes; retention policy once a day, only when a period is configured
public class ComplianceService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly PrivacySettings _privacy;
    private readonly ILogger<ComplianceService> _logger;

    public ComplianceService(IServiceScopeFactory scopeFactory, IOptions<PrivacySettings> privacy, ILogger<ComplianceService> logger)
    {
        _scopeFactory = scopeFactory;
        _privacy = privacy.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        var nextRetention = DateTime.UtcNow;
        using var timer = new PeriodicTimer(Interval);
        do
        {
            await RunAsync("NIS2 reminders", p => p.GetRequiredService<RegulatoryService>().CheckDeadlinesAsync(DateTime.UtcNow, stoppingToken));
            if (_privacy.RetentionMonths > 0 && DateTime.UtcNow >= nextRetention)
            {
                await RunAsync("Data retention", p => p.GetRequiredService<IPrivacyService>().ApplyRetentionAsync(stoppingToken));
                nextRetention = DateTime.UtcNow.AddDays(1);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task RunAsync(string what, Func<IServiceProvider, Task> work)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            await work(scope.ServiceProvider);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "{What} failed; it will be retried.", what);
        }
    }
}
