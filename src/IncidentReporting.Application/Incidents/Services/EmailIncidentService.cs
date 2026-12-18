using System.Text.RegularExpressions;
using IncidentReporting.Application.Common.Interfaces;
using IncidentReporting.Application.Common.Interfaces.Repositories;
using IncidentReporting.Application.Common.Models;
using IncidentReporting.Application.Common.Settings;
using IncidentReporting.Application.Incidents.Dtos;
using IncidentReporting.Application.Knowledge;
using IncidentReporting.Application.Knowledge.Dtos;
using IncidentReporting.Domain.Enums;
using IncidentReporting.Domain.Exceptions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace IncidentReporting.Application.Incidents.Services;

public class EmailIncidentService : IEmailIncidentService
{
    private const int TitleMaxLength = 200;
    private const int DescriptionMaxLength = 4000;

    private readonly IIncidentService _incidentService;
    private readonly IIncidentRepository _incidentRepository;
    private readonly IUserRepository _userRepository;
    private readonly EmailIntakeSettings _settings;
    private readonly IEmailSender _emailSender;
    private readonly FrontendSettings _frontendSettings;
    private readonly ILogger<EmailIncidentService> _logger;
    private readonly IKnowledgeSearchService? _knowledge;

    public EmailIncidentService(
        IIncidentService incidentService,
        IIncidentRepository incidentRepository,
        IUserRepository userRepository,
        IOptions<EmailIntakeSettings> settings,
        IEmailSender emailSender,
        IOptions<FrontendSettings> frontendSettings,
        ILogger<EmailIncidentService> logger,
        IKnowledgeSearchService? knowledge = null)
    {
        _knowledge = knowledge;
        _incidentService = incidentService;
        _incidentRepository = incidentRepository;
        _userRepository = userRepository;
        _settings = settings.Value;
        _emailSender = emailSender;
        _frontendSettings = frontendSettings.Value;
        _logger = logger;
    }

    public async Task<ApiResponse<IncidentDto>> CreateFromEmailAsync(
        EmailIncidentRequest request,
        CancellationToken cancellationToken = default)
    {
        var from = request.From.Trim().ToLowerInvariant();
        var subject = CollapseWhitespace(request.Subject);
        var body = request.Body.Trim();
        var messageId = request.MessageId.Trim();

        var existing = await _incidentRepository.GetBySourceMessageIdAsync(messageId, cancellationToken);
        if (existing is not null)
        {
            _logger.LogInformation("Email intake idempotent replay for MessageId {MessageId} -> Incident {IncidentId}.", messageId, existing.Id);
            return await _incidentService.GetByIdAsync(existing.Id, cancellationToken);
        }

        if (!request.AiAnalysis.IsIncident)
        {
            _logger.LogInformation("Email intake rejected for MessageId {MessageId}: AI triage marked IsIncident=false.", messageId);
            return new ApiResponse<IncidentDto>
            {
                Success = false,
                Message = "The supplied email was not classified as an incident.",
                Errors = new List<string> { "AiAnalysis.IsIncident is false; the n8n triage workflow should not forward non-incident emails to this endpoint." }
            };
        }

        var creatorResult = await ResolveCreatedByUserIdAsync(from, cancellationToken);
        if (!creatorResult.Success)
        {
            return new ApiResponse<IncidentDto>
            {
                Success = false,
                Message = creatorResult.Message,
                Errors = creatorResult.Errors
            };
        }

        var duplicate = await FindDuplicateAsync(subject, body, cancellationToken);
        if (duplicate is not null)
            return await AddToExistingAsync(duplicate, from, subject, body, creatorResult.Data, cancellationToken);

        var createRequest = new CreateIncidentRequest
        {
            Title = BuildTitle(subject),
            Description = BuildDescription(body, from, request.ReceivedAtUtc),
            Priority = request.AiAnalysis.SuggestedPriority,
            Category = request.AiAnalysis.SuggestedCategory
        };

        var context = new IncidentCreationContext(creatorResult.Data, IncidentSource.Email, messageId, request.AiAnalysis);

        ApiResponse<IncidentDto> created;
        try
        {
            created = await _incidentService.CreateAsync(createRequest, context, cancellationToken);
        }
        catch (DuplicateIncidentSourceMessageIdException)
        {
            _logger.LogInformation("Concurrent email intake collision for MessageId {MessageId}. Resolving to existing incident.", messageId);

            var existingAfterRace = await _incidentRepository.GetBySourceMessageIdAsync(messageId, cancellationToken);
            if (existingAfterRace is not null)
                return await _incidentService.GetByIdAsync(existingAfterRace.Id, cancellationToken);

            return new ApiResponse<IncidentDto>
            {
                Success = false,
                Message = "Failed to process duplicate email.",
                Errors = new List<string> { "A conflicting incident could not be resolved." }
            };
        }

        if (!created.Success || created.Data is null)
            return created;

        var incident = created;
        if (_settings.AutoAssign)
        {
            var assigned = await _incidentService.AutoAssignAsync(created.Data.Id, cancellationToken);
            if (assigned.Success && assigned.Data is not null)
                incident = assigned;
        }

        if (_settings.SendNotifications)
        {
            var senderIsRegistered = creatorResult.Data != _settings.SystemUserId;
            await NotifyAsync(incident.Data!, senderIsRegistered ? from : null, cancellationToken);
        }

        return incident;
    }

