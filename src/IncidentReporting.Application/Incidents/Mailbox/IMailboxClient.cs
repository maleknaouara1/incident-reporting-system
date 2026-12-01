namespace IncidentReporting.Application.Incidents.Mailbox;

public sealed record InboundEmail(
    string Id,
    string From,
    string Subject,
    string Body,
    DateTime ReceivedAtUtc,
    string MessageId,
    // Auto-replies, mailing lists, newsletters...
    bool IsAutomated);

// Reads the incident mailbox (IMAP in production)
public interface IMailboxClient
{
    // Unread messages received since `sinceUtc`, oldest first, leaving out `excludeIds`
    Task<IReadOnlyList<InboundEmail>> FetchUnreadAsync(
        DateTime sinceUtc,
        int maxMessages,
        IReadOnlySet<string> excludeIds,
        CancellationToken cancellationToken = default);

    // Marks messages as read so they are not processed again
    Task MarkAsReadAsync(
        IReadOnlyCollection<string> ids,
        CancellationToken cancellationToken = default);
}
