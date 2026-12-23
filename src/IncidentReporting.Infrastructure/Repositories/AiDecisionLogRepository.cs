using IncidentReporting.Application.Telemetry;
using IncidentReporting.Application.AI.Quality;
using IncidentReporting.Application.Common.Interfaces.Repositories;
using IncidentReporting.Domain.Entities;
using IncidentReporting.Domain.Enums;
using IncidentReporting.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace IncidentReporting.Infrastructure.Repositories;

public class AiDecisionLogRepository : IAiDecisionLogRepository
{
    private readonly AppDbContext _context;

    public AiDecisionLogRepository(AppDbContext context)
    {
        _context = context;
    }

    public async Task AddAsync(AiDecisionLog log, CancellationToken cancellationToken = default)
    {
        _context.AiDecisionLogs.Add(log);
        await _context.SaveChangesAsync(cancellationToken);

        AppMetrics.AiDecisions.Add(1, AppMetrics.Tag("kind", log.Kind), AppMetrics.Tag("provider", log.Provider), AppMetrics.Tag("fallback", log.UsedFallback));
        // Rules answer instantly: only model calls are timed
        if (log.LatencyMs > 0)
            AppMetrics.AiLatency.Record(log.LatencyMs, AppMetrics.Tag("kind", log.Kind));
    }

    public Task<AiDecisionLog?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        _context.AiDecisionLogs.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public Task<AiDecisionLog?> GetLatestAsync(Guid incidentId, AiDecisionKind kind, CancellationToken cancellationToken = default) =>
        _context.AiDecisionLogs
            .Where(x => x.IncidentId == incidentId && x.Kind == kind)
            .OrderByDescending(x => x.CreatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task UpdateAsync(AiDecisionLog log, CancellationToken cancellationToken = default)
    {
        if (_context.Entry(log).State == EntityState.Detached)
            _context.AiDecisionLogs.Update(log);

        await _context.SaveChangesAsync(cancellationToken);
    }

    public async Task<AiQualityReportDto> GetQualityReportAsync(DateTime sinceUtc, CancellationToken cancellationToken = default)
    {
        // Small rows and a bounded period: aggregated in memory to keep the queries simple
        var logs = await _context.AiDecisionLogs
            .AsNoTracking()
            .Where(x => x.CreatedAtUtc >= sinceUtc)
            .Select(x => new
            {
                x.Kind, x.Provider, x.Model, x.LatencyMs, x.UsedFallback, x.InjectionSuspected,
                x.SuggestedCategory, x.SuggestedPriority, x.FinalCategory, x.FinalPriority, x.Helpful
            })
            .ToListAsync(cancellationToken);

        var triage = logs.Where(x => x.Kind == AiDecisionKind.Triage).ToList();
        var suggestions = logs.Where(x => x.Kind == AiDecisionKind.Suggestion).ToList();

        return new AiQualityReportDto
        {
            SinceUtc = sinceUtc,
            TriageDecisions = triage.Count,
            TriageAcceptanceRate = triage.Count == 0
                ? null
                : Math.Round((double)triage.Count(x => x.SuggestedCategory == x.FinalCategory && x.SuggestedPriority == x.FinalPriority) / triage.Count, 3),
            CategoryOverrides = triage.Count(x => x.SuggestedCategory != x.FinalCategory),
            PriorityOverrides = triage.Count(x => x.SuggestedPriority != x.FinalPriority),
            FallbackDecisions = triage.Count(x => x.UsedFallback),
            InjectionSuspected = logs.Count(x => x.InjectionSuspected),
            Suggestions = suggestions.Count,
            HelpfulSuggestions = suggestions.Count(x => x.Helpful == true),
            UnhelpfulSuggestions = suggestions.Count(x => x.Helpful == false),
            Providers = logs
                .GroupBy(x => new { x.Kind, x.Provider, x.Model })
                .Select(g => new AiProviderUsageDto
                {
                    Provider = $"{g.Key.Kind}: {g.Key.Provider}",
                    Model = g.Key.Model,
                    Decisions = g.Count(),
                    AverageLatencyMs = Math.Round(g.Average(x => x.LatencyMs), 1)
                })
                .OrderByDescending(x => x.Decisions)
                .ToList(),
            Categories = triage
                .Where(x => x.SuggestedCategory is not null)
                .GroupBy(x => x.SuggestedCategory!.Value)
                .Select(g => new AiCategoryAccuracyDto
                {
                    Category = g.Key,
                    Suggested = g.Count(),
                    Kept = g.Count(x => x.FinalCategory == g.Key)
                })
                .OrderByDescending(x => x.Suggested)
                .ToList()
        };
    }
}
