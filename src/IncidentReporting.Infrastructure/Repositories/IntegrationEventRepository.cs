using IncidentReporting.Application.Common.Interfaces.Repositories;
using IncidentReporting.Application.Integrations.Dtos;
using IncidentReporting.Domain.Entities;
using IncidentReporting.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace IncidentReporting.Infrastructure.Repositories;

public class IntegrationEventRepository : IIntegrationEventRepository
{
    private readonly AppDbContext _context;

    public IntegrationEventRepository(AppDbContext context)
    {
        _context = context;
    }

    public async Task AddAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken = default)
    {
        _context.IntegrationEvents.Add(integrationEvent);
        await _context.SaveChangesAsync(cancellationToken);
    }

    public Task<IntegrationEvent?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        _context.IntegrationEvents.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public Task<List<IntegrationEvent>> GetDueAsync(DateTime nowUtc, int take, CancellationToken cancellationToken = default) =>
        _context.IntegrationEvents
            .Where(x => x.DeliveredAtUtc == null && x.FailedAtUtc == null && x.NextAttemptAtUtc <= nowUtc)
            .OrderBy(x => x.OccurredAtUtc)
            .Take(take)
            .ToListAsync(cancellationToken);

    public async Task UpdateAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken = default)
    {
        if (_context.Entry(integrationEvent).State == EntityState.Detached)
            _context.IntegrationEvents.Update(integrationEvent);
        await _context.SaveChangesAsync(cancellationToken);
    }

    public Task<int> DeleteDeliveredBeforeAsync(DateTime cutoffUtc, CancellationToken cancellationToken = default) =>
        _context.IntegrationEvents
            .Where(x => x.DeliveredAtUtc != null && x.DeliveredAtUtc < cutoffUtc)
            .ExecuteDeleteAsync(cancellationToken);

    public async Task<AutomationStatusDto> GetStatusAsync(DateTime sinceUtc, CancellationToken cancellationToken = default)
    {
        var query = _context.IntegrationEvents.AsNoTracking();

        var recent = await query
            .Where(x => x.OccurredAtUtc >= sinceUtc || (x.DeliveredAtUtc == null && x.FailedAtUtc == null))
            .OrderByDescending(x => x.OccurredAtUtc)
            .Take(25)
            .ToListAsync(cancellationToken);

        return new AutomationStatusDto
        {
            SinceUtc = sinceUtc,
            Pending = await query.CountAsync(x => x.DeliveredAtUtc == null && x.FailedAtUtc == null, cancellationToken),
            Delivered = await query.CountAsync(x => x.DeliveredAtUtc != null && x.DeliveredAtUtc >= sinceUtc, cancellationToken),
            Failed = await query.CountAsync(x => x.FailedAtUtc != null, cancellationToken),
            LastDeliveredAtUtc = await query.Where(x => x.DeliveredAtUtc != null).MaxAsync(x => x.DeliveredAtUtc, cancellationToken),
            Recent = recent.Select(x => new IntegrationEventSummaryDto
            {
                Id = x.Id,
                Type = x.Type,
                IncidentId = x.IncidentId,
                OccurredAtUtc = x.OccurredAtUtc,
                State = x.DeliveredAtUtc != null ? "delivered" : x.FailedAtUtc != null ? "failed" : "pending",
                Attempts = x.Attempts,
                NextAttemptAtUtc = x.DeliveredAtUtc == null && x.FailedAtUtc == null ? x.NextAttemptAtUtc : null,
                LastStatusCode = x.LastStatusCode,
                LastError = x.LastError
            }).ToList()
        };
    }
}
