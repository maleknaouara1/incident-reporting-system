using IncidentReporting.Application.Common.Interfaces.Repositories;
using IncidentReporting.Domain.Entities;
using IncidentReporting.Domain.Enums;
using IncidentReporting.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace IncidentReporting.Infrastructure.Repositories;

public class ExternalSignalRepository : IExternalSignalRepository
{
    private readonly AppDbContext _context;

    public ExternalSignalRepository(AppDbContext context)
    {
        _context = context;
    }

    public Task<List<ExternalSignal>> GetBySourceAsync(string source, ExternalSignalKind kind, CancellationToken cancellationToken = default) =>
        _context.ExternalSignals.Where(x => x.Source == source && x.Kind == kind).ToListAsync(cancellationToken);

    public Task AddAsync(ExternalSignal signal, CancellationToken cancellationToken = default)
    {
        _context.ExternalSignals.Add(signal);
        return Task.CompletedTask;
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken = default) => _context.SaveChangesAsync(cancellationToken);

    public Task<List<ExternalSignal>> GetWatchListAsync(DateTime vulnerabilitiesSinceUtc, CancellationToken cancellationToken = default) =>
        _context.ExternalSignals.AsNoTracking()
            .Where(x => (x.Kind == ExternalSignalKind.ProviderStatus && x.ResolvedAtUtc == null)
                || (x.Kind == ExternalSignalKind.Vulnerability && x.FirstSeenAtUtc >= vulnerabilitiesSinceUtc))
            .ToListAsync(cancellationToken);

    public Task<List<ExternalSignal>> GetActiveBetweenAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default) =>
        _context.ExternalSignals.AsNoTracking()
            .Where(x => x.StartedAtUtc <= toUtc && (x.ResolvedAtUtc == null || x.ResolvedAtUtc >= fromUtc))
            .ToListAsync(cancellationToken);
}
