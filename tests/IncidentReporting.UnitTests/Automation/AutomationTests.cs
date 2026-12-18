using System.Net;
using System.Text.Json;
using IncidentReporting.Application.Common.Interfaces;
using IncidentReporting.Application.Common.Interfaces.Repositories;
using IncidentReporting.Application.Common.Settings;
using IncidentReporting.Application.Incidents.Dtos;
using IncidentReporting.Application.Incidents.Services;
using IncidentReporting.Application.Incidents.Sla;
using IncidentReporting.Application.Integrations;
using IncidentReporting.Application.Integrations.Dtos;
using IncidentReporting.Domain.Entities;
using IncidentReporting.Domain.Enums;
using IncidentReporting.Infrastructure.AI;
using IncidentReporting.Infrastructure.Integrations;
using IncidentReporting.UnitTests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace IncidentReporting.UnitTests.Automation;

internal sealed class InMemoryEvents : IIntegrationEventRepository
{
    public List<IntegrationEvent> Items { get; } = new();

    public Task AddAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken = default)
    {
        Items.Add(integrationEvent);
        return Task.CompletedTask;
    }

    public Task<IntegrationEvent?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        Task.FromResult(Items.FirstOrDefault(e => e.Id == id));

    public Task<List<IntegrationEvent>> GetDueAsync(DateTime nowUtc, int take, CancellationToken cancellationToken = default) =>
        Task.FromResult(Items.Where(e => e.DeliveredAtUtc == null && e.FailedAtUtc == null && e.NextAttemptAtUtc <= nowUtc)
            .OrderBy(e => e.OccurredAtUtc).Take(take).ToList());

    public Task UpdateAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<int> DeleteDeliveredBeforeAsync(DateTime cutoffUtc, CancellationToken cancellationToken = default) =>
        Task.FromResult(Items.RemoveAll(e => e.DeliveredAtUtc < cutoffUtc));

    public Task<AutomationStatusDto> GetStatusAsync(DateTime sinceUtc, CancellationToken cancellationToken = default) =>
        Task.FromResult(new AutomationStatusDto { Pending = Items.Count(e => e.DeliveredAtUtc == null && e.FailedAtUtc == null) });
}

internal sealed class Users : IUserRepository
{
    public List<ApplicationUser> All { get; } = new();
    public Task<ApplicationUser?> GetByEmailAsync(string email, CancellationToken cancellationToken = default) => Task.FromResult(All.FirstOrDefault(u => u.Email == email));
    public Task<ApplicationUser?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult(All.FirstOrDefault(u => u.Id == id));
    public Task<ApplicationUser> AddAsync(ApplicationUser user, CancellationToken cancellationToken = default) => Task.FromResult(user);
    public Task UpdateAsync(ApplicationUser user, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task<List<ApplicationUser>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult(All.ToList());
    public Task<bool> AnyWithRoleAsync(UserRole role, CancellationToken cancellationToken = default) => Task.FromResult(false);
    public Task SetSpecialtiesAsync(Guid userId, IReadOnlyCollection<IncidentCategory> categories, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

internal sealed class FixedClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Now;
}

internal sealed class ScriptedHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, string, HttpResponseMessage> _respond;
    public List<(HttpRequestMessage Request, string Body)> Requests { get; } = new();

    public ScriptedHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond) => _respond = respond;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add((request, body));
        return _respond(request, body);
    }
}

public class WebhookSignerTests
{
    [Fact]
    public void MatchesAReferenceHmac()
    {
        Assert.Equal("sha256=8cb2c3355fca388e9ac2caec004f4d5d7045d74937ab5faad61dc11682247a9f",
            WebhookSigner.Sign("test-secret", 1700000000, "{\"a\":1}"));
    }

    [Fact]
    public void RejectsTamperedBodiesWrongSecretsAndOldTimestamps()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1700000100);
        var signature = WebhookSigner.Sign("s3cret", 1700000000, "{\"a\":1}");
        var tolerance = TimeSpan.FromMinutes(5);

        Assert.True(WebhookSigner.Verify("s3cret", 1700000000, "{\"a\":1}", signature, now, tolerance));
        Assert.False(WebhookSigner.Verify("s3cret", 1700000000, "{\"a\":2}", signature, now, tolerance));
        Assert.False(WebhookSigner.Verify("other", 1700000000, "{\"a\":1}", signature, now, tolerance));
        Assert.False(WebhookSigner.Verify("s3cret", 1700000000, "{\"a\":1}", signature, now.AddHours(1), tolerance));
    }
}

