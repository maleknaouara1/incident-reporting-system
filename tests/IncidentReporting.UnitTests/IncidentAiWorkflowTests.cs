using IncidentReporting.Application.AI;
using IncidentReporting.Application.AI.Dtos;
using IncidentReporting.Application.Common.Interfaces;
using IncidentReporting.Application.Common.Interfaces.Repositories;
using IncidentReporting.Application.Incidents.Dtos;
using IncidentReporting.Application.Incidents.Services;
using IncidentReporting.Application.Knowledge;
using IncidentReporting.Domain.Entities;
using IncidentReporting.Domain.Enums;
using IncidentReporting.Infrastructure.AI;
using IncidentReporting.UnitTests.TestDoubles;
using Xunit;

namespace IncidentReporting.UnitTests;

public class IncidentAiWorkflowTests
{
    private static readonly Guid Engineer = Guid.NewGuid();

    private sealed class NoN8n : IN8nService
    {
        public Task NotifyIncidentCreatedAsync(IncidentDto incident, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task NotifyIncidentAssignedAsync(IncidentDto incident, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task NotifyIncidentStatusChangedAsync(IncidentDto incident, IncidentStatus oldStatus, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class RecordingQueue : IKnowledgeIndexQueue
    {
        public List<Guid> Incidents { get; } = new();
        public void EnqueueIncident(Guid incidentId) => Incidents.Add(incidentId);
        public void EnqueueArticle(Guid articleId) { }
    }

    private sealed class NoUsers : IUserRepository
    {
        public Task<ApplicationUser?> GetByEmailAsync(string email, CancellationToken cancellationToken = default) => Task.FromResult<ApplicationUser?>(null);
        public Task<ApplicationUser?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult<ApplicationUser?>(null);
        public Task<ApplicationUser> AddAsync(ApplicationUser user, CancellationToken cancellationToken = default) => Task.FromResult(user);
        public Task UpdateAsync(ApplicationUser user, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<List<ApplicationUser>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult(new List<ApplicationUser>());
        public Task<bool> AnyWithRoleAsync(UserRole role, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task SetSpecialtiesAsync(Guid userId, IReadOnlyCollection<IncidentCategory> categories, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private static (IncidentService Service, SimpleIncidentRepository Incidents, InMemoryDecisionLogs Logs, RecordingQueue Queue) Create()
    {
        var incidents = new SimpleIncidentRepository();
        var logs = new InMemoryDecisionLogs();
        var queue = new RecordingQueue();
        var service = new IncidentService(incidents, new FixedCurrentUser(Engineer, UserRole.Engineer),
            new RuleBasedIncidentAnalyzer(), new NoN8n(), new NoUsers(), logs, queue);
        return (service, incidents, logs, queue);
    }

    [Fact]
    public async Task CreatingAnIncidentLogsTheTriageAndQueuesItForIndexing()
    {
        var (service, _, logs, queue) = Create();

        var created = await service.CreateAsync(new CreateIncidentRequest
        {
            Title = "VPN en panne", Description = "Le VPN ne fonctionne plus.",
            Category = IncidentCategory.Network, Priority = IncidentPriority.Low
        });

        var log = Assert.Single(logs.Logs);
        Assert.Equal(AiDecisionKind.Triage, log.Kind);
        Assert.Equal("rules", log.Provider);
        Assert.Equal(IncidentCategory.Network, log.SuggestedCategory);
        // The reporter chose Low: already a disagreement with the triage
        Assert.True(log.Overridden);
        Assert.Equal(new[] { created.Data!.Id }, queue.Incidents);
    }

    [Fact]
    public async Task ReclassifyingRecordsTheCorrectionInHistoryAndInTheAiLog()
    {
        var (service, incidents, logs, queue) = Create();
        var created = await service.CreateAsync(new CreateIncidentRequest
        {
            Title = "VPN en panne", Description = "Le VPN ne fonctionne plus.",
            Category = IncidentCategory.Network, Priority = IncidentPriority.Medium
        });
        var triage = logs.Logs.Single();
        triage.SuggestedPriority = IncidentPriority.Medium;
        triage.Overridden = false;

        var response = await service.ReclassifyAsync(created.Data!.Id,
            new ReclassifyIncidentRequest { Category = IncidentCategory.Security, Priority = IncidentPriority.Medium });

        Assert.True(response.Success);
        Assert.Equal(IncidentCategory.Security, response.Data!.Category);
        var history = incidents.Items.Single().Histories.Last();
        Assert.Equal(IncidentHistoryAction.ClassificationChanged, history.Action);
        Assert.Equal("Classification changed: category from Network to Security.", history.Description);
        Assert.Equal(Engineer, history.ChangedByUserId);
        Assert.True(triage.Overridden);
        Assert.Equal(IncidentCategory.Security, triage.FinalCategory);
        Assert.Equal(Engineer, triage.ReviewedByUserId);
        Assert.Equal(2, queue.Incidents.Count);
    }

    [Fact]
    public async Task ReclassifyingAClosedIncidentIsRefused()
    {
        var (service, incidents, _, _) = Create();
        var incident = new Incident { Id = Guid.NewGuid(), Status = IncidentStatus.Closed, Category = IncidentCategory.Other };
        incidents.Items.Add(incident);

        var response = await service.ReclassifyAsync(incident.Id,
            new ReclassifyIncidentRequest { Category = IncidentCategory.Network, Priority = IncidentPriority.Low });

        Assert.False(response.Success);
    }

    [Fact]
    public async Task ResolvingKeepsTheResolutionNotesAndQueuesTheIncident()
    {
        var (service, incidents, _, queue) = Create();
        var incident = new Incident { Id = Guid.NewGuid(), Status = IncidentStatus.InProgress, Title = "VPN" };
        incidents.Items.Add(incident);

        var response = await service.UpdateStatusAsync(incident.Id,
            new UpdateIncidentStatusRequest { Status = IncidentStatus.Resolved, ResolutionNotes = "  Certificat renouvelé.  " });

        Assert.True(response.Success);
        Assert.Equal("Certificat renouvelé.", response.Data!.ResolutionNotes);
        Assert.Contains(incident.Id, queue.Incidents);
    }

    [Fact]
    public async Task ADuplicateReportBecomesACommentFromItsReporter()
    {
        var (service, incidents, _, _) = Create();
        var reporter = Guid.NewGuid();
        var incident = new Incident { Id = Guid.NewGuid(), Status = IncidentStatus.Assigned, Title = "VPN" };
        incidents.Items.Add(incident);

        var response = await service.AddDuplicateReportAsync(incident.Id, reporter, "Also reported by email: VPN down");

        Assert.True(response.Success);
        var comment = Assert.Single(incident.Comments);
        Assert.Equal(reporter, comment.AuthorUserId);
        Assert.Equal(IncidentHistoryAction.DuplicateReported, incident.Histories.Last().Action);

        incident.Status = IncidentStatus.Resolved;
        Assert.False((await service.AddDuplicateReportAsync(incident.Id, reporter, "again")).Success);
    }
}
