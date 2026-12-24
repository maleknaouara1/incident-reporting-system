using IncidentReporting.Application.Common.Interfaces.Repositories;
using IncidentReporting.Application.Common.Interfaces;
using IncidentReporting.Application.Common.Models;
using IncidentReporting.Application.Incidents.Dtos;
using IncidentReporting.Application.Incidents.Services;
using IncidentReporting.Application.Regulatory;
using IncidentReporting.Application.Regulatory.Dtos;
using IncidentReporting.Domain.Entities;
using IncidentReporting.Domain.Enums;
using IncidentReporting.UnitTests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using System.Reflection;

namespace IncidentReporting.UnitTests.Compliance;

public class RegulatoryTests
{
    private sealed class Cases : IRegulatoryCaseRepository
    {
        public List<RegulatoryCase> Items { get; } = new();
        public Task<RegulatoryCase?> GetByIncidentAsync(Guid incidentId, CancellationToken cancellationToken = default) => Task.FromResult(Items.FirstOrDefault(c => c.IncidentId == incidentId));
        public Task<List<RegulatoryCase>> GetOpenAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Items.Where(c => c.WithdrawnAtUtc is null && c.FinalReportSentAtUtc is null).ToList());
        public Task AddAsync(RegulatoryCase regulatoryCase, CancellationToken cancellationToken = default) { Items.Add(regulatoryCase); return Task.CompletedTask; }
        public Task SaveAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    // Only GetByIdAsync and NotifyRegulatoryDeadlineAsync are used by the service under test
    public class Proxy<T> : DispatchProxy where T : class
    {
        public Func<MethodInfo, object?[], object?> Handler { get; set; } = (_, _) => throw new NotSupportedException();
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Handler(method!, args!);
        public static T Create(Func<MethodInfo, object?[], object?> handler)
        {
            var proxy = DispatchProxy.Create<T, Proxy<T>>();
            ((Proxy<T>)(object)proxy).Handler = handler;
            return proxy;
        }
    }

    private readonly Cases _cases = new();
    private readonly SimpleIncidentRepository _incidents = new();
    private readonly List<(string Step, bool Overdue)> _alerts = new();
    private readonly Incident _incident = new() { Id = Guid.NewGuid(), Title = "Ransomware on file server", Category = IncidentCategory.Security };
    private readonly RegulatoryService _service;

    public RegulatoryTests()
    {
        _incidents.Items.Add(_incident);
        var incidentService = Proxy<IIncidentService>.Create((method, _) => method.Name == nameof(IIncidentService.GetByIdAsync)
            ? Task.FromResult(new ApiResponse<IncidentDto> { Success = true, Data = new IncidentDto { Id = _incident.Id, Title = _incident.Title } })
            : throw new NotSupportedException(method.Name));
        var events = Proxy<IN8nService>.Create((method, args) =>
        {
            if (method.Name != nameof(IN8nService.NotifyRegulatoryDeadlineAsync)) throw new NotSupportedException(method.Name);
            _alerts.Add(((string)args[1]!, (bool)args[3]!));
            return Task.CompletedTask;
        });
        _service = new RegulatoryService(_cases, _incidents, incidentService, new FixedCurrentUser(Guid.NewGuid(), UserRole.Engineer), events, NullLogger<RegulatoryService>.Instance);
    }

    private Task<ApiResponse<RegulatoryCaseDto>> Declare(DateTime? aware = null) =>
        _service.DeclareAsync(_incident.Id, new DeclareRegulatoryCaseRequest { AwareAtUtc = aware, Reason = "Customer data encrypted" });

    [Fact]
    public async Task DeadlinesRunFromAwareness_AndTheFinalReportFromTheNotification()
    {
        var aware = DateTime.UtcNow.AddHours(-30);
        var steps = (await Declare(aware)).Data!.Steps;

        Assert.Equal(aware.AddHours(24), steps[0].DueAtUtc);
        Assert.Equal(aware.AddHours(72), steps[1].DueAtUtc);
        Assert.Equal(aware.AddHours(72).AddMonths(1), steps[2].DueAtUtc);
        Assert.True(steps[0].IsLate);
        Assert.False(steps[1].IsLate);

        var sent = DateTime.UtcNow.AddMinutes(-1);
        var after = await _service.RecordStepAsync(_incident.Id, new RecordRegulatoryStepRequest { Step = RegulatoryStep.Notification, SentAtUtc = sent, Reference = "CSIRT-42" });

        Assert.True(after.Success);
        Assert.Equal(sent.AddMonths(1), after.Data!.Steps[2].DueAtUtc);
        Assert.Contains(_incident.Histories, h => h.Action == IncidentHistoryAction.RegulatoryStep && h.Description!.Contains("CSIRT-42"));
    }

    [Fact]
    public async Task RejectsFutureAwareness_DoubleDeclaration_AndStepsOutOfOrder()
    {
        Assert.False((await Declare(DateTime.UtcNow.AddHours(1))).Success);
        Assert.True((await Declare()).Success);
        Assert.False((await Declare()).Success);

        Assert.False((await _service.RecordStepAsync(_incident.Id, new RecordRegulatoryStepRequest { Step = RegulatoryStep.FinalReport })).Success);
        Assert.False((await _service.RecordStepAsync(_incident.Id, new RecordRegulatoryStepRequest { Step = RegulatoryStep.EarlyWarning, SentAtUtc = DateTime.UtcNow.AddDays(-2) })).Success);
        Assert.True((await _service.RecordStepAsync(_incident.Id, new RecordRegulatoryStepRequest { Step = RegulatoryStep.EarlyWarning })).Success);
        Assert.False((await _service.RecordStepAsync(_incident.Id, new RecordRegulatoryStepRequest { Step = RegulatoryStep.EarlyWarning })).Success);
    }

    [Fact]
    public async Task RemindsOnceBeforeAndOnceAfterEachDeadline()
    {
        var aware = DateTime.UtcNow.AddMinutes(-1);
        await Declare(aware);

        Assert.Equal(0, await _service.CheckDeadlinesAsync(aware.AddHours(10)));
        Assert.Equal(1, await _service.CheckDeadlinesAsync(aware.AddHours(19)));
        Assert.Equal(0, await _service.CheckDeadlinesAsync(aware.AddHours(20)));
        Assert.Equal(1, await _service.CheckDeadlinesAsync(aware.AddHours(25)));
        Assert.Equal(0, await _service.CheckDeadlinesAsync(aware.AddHours(26)));
        Assert.Equal(new[] { false, true }, _alerts.Select(a => a.Overdue));

        // No reminder for a final report nobody can owe yet
        await _service.CheckDeadlinesAsync(aware.AddDays(60));
        Assert.DoesNotContain(_alerts, a => a.Step.StartsWith("final"));
    }

    [Fact]
    public async Task AWithdrawnCaseIsSilent_AndCanBeDeclaredAgain()
    {
        await Declare(DateTime.UtcNow.AddDays(-5));
        Assert.True((await _service.WithdrawAsync(_incident.Id, new WithdrawRegulatoryCaseRequest { Reason = "False alarm" })).Success);

        Assert.Equal(0, await _service.CheckDeadlinesAsync(DateTime.UtcNow));
        Assert.True((await Declare()).Success);
        Assert.Single(_cases.Items);
    }
}