public class IntegrationEventDispatcherTests
{
    private const string Secret = "dispatch-secret";

    private static (IntegrationEventDispatcher Dispatcher, InMemoryEvents Events, ScriptedHandler Handler, FixedClock Clock) Create(
        Func<HttpRequestMessage, string, HttpResponseMessage> respond, string secret = Secret, bool enabled = true, int maxAttempts = 3)
    {
        var events = new InMemoryEvents();
        var handler = new ScriptedHandler(respond);
        var clock = new FixedClock();
        var dispatcher = new IntegrationEventDispatcher(
            new HttpClient(handler),
            events,
            Options.Create(new N8nSettings { IsEnabled = enabled, WebhookUrl = "http://n8n.test/webhook/incident-events", SigningSecret = secret, MaxAttempts = maxAttempts }),
            NullLogger<IntegrationEventDispatcher>.Instance,
            clock);
        return (dispatcher, events, handler, clock);
    }

    private static IntegrationEvent Event(DateTime due) => new()
    {
        Id = Guid.NewGuid(), Type = "incident.created", PayloadJson = "{\"type\":\"incident.created\",\"note\":\"é\"}",
        OccurredAtUtc = due, NextAttemptAtUtc = due
    };

    [Fact]
    public async Task DeliversDueEventsSignedSoTheReceiverCanVerifyThem()
    {
        var (dispatcher, events, handler, clock) = Create((_, _) => new HttpResponseMessage(HttpStatusCode.OK));
        var due = Event(clock.Now.UtcDateTime);
        var later = Event(clock.Now.UtcDateTime.AddMinutes(5));
        events.Items.AddRange(new[] { due, later });

        var delivered = await dispatcher.DispatchDueAsync();

        Assert.Equal(1, delivered);
        var (request, body) = Assert.Single(handler.Requests);
        Assert.Equal(due.PayloadJson, body);
        Assert.Equal("incident.created", request.Headers.GetValues(WebhookSigner.EventTypeHeader).Single());
        Assert.Equal(due.Id.ToString(), request.Headers.GetValues(WebhookSigner.EventIdHeader).Single());
        var timestamp = long.Parse(request.Headers.GetValues(WebhookSigner.TimestampHeader).Single());
        var signature = request.Headers.GetValues(WebhookSigner.SignatureHeader).Single();
        Assert.True(WebhookSigner.Verify(Secret, timestamp, body, signature, clock.Now, TimeSpan.FromMinutes(5)));
        Assert.NotNull(due.DeliveredAtUtc);
        Assert.Null(later.DeliveredAtUtc);
    }

    [Fact]
    public async Task RetriesWithBackoffThenGivesUp()
    {
        var (dispatcher, events, handler, clock) = Create((_, _) => new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("n8n down") });
        var integrationEvent = Event(clock.Now.UtcDateTime);
        events.Items.Add(integrationEvent);

        await dispatcher.DispatchDueAsync();
        Assert.Equal(1, integrationEvent.Attempts);
        Assert.Equal(clock.Now.UtcDateTime.AddSeconds(30), integrationEvent.NextAttemptAtUtc);
        Assert.Equal(502, integrationEvent.LastStatusCode);
        Assert.Contains("n8n down", integrationEvent.LastError);

        // Not due yet: nothing sent
        await dispatcher.DispatchDueAsync();
        Assert.Single(handler.Requests);

        clock.Now = clock.Now.AddMinutes(1);
        await dispatcher.DispatchDueAsync();
        Assert.Equal(clock.Now.UtcDateTime.AddMinutes(1), integrationEvent.NextAttemptAtUtc);

