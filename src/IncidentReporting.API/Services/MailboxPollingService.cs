using IncidentReporting.Application.Common.Settings;
using IncidentReporting.Application.Incidents.Mailbox;
using Microsoft.Extensions.Options;

namespace IncidentReporting.API.Services;

// Reads the incident mailbox every Mailbox:PollIntervalSeconds while Mailbox:Enabled is true
public class MailboxPollingService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly MailboxSettings _settings;
    private readonly ILogger<MailboxPollingService> _logger;

    public MailboxPollingService(
        IServiceScopeFactory scopeFactory,
        IOptions<MailboxSettings> settings,
        ILogger<MailboxPollingService> logger)
    {
        _scopeFactory = scopeFactory;
        _settings = settings.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_settings.Enabled)
        {
            _logger.LogInformation("Mailbox intake is disabled (Mailbox:Enabled = false).");
            return;
        }

        // Only mail that arrived recently is considered, so enabling the feature on a
        // mailbox never turns a backlog of old unread mail into incidents
        var sinceUtc = DateTime.UtcNow.AddHours(-Math.Max(0, _settings.LookbackHours));
        var interval = TimeSpan.FromSeconds(Math.Max(15, _settings.PollIntervalSeconds));

        _logger.LogInformation(
            "Mailbox intake started for {Mailbox} ({Folder}), every {Interval}s, mail received since {Since:u}.",
            _settings.Username, _settings.Folder, interval.TotalSeconds, sinceUtc);

        using var timer = new PeriodicTimer(interval);
        do
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var processor = scope.ServiceProvider.GetRequiredService<MailboxIntakeProcessor>();
                var result = await processor.ProcessAsync(sinceUtc, stoppingToken);

                if (result.Fetched > 0)
                {
                    _logger.LogInformation(
                        "Mailbox poll: {Fetched} new email(s), {Created} incident(s) opened, {Skipped} skipped, {Failed} failed.",
                        result.Fetched, result.Created, result.Skipped, result.Failed);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // A mailbox outage must not stop the API; try again next time
                _logger.LogError(ex, "Mailbox poll failed.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
