using IncidentReporting.Application.Knowledge;
using IncidentReporting.Domain.Enums;
using IncidentReporting.Infrastructure.Knowledge;

namespace IncidentReporting.API.Services;

// Indexes incidents and articles in the background: whatever is queued as it changes, plus a
// periodic catch-up (first run at start-up) for anything missed or indexed with another model
public class KnowledgeIndexingService : BackgroundService
{
    private static readonly TimeSpan BackfillInterval = TimeSpan.FromMinutes(15);

    private readonly KnowledgeIndexQueue _queue;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<KnowledgeIndexingService> _logger;

    public KnowledgeIndexingService(KnowledgeIndexQueue queue, IServiceScopeFactory scopeFactory, ILogger<KnowledgeIndexingService> logger)
    {
        _queue = queue;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Let the application finish starting first
        await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        var nextBackfill = DateTime.UtcNow;

        while (!stoppingToken.IsCancellationRequested)
        {
            if (DateTime.UtcNow >= nextBackfill)
            {
                await RunAsync(indexer => indexer.BackfillAsync(stoppingToken), "backfill");
                nextBackfill = DateTime.UtcNow + BackfillInterval;
            }

            using var wait = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            wait.CancelAfter(nextBackfill - DateTime.UtcNow);
            try
            {
                if (!await _queue.Reader.WaitToReadAsync(wait.Token))
                    return;
            }
            catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
            {
                continue;
            }

            // The same source queued several times is indexed once
            var batch = new HashSet<(KnowledgeSourceType, Guid)>();
            while (batch.Count < 100 && _queue.Reader.TryRead(out var item))
                batch.Add(item);

            foreach (var (sourceType, sourceId) in batch)
            {
                await RunAsync(indexer => sourceType == KnowledgeSourceType.Incident
                    ? indexer.IndexIncidentAsync(sourceId, stoppingToken)
                    : indexer.IndexArticleAsync(sourceId, stoppingToken), $"{sourceType} {sourceId}");
            }
        }
    }

    private async Task RunAsync(Func<KnowledgeIndexer, Task> work, string what)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            await work(scope.ServiceProvider.GetRequiredService<KnowledgeIndexer>());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The next backfill retries it
            _logger.LogError(ex, "Knowledge indexing failed ({What}).", what);
        }
    }
}
