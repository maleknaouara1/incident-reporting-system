using IncidentReporting.Application.Common.Interfaces;
using IncidentReporting.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;

namespace IncidentReporting.Infrastructure.Data;

// Publishes incident changes once they are saved, whoever made them (a person, the SLA monitor,
// wave detection, n8n...). One instance per DbContext.
public sealed class IncidentChangeInterceptor : SaveChangesInterceptor
{
    private readonly IIncidentChangeNotifier _notifier;
    private readonly ILogger<IncidentChangeInterceptor> _logger;
    private List<IncidentChange> _pending = new();

    public IncidentChangeInterceptor(IIncidentChangeNotifier notifier, ILogger<IncidentChangeInterceptor> logger)
    {
        _notifier = notifier;
        _logger = logger;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        _pending = eventData.Context is null ? new() : Collect(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        var changes = _pending;
        _pending = new();
        if (changes.Count > 0)
        {
            try
            {
                await _notifier.IncidentsChangedAsync(changes, CancellationToken.None);
            }
            catch (Exception ex)
            {
                // Live updates are a comfort: they never fail the save that caused them
                _logger.LogWarning(ex, "Live update could not be sent for {Count} incident(s).", changes.Count);
            }
        }
        return result;
    }

    public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        _pending = new();
        return Task.CompletedTask;
    }

    private static List<IncidentChange> Collect(DbContext context)
    {
        context.ChangeTracker.DetectChanges();

        // A new comment, history line or file is a change of its incident too
        var touched = context.ChangeTracker.Entries()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Select(e => e.Entity switch
            {
                Incident i => i.Id,
                IncidentComment c => c.IncidentId,
                IncidentHistory h => h.IncidentId,
                IncidentAttachment a => a.IncidentId,
                _ => (Guid?)null
            })
            .Where(id => id is not null)
            .Select(id => id!.Value)
            .ToHashSet();

        if (touched.Count == 0)
            return new();

        return context.ChangeTracker.Entries<Incident>()
            .Where(e => touched.Contains(e.Entity.Id))
            .Select(e => new IncidentChange(e.Entity.Id, e.Entity.CreatedByUserId, e.State == EntityState.Added))
            .ToList();
    }
}
