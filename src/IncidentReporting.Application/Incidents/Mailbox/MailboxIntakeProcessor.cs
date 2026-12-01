using IncidentReporting.Application.AI;
using IncidentReporting.Application.Common.Interfaces.Repositories;
using IncidentReporting.Application.Common.Settings;
using IncidentReporting.Application.Incidents.Dtos;
using IncidentReporting.Application.Incidents.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace IncidentReporting.Application.Incidents.Mailbox;

public sealed record MailboxPollResult(int Fetched, int Created, int Skipped, int Failed);

// One polling pass over the incident mailbox: triage each unread email and open an
// incident (auto-assigned and notified by EmailIncidentService) when it reports a problem.
// Only emails that became incidents are marked as read; the others are left as they were,
// so people reading the mailbox still see them.
public class MailboxIntakeProcessor
{
    private readonly IMailboxClient _mailbox;
    private readonly IAiIncidentAnalyzer _analyzer;
    private readonly IEmailIncidentService _emailIncidentService;
    private readonly IUserRepository _userRepository;
    private readonly MailboxSettings _settings;
    private readonly MailboxIntakeState _state;
    private readonly ILogger<MailboxIntakeProcessor> _logger;

    public MailboxIntakeProcessor(
        MailboxIntakeState state,
        IMailboxClient mailbox,
        IAiIncidentAnalyzer analyzer,
        IEmailIncidentService emailIncidentService,
        IUserRepository userRepository,
        IOptions<MailboxSettings> settings,
        ILogger<MailboxIntakeProcessor> logger)
    {
        _mailbox = mailbox;
        _analyzer = analyzer;
        _emailIncidentService = emailIncidentService;
        _userRepository = userRepository;
        _settings = settings.Value;
        _state = state;
        _logger = logger;
    }

    public async Task<MailboxPollResult> ProcessAsync(DateTime sinceUtc, CancellationToken cancellationToken = default)
    {
        var emails = await _mailbox.FetchUnreadAsync(
            sinceUtc, _settings.MaxMessagesPerPoll, _state.HandledIds, cancellationToken);
        var opened = new List<string>();
        int created = 0, skipped = 0, failed = 0;

        foreach (var email in emails)
        {
            try
            {
                if (await HandleAsync(email, cancellationToken))
                {
                    created++;
                    opened.Add(email.Id);
                }
                else
                {
                    skipped++;
                }

                _state.MarkHandled(email.Id);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Left unread: retried on the next poll (MessageId keeps it from being created twice)
                failed++;
                _logger.LogError(ex, "Could not process email {MessageId} from {From}.", email.MessageId, email.From);
            }
        }

        if (opened.Count > 0)
            await _mailbox.MarkAsReadAsync(opened, cancellationToken);

        return new MailboxPollResult(emails.Count, created, skipped, failed);
    }

    // true when an incident was opened
    private async Task<bool> HandleAsync(InboundEmail email, CancellationToken cancellationToken)
    {
        var from = email.From.Trim().ToLowerInvariant();

        if (email.IsAutomated)
            return Skip(email, "automated message (auto-reply, list or newsletter)");

        // Our notifications carry Auto-Submitted (caught above); replies to them still mention
        // the incident reference and are follow-ups, not new incidents
        if (email.Subject.Contains("[Incident #", StringComparison.OrdinalIgnoreCase))
            return Skip(email, "about an existing incident");

        if (!_settings.AllowUnknownSenders)
        {
            var sender = await _userRepository.GetByEmailAsync(from, cancellationToken);
            if (sender is null || !sender.IsActive)
                return Skip(email, "sender is not a registered, active user");
        }

        var analysis = await _analyzer.AnalyzeIncidentAsync(email.Subject, email.Body, cancellationToken);
        if (!analysis.IsIncident)
            return Skip(email, "not classified as an incident");

        var result = await _emailIncidentService.CreateFromEmailAsync(new EmailIncidentRequest
        {
            From = from,
            Subject = email.Subject,
            Body = email.Body,
            ReceivedAtUtc = email.ReceivedAtUtc,
            MessageId = email.MessageId,
            AiAnalysis = analysis
        }, cancellationToken);

        if (!result.Success || result.Data is null)
            throw new InvalidOperationException($"Email intake refused the message: {result.Message}");

        _logger.LogInformation(
            "Email {MessageId} from {From} opened incident {IncidentId} ({Category}, {Priority}), assigned to {AssigneeId}.",
            email.MessageId, from, result.Data.Id, result.Data.Category, result.Data.Priority, result.Data.AssignedToUserId);
        return true;
    }

    private bool Skip(InboundEmail email, string reason)
    {
        _logger.LogInformation("Email {MessageId} from {From} skipped: {Reason}.", email.MessageId, email.From, reason);
        return false;
    }
}
