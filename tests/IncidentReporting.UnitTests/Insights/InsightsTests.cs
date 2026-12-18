using IncidentReporting.Application.Common.Interfaces;
using IncidentReporting.Application.Common.Interfaces.Repositories;
using IncidentReporting.Application.Common.Settings;
using IncidentReporting.Application.Incidents.Dtos;
using IncidentReporting.Application.Incidents.Major;
using IncidentReporting.Application.Incidents.Services;
using IncidentReporting.Application.Insights;
using IncidentReporting.Application.Insights.Dtos;
using IncidentReporting.Domain.Entities;
using IncidentReporting.Domain.Enums;
using IncidentReporting.Infrastructure.AI;
using IncidentReporting.Infrastructure.Knowledge;
using IncidentReporting.UnitTests.Automation;
using IncidentReporting.UnitTests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace IncidentReporting.UnitTests.Insights;

internal sealed class RecordingN8n : IN8nService
{
    public List<(Guid Id, int Reports, int Reporters)> Majors { get; } = new();
    public List<ExternalSignalDto> Signals { get; } = new();
    public Task NotifyIncidentCreatedAsync(IncidentDto incident, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task NotifyIncidentAssignedAsync(IncidentDto incident, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task NotifyIncidentStatusChangedAsync(IncidentDto incident, IncidentStatus oldStatus, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task NotifyMajorIncidentAsync(IncidentDto majorIncident, int childCount, int reporterCount, CancellationToken cancellationToken = default)
    {
        Majors.Add((majorIncident.Id, childCount, reporterCount));
        return Task.CompletedTask;
    }
    public Task NotifyExternalSignalAsync(ExternalSignalDto signal, CancellationToken cancellationToken = default)
    {
        Signals.Add(signal);
        return Task.CompletedTask;
    }
}

internal sealed class InMemorySignals : IExternalSignalRepository
{
    public List<ExternalSignal> Items { get; } = new();
    public Task<List<ExternalSignal>> GetBySourceAsync(string source, ExternalSignalKind kind, CancellationToken cancellationToken = default) =>
        Task.FromResult(Items.Where(s => s.Source == source && s.Kind == kind).ToList());
    public Task AddAsync(ExternalSignal signal, CancellationToken cancellationToken = default) { Items.Add(signal); return Task.CompletedTask; }
    public Task SaveChangesAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task<List<ExternalSignal>> GetWatchListAsync(DateTime vulnerabilitiesSinceUtc, CancellationToken cancellationToken = default) =>
        Task.FromResult(Items.Where(s => (s.Kind == ExternalSignalKind.ProviderStatus && s.ResolvedAtUtc == null) || (s.Kind == ExternalSignalKind.Vulnerability && s.FirstSeenAtUtc >= vulnerabilitiesSinceUtc)).ToList());
    public Task<List<ExternalSignal>> GetActiveBetweenAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default) =>
        Task.FromResult(Items.Where(s => s.StartedAtUtc <= toUtc && (s.ResolvedAtUtc == null || s.ResolvedAtUtc >= fromUtc)).ToList());
}

public class StormDetectorTests
{
    private static readonly DateTime Now = new(2026, 12, 18, 10, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Rita = Guid.NewGuid(), Omar = Guid.NewGuid(), Sami = Guid.NewGuid();

    private sealed class Bed
    {
        public SimpleIncidentRepository Incidents { get; } = new();
        public RecordingN8n Events { get; } = new();
        public Users Users { get; } = new();
        public IncidentService Service => new(Incidents, new FixedCurrentUser(Guid.NewGuid(), UserRole.Engineer), new RuleBasedIncidentAnalyzer(), Events, Users);
        public StormDetector Detector(StormSettings? settings = null) => new(Incidents, Service,
            new IncidentSimilarity(new LocalHashingEmbeddingService(), new ListVectorStore()), Events,
            Options.Create(settings ?? new StormSettings()), NullLogger<StormDetector>.Instance);

        public Incident Add(string title, string description, Guid reporter, int minutesAgo, IncidentPriority priority = IncidentPriority.Medium)
        {
            var incident = new Incident
            {
                Id = Guid.NewGuid(), Title = title, Description = description, CreatedByUserId = reporter, Priority = priority,
                Category = IncidentCategory.Network, Status = IncidentStatus.New, CreatedAtUtc = Now.AddMinutes(-minutesAgo)
            };
            Incidents.Items.Add(incident);
            return incident;
        }
    }

    [Fact]
    public async Task ThreeReportsOfTheSameOutageFromSeveralPeopleBecomeOneMajorIncident()
    {
        var bed = new Bed();
        var engineer = new ApplicationUser { Id = Guid.NewGuid(), FullName = "Dana", Role = UserRole.Engineer, IsActive = true };
        bed.Users.All.Add(engineer);
        var a = bed.Add("VPN en panne", "Le VPN ne fonctionne plus, impossible de se connecter.", Rita, 12, IncidentPriority.High);
        var b = bed.Add("Panne VPN", "Impossible de me connecter au VPN, il ne fonctionne plus.", Omar, 8);
        var c = bed.Add("VPN hors service", "Le VPN ne fonctionne plus depuis ce matin, impossible de se connecter.", Sami, 3);
        var other = bed.Add("Imprimante en panne", "L'imprimante du 2e étage n'imprime plus.", Rita, 5);

        var linked = await bed.Detector().CheckAsync(Now);

        Assert.Equal(3, linked);
        var major = Assert.Single(bed.Incidents.Items, i => i.IsMajor);
        Assert.Equal(IncidentSource.Detected, major.Source);
        Assert.Equal(Guid.Empty, major.CreatedByUserId);
        Assert.Equal(IncidentPriority.High, major.Priority);
        Assert.StartsWith("Major incident: VPN en panne", major.Title);
        Assert.Contains("3 similar reports from 3 people", major.Description);
        Assert.Equal(engineer.Id, major.AssignedToUserId);
        Assert.All(new[] { a, b, c }, i => Assert.Equal(major.Id, i.ParentIncidentId));
        Assert.Null(other.ParentIncidentId);
        Assert.Equal(new[] { (major.Id, 3, 3) }, bed.Events.Majors);
    }

    [Fact]
    public async Task OnePersonReportingThreeTimesOrTooFewReportsIsNotAWave()
    {
        var bed = new Bed();
        bed.Add("VPN en panne", "Le VPN ne fonctionne plus.", Rita, 10);
        bed.Add("Panne VPN", "Le VPN ne fonctionne plus.", Rita, 6);
        bed.Add("VPN hors service", "Le VPN ne fonctionne plus.", Rita, 2);

        Assert.Equal(0, await bed.Detector().CheckAsync(Now));
        Assert.DoesNotContain(bed.Incidents.Items, i => i.IsMajor);
    }

    [Fact]
    public async Task OldReportsAndDifferentServersAreNotGrouped()
    {
        var bed = new Bed();
        bed.Add("Serveur SRV-WEB01 inaccessible", "Le serveur SRV-WEB01 ne répond plus.", Rita, 5);
        bed.Add("Serveur SRV-WEB02 inaccessible", "Le serveur SRV-WEB02 ne répond plus.", Omar, 4);
        bed.Add("Serveur SRV-DB03 inaccessible", "Le serveur SRV-DB03 ne répond plus.", Sami, 3);
        bed.Add("VPN en panne", "Le VPN ne fonctionne plus.", Rita, 90);
        bed.Add("Panne VPN", "Le VPN ne fonctionne plus.", Omar, 80);
        bed.Add("VPN HS", "Le VPN ne fonctionne plus.", Sami, 2);

        Assert.Equal(0, await bed.Detector().CheckAsync(Now));
    }

    [Fact]
    public async Task ALaterReportJoinsTheOpenMajorIncidentButADetachedOneNeverDoes()
    {
        var bed = new Bed();
        bed.Add("VPN en panne", "Le VPN ne fonctionne plus, impossible de se connecter.", Rita, 20);
        bed.Add("Panne VPN", "Impossible de me connecter au VPN, il ne fonctionne plus.", Omar, 15);
        bed.Add("VPN hors service", "Le VPN ne fonctionne plus, impossible de se connecter.", Sami, 10);
        await bed.Detector().CheckAsync(Now);
        var major = bed.Incidents.Items.Single(i => i.IsMajor);

        var late = bed.Add("Toujours pas de VPN", "Le VPN ne fonctionne plus, impossible de se connecter au réseau.", Guid.NewGuid(), 1);
        var detached = bed.Add("VPN en panne aussi", "Le VPN ne fonctionne plus, impossible de se connecter.", Guid.NewGuid(), 1);
        detached.ExcludedFromStorms = true;

        Assert.Equal(1, await bed.Detector().CheckAsync(Now.AddMinutes(1)));
        Assert.Equal(major.Id, late.ParentIncidentId);
        Assert.Null(detached.ParentIncidentId);
        Assert.Contains(major.Histories, h => h.Action == IncidentHistoryAction.LinkedToMajorIncident && h.NewValue == late.Id.ToString());
        Assert.Single(bed.Events.Majors);
    }

    [Fact]
    public async Task ResolvingTheMajorIncidentResolvesItsReportsAndADetachedReportStaysOpen()
    {
        var bed = new Bed();
        var major = new Incident { Id = Guid.NewGuid(), Title = "Major incident: VPN", IsMajor = true, Status = IncidentStatus.InProgress, CreatedAtUtc = Now };
        var child = new Incident { Id = Guid.NewGuid(), Title = "VPN", Status = IncidentStatus.New, ParentIncidentId = major.Id, CreatedAtUtc = Now };
        var wrong = new Incident { Id = Guid.NewGuid(), Title = "Imprimante", Status = IncidentStatus.Assigned, ParentIncidentId = major.Id, CreatedAtUtc = Now };
        bed.Incidents.Items.AddRange(new[] { major, child, wrong });
        var service = bed.Service;

        var detached = await service.DetachFromMajorAsync(wrong.Id);
        await service.UpdateStatusAsync(major.Id, new UpdateIncidentStatusRequest { Status = IncidentStatus.Resolved, ResolutionNotes = "Certificat VPN renouvelé." });

        Assert.True(detached.Success);
        Assert.True(wrong.ExcludedFromStorms);
        Assert.Equal(IncidentStatus.Assigned, wrong.Status);
        Assert.Equal(IncidentStatus.Resolved, child.Status);
        Assert.Equal("Certificat VPN renouvelé.", child.ResolutionNotes);
        Assert.Equal(IncidentHistoryAction.ResolvedWithMajorIncident, child.Histories.Last().Action);
        // Already detached: nothing left to detach
        Assert.False((await service.DetachFromMajorAsync(wrong.Id)).Success);
    }
}

public class ExternalSignalTests
{
    private static (ExternalSignalService Service, InMemorySignals Signals, RecordingN8n Events) Create(params string[] watchlist)
    {
        var signals = new InMemorySignals();
        var events = new RecordingN8n();
        var service = new ExternalSignalService(signals, events, Options.Create(new InsightsSettings { TechnologyWatchlist = string.Join(", ", watchlist) }));
        return (service, signals, events);
    }

    private static ExternalSignalBatchRequest Providers(params (string Key, string Title)[] incidents) => new()
    {
        Source = "Cloudflare",
        Kind = ExternalSignalKind.ProviderStatus,
        ReplaceActive = true,
        Signals = incidents.Select(i => new ExternalSignalItem { ExternalKey = i.Key, Title = i.Title, Severity = "major", Components = new() { "CDN", "DNS" } }).ToList()
    };

    [Fact]
    public async Task ProviderIncidentsAreCreatedUpdatedAndResolvedWhenTheyDisappear()
    {
        var (service, signals, _) = Create();

        var first = await service.IngestAsync(Providers(("inc-1", "CDN errors in Europe"), ("inc-2", "DNS delays")));
        var second = await service.IngestAsync(Providers(("inc-1", "CDN errors in Europe (monitoring)")));

        Assert.Equal(2, first.Data!.Created);
        Assert.Equal(1, second.Data!.Updated);
        Assert.Equal(1, second.Data.Resolved);
        Assert.Equal("CDN errors in Europe (monitoring)", signals.Items.Single(s => s.ExternalKey == "inc-1").Title);
        Assert.NotNull(signals.Items.Single(s => s.ExternalKey == "inc-2").ResolvedAtUtc);
        Assert.Single((await service.GetWatchAsync()).ProviderIncidents);
    }

    [Fact]
    public async Task OnlySignalsAboutTheCompanysTechnologiesAreAlerted()
    {
        var (service, _, events) = Create("Fortinet", "Cloudflare");

        await service.IngestAsync(Providers(("inc-1", "CDN errors")));
        await service.IngestAsync(new ExternalSignalBatchRequest
        {
            Source = "CISA KEV",
            Kind = ExternalSignalKind.Vulnerability,
            Signals = new()
            {
                new() { ExternalKey = "CVE-2026-1111", Title = "Fortinet FortiOS: heap overflow", Severity = "exploited", Components = new() { "Fortinet", "FortiOS" } },
                new() { ExternalKey = "CVE-2026-2222", Title = "Acme Widget: path traversal", Severity = "exploited", Components = new() { "Acme", "Widget" } }
            }
        });
        // Seen again: not alerted twice
        await service.IngestAsync(Providers(("inc-1", "CDN errors")));

        Assert.Equal(new[] { "inc-1", "CVE-2026-1111" }, events.Signals.Select(s => s.ExternalKey));
        var watch = await service.GetWatchAsync();
        Assert.Equal("CVE-2026-1111", watch.Vulnerabilities[0].ExternalKey);
        Assert.True(watch.Vulnerabilities[0].Relevant);
        Assert.False(watch.Vulnerabilities[1].Relevant);
    }

    [Fact]
    public async Task AnIncidentIsLinkedToAnOutageThatItNamesAndThatWasActiveAtTheTime()
    {
        var (service, signals, _) = Create();
        await service.IngestAsync(Providers(("inc-1", "CDN errors")));
        signals.Items[0].StartedAtUtc = DateTime.UtcNow.AddMinutes(-30);

        var mentions = new Incident { Title = "Site lent", Description = "Erreurs 522 Cloudflare sur le site public", CreatedAtUtc = DateTime.UtcNow };
        var unrelated = new Incident { Title = "Imprimante", Description = "Plus d'encre", CreatedAtUtc = DateTime.UtcNow };
        var partialWord = new Incident { Title = "Problème", Description = "Le DNSSEC est mal configuré", CreatedAtUtc = DateTime.UtcNow };

        Assert.Single(await service.GetRelatedAsync(mentions));
        Assert.Empty(await service.GetRelatedAsync(unrelated));
        Assert.Empty(await service.GetRelatedAsync(partialWord));
    }

    [Fact]
    public async Task ABadBatchIsRefused()
    {
        var (service, _, _) = Create();
        Assert.False((await service.IngestAsync(new ExternalSignalBatchRequest { Source = "", Kind = ExternalSignalKind.Vulnerability })).Success);
        Assert.False((await service.IngestAsync(new ExternalSignalBatchRequest { Source = "x", Kind = (ExternalSignalKind)42 })).Success);
    }
}

public class TrendsTests
{
    [Fact]
    public async Task TrendsCompareWithThePreviousPeriodAndFindRecurringTopics()
    {
        var incidents = new SimpleIncidentRepository();
        var now = DateTime.UtcNow;
        Incident Add(string title, IncidentCategory category, double daysAgo, double? hoursToResolve = null, bool major = false)
        {
            var created = now.AddDays(-daysAgo);
            var incident = new Incident
            {
                Id = Guid.NewGuid(), Title = title, Description = title, Category = category, Priority = IncidentPriority.High,
                Status = hoursToResolve is null ? IncidentStatus.New : IncidentStatus.Resolved, CreatedAtUtc = created,
                ResolvedAtUtc = hoursToResolve is null ? null : created.AddHours(hoursToResolve.Value),
                FirstRespondedAtUtc = hoursToResolve is null ? null : created.AddMinutes(30), IsMajor = major
            };
            incidents.Items.Add(incident);
            return incident;
        }

        Add("VPN en panne", IncidentCategory.Network, 1, 2);
        Add("Panne du VPN", IncidentCategory.Network, 2, 4);
        Add("VPN hors service ce matin", IncidentCategory.Network, 3);
        Add("Imprimante bloquée", IncidentCategory.Infrastructure, 5);
        Add("Major incident: VPN en panne", IncidentCategory.Network, 1, major: true);
        Add("Base lente", IncidentCategory.Database, 35);
        Add("Base très lente", IncidentCategory.Database, 40);

        var service = new InsightsService(incidents, new IncidentSimilarity(new LocalHashingEmbeddingService(), new ListVectorStore()),
            new ExternalSignalService(new InMemorySignals(), new RecordingN8n(), Options.Create(new InsightsSettings())), Options.Create(new SlaSettings()));

        var trends = await service.GetTrendsAsync(30);

        Assert.Equal(4, trends.Created);
        Assert.Equal(2, trends.Resolved);
        Assert.Equal(100, trends.CreatedChangePercent);
        Assert.Equal(3, trends.MeanHoursToResolve);
        // Two resolved in time; two High incidents untouched for days missed their response target
        Assert.Equal(0.5, trends.SlaResponseCompliance);
        Assert.Equal(30, trends.Daily.Count);
        Assert.Equal(4, trends.Daily.Sum(d => d.Created));
        var network = trends.Categories.First();
        Assert.Equal(IncidentCategory.Network, network.Category);
        Assert.Equal(3, network.Count);
        Assert.Equal(2, trends.Categories.Single(c => c.Category == IncidentCategory.Database).PreviousCount);
        var topic = Assert.Single(trends.Topics);
        Assert.Equal(3, topic.Count);
        Assert.Contains("vpn", topic.Label);
        Assert.True(topic.Emerging);
        Assert.Equal("Major incident: VPN en panne", Assert.Single(trends.MajorIncidents).Title);
    }
}
