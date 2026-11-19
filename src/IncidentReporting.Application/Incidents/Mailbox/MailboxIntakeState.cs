using System.Collections.Concurrent;

namespace IncidentReporting.Application.Incidents.Mailbox;

// Emails already looked at since the API started (singleton). Skipped emails are left
// unread for the people who use the mailbox, so this keeps them from being fetched and
// analyzed again on every poll.
public class MailboxIntakeState
{
    private readonly ConcurrentDictionary<string, byte> _handled = new();

    public IReadOnlySet<string> HandledIds => _handled.Keys.ToHashSet();

    public void MarkHandled(string id) => _handled.TryAdd(id, 0);
}
