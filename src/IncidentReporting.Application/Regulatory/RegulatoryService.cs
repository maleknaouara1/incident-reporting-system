using IncidentReporting.Application.Common.Interfaces;
using IncidentReporting.Application.Common.Interfaces.Repositories;
using IncidentReporting.Application.Common.Models;
using IncidentReporting.Application.Incidents.Services;
using IncidentReporting.Application.Regulatory.Dtos;
using IncidentReporting.Domain.Entities;
using IncidentReporting.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace IncidentReporting.Application.Regulatory;

public class RegulatoryService
{
    private const int MaxText = 1000;

    private readonly IRegulatoryCaseRepository _cases;
    private readonly IIncidentRepository _incidents;
    private readonly IIncidentService _incidentService;
    private readonly ICurrentUserService _currentUser;
    private readonly IN8nService _events;
    private readonly ILogger<RegulatoryService> _logger;

    public RegulatoryService(IRegulatoryCaseRepository cases, IIncidentRepository incidents, IIncidentService incidentService,
        ICurrentUserService currentUser, IN8nService events, ILogger<RegulatoryService> logger)
    {
        _cases = cases;
        _incidents = incidents;
        _incidentService = incidentService;
        _currentUser = currentUser;
        _events = events;
        _logger = logger;
    }

    // Data is null when the incident was never declared
    public async Task<ApiResponse<RegulatoryCaseDto>> GetAsync(Guid incidentId, CancellationToken cancellationToken = default)
    {
        var incident = await _incidents.GetByIdAsync(incidentId, cancellationToken);
        if (incident is null)
            return Fail("Incident not found.");

        var found = await _cases.GetByIncidentAsync(incidentId, cancellationToken);
        return new() { Success = true, Message = "Done.", Data = found is null ? null : ToDto(found, incident.Title) };
    }

    public async Task<List<RegulatoryCaseDto>> GetOpenAsync(CancellationToken cancellationToken = default)
    {
        var result = new List<RegulatoryCaseDto>();
        foreach (var c in await _cases.GetOpenAsync(cancellationToken))
        {
            var incident = await _incidents.GetByIdAsync(c.IncidentId, cancellationToken);
            result.Add(ToDto(c, incident?.Title ?? string.Empty));
        }
        return result.OrderBy(c => c.Steps.Where(s => s.SentAtUtc is null).Min(s => s.DueAtUtc)).ToList();
    }

    public async Task<ApiResponse<RegulatoryCaseDto>> DeclareAsync(Guid incidentId, DeclareRegulatoryCaseRequest request, CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var aware = request.AwareAtUtc?.ToUniversalTime() ?? now;
        var reason = request.Reason?.Trim() ?? string.Empty;
        if (reason.Length is < 5 or > MaxText)
            return Fail($"Say why the incident is significant (5 to {MaxText} characters).");
        if (aware > now.AddMinutes(5))
            return Fail("The awareness time cannot be in the future.");

        var incident = await _incidents.GetByIdAsync(incidentId, cancellationToken);
        if (incident is null)
            return Fail("Incident not found.");

        var existing = await _cases.GetByIncidentAsync(incidentId, cancellationToken);
        if (existing is { WithdrawnAtUtc: null })
            return Fail("This incident is already declared significant.");

        var regulatoryCase = existing ?? new RegulatoryCase { Id = Guid.NewGuid(), IncidentId = incidentId };
        // Declared again after a withdrawal: a new clock, the steps already sent stay recorded
        regulatoryCase.AwareAtUtc = aware;
        regulatoryCase.Reason = reason;
        regulatoryCase.DeclaredByUserId = _currentUser.UserId;
        regulatoryCase.CreatedAtUtc = now;
        regulatoryCase.WithdrawnAtUtc = null;
        regulatoryCase.WithdrawnReason = null;
        regulatoryCase.RemindersSent = string.Empty;

        if (existing is null)
            await _cases.AddAsync(regulatoryCase, cancellationToken);
        await RecordAsync(incident, $"Declared a significant incident (NIS2). Aware since {aware:yyyy-MM-dd HH:mm} UTC. Reason: {reason}", cancellationToken);
        await _cases.SaveAsync(cancellationToken);
        return Ok(regulatoryCase, incident.Title);
    }

    public async Task<ApiResponse<RegulatoryCaseDto>> RecordStepAsync(Guid incidentId, RecordRegulatoryStepRequest request, CancellationToken cancellationToken = default)
    {
        var incident = await _incidents.GetByIdAsync(incidentId, cancellationToken);
        var c = incident is null ? null : await _cases.GetByIncidentAsync(incidentId, cancellationToken);
        if (incident is null || c is null || c.WithdrawnAtUtc is not null)
            return Fail("Incident not found.");

        var now = DateTime.UtcNow;
        var sent = request.SentAtUtc?.ToUniversalTime() ?? now;
        var reference = string.IsNullOrWhiteSpace(request.Reference) ? null : request.Reference.Trim();
        if (sent > now.AddMinutes(5) || sent < c.AwareAtUtc)
            return Fail("The sending time must be between the awareness time and now.");
        if (reference?.Length > 200)
            return Fail("The reference cannot exceed 200 characters.");

        switch (request.Step)
        {
            case RegulatoryStep.EarlyWarning when c.EarlyWarningSentAtUtc is null:
                (c.EarlyWarningSentAtUtc, c.EarlyWarningReference) = (sent, reference);
                break;
            case RegulatoryStep.Notification when c.NotificationSentAtUtc is null:
                (c.NotificationSentAtUtc, c.NotificationReference) = (sent, reference);
                break;
            // The one-month delay runs from the notification, so it has to be recorded first
            case RegulatoryStep.FinalReport when c.FinalReportSentAtUtc is null && c.NotificationSentAtUtc is not null:
                (c.FinalReportSentAtUtc, c.FinalReportReference) = (sent, reference);
                break;
            default:
                return Fail("This step is unknown, already recorded, or comes before the incident notification.");
        }

        var state = RegulatoryDeadlines.For(c).Single(s => s.Step == request.Step);
        await RecordAsync(incident,
            $"NIS2 {RegulatoryDeadlines.Label(request.Step)} sent {sent:yyyy-MM-dd HH:mm} UTC{(state.IsLate(now) ? " (after the deadline)" : "")}{(reference is null ? "" : $", reference {reference}")}.",
            cancellationToken);
        await _cases.SaveAsync(cancellationToken);
        return Ok(c, incident.Title);
    }

