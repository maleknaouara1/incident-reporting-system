namespace IncidentReporting.Application.Common.Settings;

// A mailbox the API reads over IMAP to turn incident emails into incidents
public class MailboxSettings
{
    public const string SectionName = "Mailbox";

    public bool Enabled { get; set; }

    public string Host { get; set; } = "imap.gmail.com";

    public int Port { get; set; } = 993;

    public bool UseSsl { get; set; } = true;

    // Also the mailbox's own address: messages sent from it are ignored (no loops with notifications)
    public string Username { get; set; } = string.Empty;

    public string Password { get; set; } = string.Empty;

    public string Folder { get; set; } = "INBOX";

    public int PollIntervalSeconds { get; set; } = 60;

    public int MaxMessagesPerPoll { get; set; } = 20;

    // Unread mail older than this (at start-up) is left alone
    public int LookbackHours { get; set; } = 24;

    // false: only emails from registered, active users can open incidents (no spam incidents)
    public bool AllowUnknownSenders { get; set; }
}