        clock.Now = clock.Now.AddMinutes(2);
        await dispatcher.DispatchDueAsync();
        Assert.Equal(3, integrationEvent.Attempts);
        Assert.NotNull(integrationEvent.FailedAtUtc);
        Assert.Null(integrationEvent.DeliveredAtUtc);
    }

    [Fact]
    public async Task ANetworkErrorIsRetriedToo()
    {
        var (dispatcher, events, _, clock) = Create((_, _) => throw new HttpRequestException("connection refused"));
        var integrationEvent = Event(clock.Now.UtcDateTime);
        events.Items.Add(integrationEvent);

        await dispatcher.DispatchDueAsync();

        Assert.Equal("connection refused", integrationEvent.LastError);
        Assert.Null(integrationEvent.FailedAtUtc);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData(Secret, false)]
    public async Task SendsNothingWithoutASigningSecretOrWhenDisabled(string secret, bool enabled)
    {
        var (dispatcher, events, handler, clock) = Create((_, _) => new HttpResponseMessage(HttpStatusCode.OK), secret, enabled);
        events.Items.Add(Event(clock.Now.UtcDateTime));

        Assert.Equal(0, await dispatcher.DispatchDueAsync());
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void BackoffDoublesUpToOneHour()
    {
        Assert.Equal(TimeSpan.FromSeconds(30), IntegrationEventDispatcher.RetryDelay(1));
        Assert.Equal(TimeSpan.FromMinutes(4), IntegrationEventDispatcher.RetryDelay(4));
        Assert.Equal(TimeSpan.FromHours(1), IntegrationEventDispatcher.RetryDelay(20));
    }
}

public class IntegrationEventPublisherTests
{
    private static (IntegrationEventPublisher Publisher, InMemoryEvents Events, Users Users) Create(bool enabled = true)
    {
        var events = new InMemoryEvents();
        var users = new Users();
        var publisher = new IntegrationEventPublisher(events, users,
            Options.Create(new N8nSettings { IsEnabled = enabled }),
            Options.Create(new FrontendSettings { BaseUrl = "https://incidents.example.test/" }),
            NullLogger<IntegrationEventPublisher>.Instance);
        return (publisher, events, users);
    }

    private static IncidentDto Incident(Guid? assignee = null) => new()
    {
        Id = Guid.Parse("c3d0145f-b4f5-46ab-a4f2-7104abac762e"),
        Title = "VPN en panne",
        Description = "Plus de VPN, appelez-moi au 06 12 34 56 78 ou rita@corp.test\n\n--- Reported via email from rita@corp.test at 2026-12-01 ---",
        Priority = IncidentPriority.Critical,
        Status = IncidentStatus.New,
        Category = IncidentCategory.Network,
        AssignedToUserId = assignee,
        CreatedAtUtc = new DateTime(2026, 12, 18, 8, 0, 0, DateTimeKind.Utc)
    };

    [Fact]
    public async Task RecordsAVersionedEventWithALinkAndNoPersonalData()
    {
        var (publisher, events, users) = Create();
        var dana = new ApplicationUser { Id = Guid.NewGuid(), FullName = "Dana Engineer" };
        users.All.Add(dana);

        await publisher.NotifyIncidentAssignedAsync(Incident(dana.Id));

        var saved = Assert.Single(events.Items);
        Assert.Equal("incident.assigned", saved.Type);
        using var json = JsonDocument.Parse(saved.PayloadJson);
        var root = json.RootElement;
        Assert.Equal(saved.Id.ToString(), root.GetProperty("id").GetString());
        Assert.Equal(1, root.GetProperty("version").GetInt32());
        var incident = root.GetProperty("data").GetProperty("incident");
        Assert.Equal("c3d0145f", incident.GetProperty("reference").GetString());
        Assert.Equal("Critical", incident.GetProperty("priority").GetString());
        Assert.Equal("Dana Engineer", incident.GetProperty("assignedToName").GetString());
        Assert.Equal("https://incidents.example.test/incidents/c3d0145f-b4f5-46ab-a4f2-7104abac762e", incident.GetProperty("url").GetString());
        var excerpt = incident.GetProperty("excerpt").GetString()!;
        Assert.DoesNotContain("06 12 34 56 78", excerpt);
        Assert.DoesNotContain("rita@corp.test", excerpt);
        Assert.DoesNotContain("Reported via email", excerpt);
    }

    [Fact]
    public async Task StatusAndSlaEventsCarryTheirDetails()
    {
        var (publisher, events, _) = Create();

        await publisher.NotifyIncidentStatusChangedAsync(Incident(), IncidentStatus.Assigned);
        await publisher.NotifySlaBreachedAsync(Incident(), "response", 15, new DateTime(2026, 12, 18, 8, 15, 0, DateTimeKind.Utc));

        using var status = JsonDocument.Parse(events.Items[0].PayloadJson);
        Assert.Equal("Assigned", status.RootElement.GetProperty("data").GetProperty("oldStatus").GetString());
        using var sla = JsonDocument.Parse(events.Items[1].PayloadJson);
        Assert.Equal("incident.sla_breached", events.Items[1].Type);
        Assert.Equal("response", sla.RootElement.GetProperty("data").GetProperty("sla").GetProperty("kind").GetString());
        Assert.Equal(15, sla.RootElement.GetProperty("data").GetProperty("sla").GetProperty("targetMinutes").GetInt32());
    }