    public async Task<ApiResponse<RegulatoryCaseDto>> WithdrawAsync(Guid incidentId, WithdrawRegulatoryCaseRequest request, CancellationToken cancellationToken = default)
    {
        var reason = request.Reason?.Trim() ?? string.Empty;
        if (reason.Length is < 5 or > MaxText)
            return Fail($"Say why it is no longer significant (5 to {MaxText} characters).");

        var incident = await _incidents.GetByIdAsync(incidentId, cancellationToken);
        var c = incident is null ? null : await _cases.GetByIncidentAsync(incidentId, cancellationToken);
        if (incident is null || c is null || c.WithdrawnAtUtc is not null)
            return Fail("Incident not found.");

        c.WithdrawnAtUtc = DateTime.UtcNow;
        c.WithdrawnReason = reason;
        await RecordAsync(incident, $"NIS2 declaration withdrawn. Reason: {reason}", cancellationToken);
        await _cases.SaveAsync(cancellationToken);
        return Ok(c, incident.Title);
    }

    // Reminds once when a deadline is near and once when it is passed. Returns the reminders sent.
    public async Task<int> CheckDeadlinesAsync(DateTime nowUtc, CancellationToken cancellationToken = default)
    {
        var sent = 0;
        foreach (var c in await _cases.GetOpenAsync(cancellationToken))
        {
            var done = c.RemindersSent.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
            foreach (var step in RegulatoryDeadlines.For(c).Where(s => s.SentAtUtc is null))
            {
                // The final report only has a real deadline once the notification is sent
                if (step.Step == RegulatoryStep.FinalReport && c.NotificationSentAtUtc is null)
                    continue;

                var kind = nowUtc > step.DueAtUtc ? "overdue" : nowUtc > step.DueAtUtc - RegulatoryDeadlines.ReminderLead(step.Step) ? "soon" : null;
                if (kind is null || !done.Add($"{step.Step}:{kind}"))
                    continue;

                var incident = await _incidents.GetByIdAsync(c.IncidentId, cancellationToken);
                var dto = (await _incidentService.GetByIdAsync(c.IncidentId, cancellationToken)).Data;
                if (incident is null || dto is null)
                    continue;

                c.RemindersSent = string.Join(',', done);
                await RecordAsync(incident,
                    $"NIS2 {RegulatoryDeadlines.Label(step.Step)} {(kind == "overdue" ? "is overdue: it was" : "is")} due {step.DueAtUtc:yyyy-MM-dd HH:mm} UTC.", cancellationToken);
                await _cases.SaveAsync(cancellationToken);
                _logger.LogWarning("NIS2 {Step} of incident {IncidentId} is {Kind} (due {Due:u}).", step.Step, c.IncidentId, kind, step.DueAtUtc);
                await _events.NotifyRegulatoryDeadlineAsync(dto, RegulatoryDeadlines.Label(step.Step), step.DueAtUtc, kind == "overdue", cancellationToken);
                sent++;
            }
        }
        return sent;
    }

    private async Task RecordAsync(Incident incident, string description, CancellationToken cancellationToken)
    {
        incident.Histories.Add(new IncidentHistory
        {
            Id = Guid.NewGuid(),
            IncidentId = incident.Id,
            Action = IncidentHistoryAction.RegulatoryStep,
            Description = description.Length > 1000 ? description[..1000] : description,
            ChangedByUserId = _currentUser.IsAuthenticated ? _currentUser.UserId : null,
            CreatedAtUtc = DateTime.UtcNow
        });
        await _incidents.UpdateAsync(incident, cancellationToken);
    }

    private static RegulatoryCaseDto ToDto(RegulatoryCase c, string title) => new()
    {
        IncidentId = c.IncidentId,
        IncidentTitle = title,
        AwareAtUtc = c.AwareAtUtc,
        Reason = c.Reason,
        DeclaredByUserId = c.DeclaredByUserId,
        WithdrawnAtUtc = c.WithdrawnAtUtc,
        WithdrawnReason = c.WithdrawnReason,
        Steps = RegulatoryDeadlines.For(c).Select(s => new RegulatoryStepDto
        {
            Step = s.Step,
            DueAtUtc = s.DueAtUtc,
            SentAtUtc = s.SentAtUtc,
            Reference = s.Reference,
            IsLate = s.IsLate(DateTime.UtcNow)
        }).ToList()
    };

    private static ApiResponse<RegulatoryCaseDto> Ok(RegulatoryCase c, string title) => new() { Success = true, Message = "Done.", Data = ToDto(c, title) };

    private static ApiResponse<RegulatoryCaseDto> Fail(string message) => new() { Success = false, Message = message, Errors = new List<string> { message } };
}