    private async Task<DuplicateMatch?> FindDuplicateAsync(string subject, string body, CancellationToken cancellationToken)
    {
        if (!_settings.DetectDuplicates || _knowledge is null)
            return null;

        try
        {
            return await _knowledge.FindOpenDuplicateAsync(
                subject, body, TimeSpan.FromHours(Math.Max(1, _settings.DuplicateWindowHours)), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Better a duplicate incident than a lost report
            _logger.LogError(ex, "Duplicate detection failed; a new incident will be created.");
            return null;
        }
    }

    private async Task<ApiResponse<IncidentDto>> AddToExistingAsync(
        DuplicateMatch duplicate, string from, string subject, string body, Guid reporterId, CancellationToken cancellationToken)
    {
        var excerpt = body.Length > 1500 ? body[..1500] + "..." : body;
        var linked = await _incidentService.AddDuplicateReportAsync(
            duplicate.IncidentId,
            reporterId,
            $"Also reported by email from {from}: {subject}{Environment.NewLine}{Environment.NewLine}{excerpt}",
            cancellationToken);

        if (!linked.Success || linked.Data is null)
            return linked;

        _logger.LogInformation(
            "Email from {From} matches open incident {IncidentId} (similarity {Score}); added to it instead of a new incident.",
            from, duplicate.IncidentId, duplicate.Score);

        if (_settings.SendNotifications && reporterId != _settings.SystemUserId)
        {
            var reference = linked.Data.Id.ToString()[..8];
            var link = $"{_frontendSettings.BaseUrl.TrimEnd('/')}/incidents/{linked.Data.Id}";
            await TrySendAsync(
                from,
                $"[Incident #{reference}] Already being handled: {linked.Data.Title}",
                string.Join(Environment.NewLine,
                    "Hello,",
                    "",
                    $"This problem is already known as incident #{reference} and is being handled. Your message was added to it, so you don't need to report it again.",
                    "",
                    $"Follow it here: {link}"),
                cancellationToken);
        }

        return new ApiResponse<IncidentDto>
        {
            Success = true,
            Message = "Added to an existing incident about the same problem.",
            Data = linked.Data
        };
    }

    // Best effort: a mail server problem must never lose the incident that was just created
    private async Task NotifyAsync(IncidentDto incident, string? registeredSender, CancellationToken cancellationToken)
    {
        var link = $"{_frontendSettings.BaseUrl.TrimEnd('/')}/incidents/{incident.Id}";
        var reference = incident.Id.ToString()[..8];

        if (incident.AssignedToUserId is Guid assigneeId)
        {
            var assignee = await _userRepository.GetByIdAsync(assigneeId, cancellationToken);
            if (assignee is not null)
            {
                await TrySendAsync(
                    assignee.Email,
                    $"[Incident #{reference}] New {incident.Priority} {incident.Category} incident assigned to you",
                    string.Join(Environment.NewLine,
                        $"Hello {assignee.FullName},",
                        "",
                        "A new incident reported by email was assigned to you automatically.",
                        "",
                        $"Title: {incident.Title}",
                        $"Category: {incident.Category}",
                        $"Priority: {incident.Priority}",
                        "",
                        $"Open it: {link}"),
                    cancellationToken);
            }
        }

        if (registeredSender is not null)
        {
            var handling = incident.AssignedToUserId is null
                ? "It will be assigned to an engineer shortly."
                : $"It was assigned to the {incident.Category} team.";

            await TrySendAsync(
                registeredSender,
                $"[Incident #{reference}] We received your report: {incident.Title}",
                string.Join(Environment.NewLine,
                    "Hello,",
                    "",
                    $"Your email was registered as incident #{reference} ({incident.Category}, {incident.Priority} priority). {handling}",
                    "",
                    $"Follow it here: {link}"),
                cancellationToken);
        }
    }

    private async Task TrySendAsync(string to, string subject, string body, CancellationToken cancellationToken)
    {
        try
        {
            await _emailSender.SendAsync(to, subject, body, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Could not send the incident notification \"{Subject}\".", subject);
        }
    }

    private async Task<ApiResponse<Guid>> ResolveCreatedByUserIdAsync(string from, CancellationToken cancellationToken)
    {
        var sender = await _userRepository.GetByEmailAsync(from, cancellationToken);
        if (sender is not null && sender.IsActive)
        {
            return new ApiResponse<Guid> { Success = true, Data = sender.Id };
        }

        var systemUser = await _userRepository.GetByIdAsync(_settings.SystemUserId, cancellationToken);
        if (systemUser is null || !systemUser.IsActive)
        {
            _logger.LogError("Email intake system user {SystemUserId} does not exist or is inactive.", _settings.SystemUserId);
            return new ApiResponse<Guid>
            {
                Success = false,
                Message = "Email intake is misconfigured.",
                Errors = new List<string> { "The configured system user for email intake does not exist or is inactive." }
            };
        }

        return new ApiResponse<Guid> { Success = true, Data = systemUser.Id };
    }

    private static string BuildTitle(string subject)
    {
        var title = string.IsNullOrWhiteSpace(subject) ? "(No subject)" : subject;
        return title.Length > TitleMaxLength ? title[..TitleMaxLength] : title;
    }

    private static string BuildDescription(string body, string from, DateTime receivedAtUtc)
    {
        var footer = $"\n\n--- Reported via email from {from} at {receivedAtUtc:u} ---";
        var available = Math.Max(DescriptionMaxLength - footer.Length, 0);
        var trimmedBody = body.Length > available ? body[..available] : body;
        return trimmedBody + footer;
    }

    private static string CollapseWhitespace(string input) =>
        Regex.Replace(input.Trim(), @"\s+", " ");
}