    [Fact]
    public async Task RecordsNothingWhenAutomationIsDisabled()
    {
        var (publisher, events, _) = Create(enabled: false);

        await publisher.NotifyIncidentCreatedAsync(Incident());

        Assert.Empty(events.Items);
    }
}

public class SlaTests
{
    private static readonly DateTime Now = new(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);

    private sealed class RecordingEvents : IN8nService
    {
        public List<(Guid IncidentId, string Kind, int Minutes)> Breaches { get; } = new();
        public Task NotifyIncidentCreatedAsync(IncidentDto incident, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task NotifyIncidentAssignedAsync(IncidentDto incident, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task NotifyIncidentStatusChangedAsync(IncidentDto incident, IncidentStatus oldStatus, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task NotifySlaBreachedAsync(IncidentDto incident, string kind, int targetMinutes, DateTime dueAtUtc, CancellationToken cancellationToken = default)
        {
            Breaches.Add((incident.Id, kind, targetMinutes));
            return Task.CompletedTask;
        }
    }

    private static (SlaMonitor Monitor, SimpleIncidentRepository Incidents, RecordingEvents Events) Create(bool enabled = true)
    {
        var incidents = new SimpleIncidentRepository();
        var events = new RecordingEvents();
        var settings = Options.Create(new SlaSettings { Enabled = enabled });
        var service = new IncidentService(incidents, new FixedCurrentUser(Guid.NewGuid(), UserRole.Admin), new RuleBasedIncidentAnalyzer(),
            events, new Users(), slaSettings: settings);
        return (new SlaMonitor(incidents, service, events, settings, NullLogger<SlaMonitor>.Instance), incidents, events);
    }

    private static Incident Incident(IncidentPriority priority, TimeSpan age, IncidentStatus status = IncidentStatus.New) => new()
    {
        Id = Guid.NewGuid(), Title = "Test", Priority = priority, Status = status, CreatedAtUtc = Now - age
    };

    [Fact]
    public void DueTimesFollowThePriority()
    {
        var critical = SlaPolicy.Evaluate(Incident(IncidentPriority.Critical, TimeSpan.FromMinutes(10)), new SlaSettings(), Now)!;
        Assert.Equal(Now.AddMinutes(5), critical.ResponseDueAtUtc);
        Assert.Equal(Now.AddMinutes(230), critical.ResolutionDueAtUtc);
        Assert.False(critical.ResponseBreached);

        var late = SlaPolicy.Evaluate(Incident(IncidentPriority.Critical, TimeSpan.FromMinutes(20)), new SlaSettings(), Now)!;
        Assert.True(late.ResponseBreached);
        Assert.Null(SlaPolicy.Evaluate(Incident(IncidentPriority.Low, TimeSpan.Zero), new SlaSettings { Enabled = false }, Now));
    }

    [Fact]
    public void AResponseInTimeOrAResolutionInTimeIsNotABreach()
    {
        var incident = Incident(IncidentPriority.High, TimeSpan.FromHours(10), IncidentStatus.Resolved);
        incident.FirstRespondedAtUtc = incident.CreatedAtUtc.AddMinutes(30);
        incident.ResolvedAtUtc = incident.CreatedAtUtc.AddHours(7);

        var state = SlaPolicy.Evaluate(incident, new SlaSettings(), Now)!;

        Assert.False(state.ResponseBreached);
        Assert.False(state.ResolutionBreached);
    }

    [Fact]
    public async Task AMissedTargetIsRecordedAndPublishedOnce()
    {
        var (monitor, incidents, events) = Create();
        var late = Incident(IncidentPriority.Critical, TimeSpan.FromMinutes(20));
        var fine = Incident(IncidentPriority.Low, TimeSpan.FromMinutes(20));
        incidents.Items.AddRange(new[] { late, fine });

        Assert.Equal(1, await monitor.CheckAsync(Now));
        Assert.Equal(0, await monitor.CheckAsync(Now.AddMinutes(1)));

        Assert.Equal(Now, late.SlaResponseBreachedAtUtc);
        var history = Assert.Single(late.Histories);
        Assert.Equal(IncidentHistoryAction.SlaBreached, history.Action);
        Assert.Null(history.ChangedByUserId);
        Assert.StartsWith("Response target missed: 15 minutes for a Critical incident", history.Description);
        Assert.Equal(new[] { (late.Id, "response", 15) }, events.Breaches);
        Assert.Empty(fine.Histories);
    }

    [Fact]
    public async Task AnIncidentInProgressCanStillMissItsResolutionTarget()
    {
        var (monitor, incidents, events) = Create();
        var incident = Incident(IncidentPriority.High, TimeSpan.FromHours(9), IncidentStatus.InProgress);
        incident.FirstRespondedAtUtc = incident.CreatedAtUtc.AddMinutes(10);
        incidents.Items.Add(incident);

        await monitor.CheckAsync(Now);

        Assert.Null(incident.SlaResponseBreachedAtUtc);
        Assert.NotNull(incident.SlaResolutionBreachedAtUtc);
        Assert.Equal(new[] { (incident.Id, "resolution", 480) }, events.Breaches);
    }

    [Fact]
    public async Task DisabledSlasAreNeverChecked()
    {
        var (monitor, incidents, events) = Create(enabled: false);
        incidents.Items.Add(Incident(IncidentPriority.Critical, TimeSpan.FromDays(3)));

        Assert.Equal(0, await monitor.CheckAsync(Now));
        Assert.Empty(events.Breaches);
    }

    [Fact]
    public async Task StartingWorkRecordsTheFirstResponseAndTheDtoShowsTheSla()
    {
        var (_, incidents, events) = Create();
        var service = new IncidentService(incidents, new FixedCurrentUser(Guid.NewGuid(), UserRole.Engineer), new RuleBasedIncidentAnalyzer(),
            events, new Users(), slaSettings: Options.Create(new SlaSettings()));
        var incident = Incident(IncidentPriority.Medium, TimeSpan.FromMinutes(5), IncidentStatus.Assigned);
        incident.CreatedAtUtc = DateTime.UtcNow.AddMinutes(-5);
        incidents.Items.Add(incident);

        var response = await service.UpdateStatusAsync(incident.Id, new UpdateIncidentStatusRequest { Status = IncidentStatus.InProgress });

        Assert.NotNull(incident.FirstRespondedAtUtc);
        Assert.Equal(incident.CreatedAtUtc.AddMinutes(240), response.Data!.SlaResponseDueAtUtc);
        Assert.Equal(incident.CreatedAtUtc.AddMinutes(1440), response.Data.SlaResolutionDueAtUtc);
        Assert.False(response.Data.SlaResponseBreached);
    }
}

public class AutomationServiceTests
{
    private static (AutomationService Service, SimpleIncidentRepository Incidents, InMemoryEvents Events) Create(bool enabled = true)
    {
        var incidents = new SimpleIncidentRepository();
        var events = new InMemoryEvents();
        var n8n = Options.Create(new N8nSettings { IsEnabled = enabled, WebhookUrl = "http://n8n/webhook", SigningSecret = "s" });
        var frontend = Options.Create(new FrontendSettings { BaseUrl = "https://app.test" });
        var publisher = new IntegrationEventPublisher(events, new Users(), n8n, frontend, NullLogger<IntegrationEventPublisher>.Instance);
        var service = new AutomationService(incidents, events, publisher, n8n,
            Options.Create(new IntegrationSettings { ApiKey = "k" }), Options.Create(new SlaSettings()), frontend);
        return (service, incidents, events);
    }

    [Fact]
    public async Task TheDigestSummarizesTheDayAndListsBreachesAndUnassignedIncidents()
    {
        var (service, incidents, _) = Create();
        var now = DateTime.UtcNow;
        incidents.Items.AddRange(new[]
        {
            new Incident { Id = Guid.NewGuid(), Title = "Old critical", Priority = IncidentPriority.Critical, Status = IncidentStatus.New, Category = IncidentCategory.Network, CreatedAtUtc = now.AddHours(-30) },
            new Incident { Id = Guid.NewGuid(), Title = "Fresh low", Priority = IncidentPriority.Low, Status = IncidentStatus.Assigned, Category = IncidentCategory.Application, AssignedToUserId = Guid.NewGuid(), CreatedAtUtc = now.AddHours(-1) },
            new Incident { Id = Guid.NewGuid(), Title = "Fixed", Priority = IncidentPriority.High, Status = IncidentStatus.Resolved, Category = IncidentCategory.Network, CreatedAtUtc = now.AddHours(-5), ResolvedAtUtc = now.AddHours(-2) }
        });

        var digest = await service.GetDigestAsync(24);

        Assert.Equal(2, digest.Created);
        Assert.Equal(1, digest.Resolved);
        Assert.Equal(2, digest.Open);
        Assert.Equal(1, digest.Unassigned);
        Assert.Equal(1, digest.OpenByPriority["Critical"]);
        Assert.Equal("Old critical", Assert.Single(digest.SlaBreached).Title);
        Assert.StartsWith("https://app.test/incidents/", digest.OldestUnassigned.Single().Url);
    }

    [Fact]
    public async Task AutomationNotesGoToTheHistoryWithoutAnAuthor()
    {
        var (service, incidents, _) = Create();
        var incident = new Incident { Id = Guid.NewGuid(), Title = "VPN", Status = IncidentStatus.New };
        incidents.Items.Add(incident);

        var response = await service.AddNoteAsync(incident.Id, new AutomationNoteRequest { Message = "  Alert sent to Slack  " });

        Assert.True(response.Success);
        var note = Assert.Single(incident.Histories);
        Assert.Equal(IncidentHistoryAction.AutomationNote, note.Action);
        Assert.Equal("Alert sent to Slack", note.Description);
        Assert.Null(note.ChangedByUserId);
        Assert.False((await service.AddNoteAsync(Guid.NewGuid(), new AutomationNoteRequest { Message = "x" })).Success);
        Assert.False((await service.AddNoteAsync(incident.Id, new AutomationNoteRequest { Message = " " })).Success);
    }

    [Fact]
    public async Task AFailedEventCanBeRetriedAndATestEventQueued()
    {
        var (service, _, events) = Create();
        var failed = new IntegrationEvent { Id = Guid.NewGuid(), Type = "incident.created", PayloadJson = "{}", Attempts = 8, FailedAtUtc = DateTime.UtcNow };
        events.Items.Add(failed);

        Assert.True((await service.RetryAsync(failed.Id)).Success);
        Assert.Null(failed.FailedAtUtc);
        Assert.Equal(0, failed.Attempts);

        Assert.True((await service.SendTestAsync()).Success);
        Assert.Equal("test.ping", events.Items.Last().Type);

        var (disabled, _, _) = Create(enabled: false);
        Assert.False((await disabled.SendTestAsync()).Success);
    }
}

public class SlaBacklogTests
{
    [Fact]
    public async Task AnOldBreachIsRecordedQuietlySoAFirstStartDoesNotFloodTheChannels()
    {
        var incidents = new SimpleIncidentRepository();
        var published = new List<string>();
        var events = new CapturingEvents(published);
        var settings = Options.Create(new SlaSettings());
        var service = new IncidentService(incidents, new FixedCurrentUser(Guid.NewGuid(), UserRole.Admin), new RuleBasedIncidentAnalyzer(), events, new Users(), slaSettings: settings);
        var monitor = new SlaMonitor(incidents, service, events, settings, NullLogger<SlaMonitor>.Instance);
        var now = new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
        var backlog = new Incident { Id = Guid.NewGuid(), Title = "October", Priority = IncidentPriority.Medium, Status = IncidentStatus.New, CreatedAtUtc = now.AddDays(-60) };
        var fresh = new Incident { Id = Guid.NewGuid(), Title = "Now", Priority = IncidentPriority.Critical, Status = IncidentStatus.New, CreatedAtUtc = now.AddMinutes(-16) };
        incidents.Items.AddRange(new[] { backlog, fresh });

        await monitor.CheckAsync(now);

        Assert.Equal(2, backlog.Histories.Count(h => h.Action == IncidentHistoryAction.SlaBreached));
        Assert.Equal(new[] { $"{fresh.Id}:response" }, published);
        Assert.Equal("1 minute", SlaMonitor.Describe(1));
        Assert.Equal("4 hours", SlaMonitor.Describe(240));
    }

    private sealed class CapturingEvents : IN8nService
    {
        private readonly List<string> _published;
        public CapturingEvents(List<string> published) => _published = published;
        public Task NotifyIncidentCreatedAsync(IncidentDto incident, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task NotifyIncidentAssignedAsync(IncidentDto incident, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task NotifyIncidentStatusChangedAsync(IncidentDto incident, IncidentStatus oldStatus, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task NotifySlaBreachedAsync(IncidentDto incident, string kind, int targetMinutes, DateTime dueAtUtc, CancellationToken cancellationToken = default)
        {
            _published.Add($"{incident.Id}:{kind}");
            return Task.CompletedTask;
        }
    }
}
