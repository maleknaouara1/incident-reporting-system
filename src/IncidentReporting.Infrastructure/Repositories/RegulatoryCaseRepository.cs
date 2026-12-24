using IncidentReporting.Application.Common.Interfaces.Repositories;
using IncidentReporting.Domain.Entities;
using IncidentReporting.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace IncidentReporting.Infrastructure.Repositories;

public class RegulatoryCaseRepository : IRegulatoryCaseRepository
{
    private readonly AppDbContext _context;

    public RegulatoryCaseRepository(AppDbContext context)
    {
        _context = context;
    }

    public Task<RegulatoryCase?> GetByIncidentAsync(Guid incidentId, CancellationToken cancellationToken = default) =>
        _context.RegulatoryCases.FirstOrDefaultAsync(x => x.IncidentId == incidentId, cancellationToken);

    public Task<List<RegulatoryCase>> GetOpenAsync(CancellationToken cancellationToken = default) =>
        _context.RegulatoryCases
            .Where(x => x.WithdrawnAtUtc == null && x.FinalReportSentAtUtc == null)
            .ToListAsync(cancellationToken);

    public Task AddAsync(RegulatoryCase regulatoryCase, CancellationToken cancellationToken = default)
    {
        _context.RegulatoryCases.Add(regulatoryCase);
        return Task.CompletedTask;
    }

    public Task SaveAsync(CancellationToken cancellationToken = default) => _context.SaveChangesAsync(cancellationToken);
}
