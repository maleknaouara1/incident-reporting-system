using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using IncidentReporting.Application.Common.Settings;
using IncidentReporting.Application.Incidents.Mailbox;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace IncidentReporting.Infrastructure.Email;

public class ImapMailboxClient : IMailboxClient
{
    private readonly MailboxSettings _settings;

    public ImapMailboxClient(IOptions<MailboxSettings> settings)
    {
        _settings = settings.Value;
    }

    public async Task<IReadOnlyList<InboundEmail>> FetchUnreadAsync(
        DateTime sinceUtc,
        int maxMessages,
        IReadOnlySet<string> excludeIds,
        CancellationToken cancellationToken = default)
    {
        using var client = await ConnectAsync(cancellationToken);
        var folder = await client.GetFolderAsync(_settings.Folder, cancellationToken);
        // Read-only (EXAMINE): downloading a message does not mark it as read
        await folder.OpenAsync(FolderAccess.ReadOnly, cancellationToken);

        // IMAP dates have day precision: search by day, then filter exactly below
        var uids = await folder.SearchAsync(
            SearchQuery.NotSeen.And(SearchQuery.DeliveredAfter(sinceUtc.Date.AddDays(-1))),
            cancellationToken);

        var emails = new List<InboundEmail>();
        foreach (var uid in uids.OrderBy(u => u.Id))
        {
            if (emails.Count >= maxMessages)
                break;

            if (excludeIds.Contains(uid.Id.ToString()))
                continue;

            var message = await folder.GetMessageAsync(uid, cancellationToken);
            if (message.Date.UtcDateTime < sinceUtc)
                continue;

            emails.Add(ToInboundEmail(message, uid.Id.ToString()));
        }

        await client.DisconnectAsync(true, cancellationToken);
        return emails;
    }

    public async Task MarkAsReadAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken = default)
    {
        if (ids.Count == 0)
            return;

        using var client = await ConnectAsync(cancellationToken);
        var folder = await client.GetFolderAsync(_settings.Folder, cancellationToken);
        await folder.OpenAsync(FolderAccess.ReadWrite, cancellationToken);

        var uids = ids.Select(id => new UniqueId(uint.Parse(id))).ToList();
        await folder.AddFlagsAsync(uids, MessageFlags.Seen, true, cancellationToken);

        await client.DisconnectAsync(true, cancellationToken);
    }

    private async Task<ImapClient> ConnectAsync(CancellationToken cancellationToken)
    {
        var client = new ImapClient();
        try
        {
            var security = _settings.UseSsl ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTlsWhenAvailable;
            var socket = await OpenSocketAsync(cancellationToken);
            await client.ConnectAsync(socket, _settings.Host, _settings.Port, security, cancellationToken);
            await client.AuthenticateAsync(_settings.Username, _settings.Password, cancellationToken);
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    // Tries IPv4 addresses first, then the others: on networks without IPv6 routing an AAAA
    // answer otherwise fails with "network unreachable"
    private async Task<Socket> OpenSocketAsync(CancellationToken cancellationToken)
    {
        var addresses = (await Dns.GetHostAddressesAsync(_settings.Host, cancellationToken))
            .OrderBy(address => address.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
            .ToList();

        SocketException? lastError = null;
        foreach (var address in addresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(address, _settings.Port, cancellationToken);
                return socket;
            }
            catch (SocketException ex)
            {
                socket.Dispose();
                lastError = ex;
            }
        }

        throw lastError ?? new SocketException((int)SocketError.HostNotFound);
    }

    public static InboundEmail ToInboundEmail(MimeMessage message, string id)
    {
        var from = message.From.Mailboxes.FirstOrDefault()?.Address ?? string.Empty;
        var body = message.TextBody;

        if (string.IsNullOrWhiteSpace(body) && !string.IsNullOrWhiteSpace(message.HtmlBody))
            body = HtmlToText(message.HtmlBody);

        return new InboundEmail(
            Id: id,
            From: from,
            Subject: message.Subject ?? string.Empty,
            Body: (body ?? string.Empty).Trim(),
            ReceivedAtUtc: message.Date.UtcDateTime,
            // Some messages lack a Message-ID; the IMAP UID is unique within the mailbox
            MessageId: string.IsNullOrWhiteSpace(message.MessageId) ? $"imap-uid-{id}" : message.MessageId,
            IsAutomated: IsAutomated(message));
    }

    // RFC 3834 auto-replies, bulk/list mail and newsletters never become incidents
    private static bool IsAutomated(MimeMessage message)
    {
        var headers = message.Headers;

        var autoSubmitted = headers[HeaderId.AutoSubmitted];
        if (!string.IsNullOrEmpty(autoSubmitted) && !autoSubmitted.Trim().Equals("no", StringComparison.OrdinalIgnoreCase))
            return true;

        var precedence = headers[HeaderId.Precedence]?.Trim().ToLowerInvariant();
        if (precedence is "bulk" or "list" or "junk" or "auto_reply")
            return true;

        return headers.Contains(HeaderId.ListId)
            || headers.Contains(HeaderId.ListUnsubscribe)
            || headers.Contains("X-Autoreply")
            || headers.Contains("X-Autorespond");
    }

    private static string HtmlToText(string html)
    {
        var withoutBlocks = Regex.Replace(html, @"<(script|style)[^>]*>.*?</\1>", " ", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        var withBreaks = Regex.Replace(withoutBlocks, @"<(br|/p|/div|/li)[^>]*>", "\n", RegexOptions.IgnoreCase);
        var text = Regex.Replace(withBreaks, "<[^>]+>", " ");
        return WebUtility.HtmlDecode(Regex.Replace(text, @"[ \t]+", " "));
    }
}
