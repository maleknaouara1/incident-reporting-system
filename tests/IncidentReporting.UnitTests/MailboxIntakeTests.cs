using IncidentReporting.Application.AI;
using IncidentReporting.Application.AI.Dtos;
using IncidentReporting.Application.Common.Interfaces.Repositories;
using IncidentReporting.Application.Common.Models;
using IncidentReporting.Application.Common.Settings;
using IncidentReporting.Application.Incidents.Dtos;
using IncidentReporting.Application.Incidents.Mailbox;
using IncidentReporting.Application.Incidents.Services;
using IncidentReporting.Domain.Entities;
using IncidentReporting.Domain.Enums;
using IncidentReporting.Infrastructure.AI;
using IncidentReporting.Infrastructure.Email;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MimeKit;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace IncidentReporting.UnitTests;

public class MailboxIntakeTests
{
    private const string MailboxAddress = "incidents@company.test";

    private class FakeMailbox : IMailboxClient
    {
        public List<InboundEmail> Unread { get; } = new();
        public List<string> MarkedRead { get; } = new();

        public int FetchCount { get; private set; }

        public Task<IReadOnlyList<InboundEmail>> FetchUnreadAsync(DateTime sinceUtc, int maxMessages, IReadOnlySet<string> excludeIds, CancellationToken cancellationToken = default)
        {
            FetchCount++;
            return Task.FromResult<IReadOnlyList<InboundEmail>>(Unread.Where(e => !excludeIds.Contains(e.Id)).Take(maxMessages).ToList());
        }

        public Task MarkAsReadAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken = default)
        {
            MarkedRead.AddRange(ids);
            return Task.CompletedTask;
        }
    }

    private class RecordingEmailIncidentService : IEmailIncidentService
    {
        public List<EmailIncidentRequest> Requests { get; } = new();
        public bool Fail { get; set; }

        public Task<ApiResponse<IncidentDto>> CreateFromEmailAsync(EmailIncidentRequest request, CancellationToken cancellationToken = default)
        {
            if (Fail) throw new InvalidOperationException("database unavailable");
            Requests.Add(request);
            return Task.FromResult(new ApiResponse<IncidentDto>
            {
                Success = true,
                Data = new IncidentDto
                {
                    Id = Guid.NewGuid(),
                    Category = request.AiAnalysis.SuggestedCategory,
                    Priority = request.AiAnalysis.SuggestedPriority
                }
            });
        }
    }

    private class Users : IUserRepository
    {
        public List<ApplicationUser> All { get; } = new();

        public Task<ApplicationUser?> GetByEmailAsync(string email, CancellationToken cancellationToken = default) =>
            Task.FromResult(All.FirstOrDefault(u => u.Email == email));
        public Task<ApplicationUser?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(All.FirstOrDefault(u => u.Id == id));
        public Task<ApplicationUser> AddAsync(ApplicationUser user, CancellationToken cancellationToken = default) => Task.FromResult(user);
        public Task UpdateAsync(ApplicationUser user, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<List<ApplicationUser>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult(All.ToList());
        public Task<bool> AnyWithRoleAsync(UserRole role, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task SetSpecialtiesAsync(Guid userId, IReadOnlyCollection<IncidentCategory> categories, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private static InboundEmail Email(string id, string from, string subject, string body, bool automated = false) =>
        new(id, from, subject, body, DateTime.UtcNow, $"<{id}@mail.test>", automated);

    private static (MailboxIntakeProcessor Processor, FakeMailbox Mailbox, RecordingEmailIncidentService Intake) Create(
        bool allowUnknownSenders = false, params string[] registeredSenders)
    {
        var mailbox = new FakeMailbox();
        var intake = new RecordingEmailIncidentService();
        var users = new Users();
        users.All.AddRange(registeredSenders.Select(email => new ApplicationUser
        {
            Id = Guid.NewGuid(), Email = email, FullName = email, Role = UserRole.Reporter, IsActive = true
        }));

        var processor = new MailboxIntakeProcessor(
            new MailboxIntakeState(),
            mailbox,
            new RuleBasedIncidentAnalyzer(),
            intake,
            users,
            Options.Create(new MailboxSettings { Username = MailboxAddress, MaxMessagesPerPoll = 20, AllowUnknownSenders = allowUnknownSenders }),
            NullLogger<MailboxIntakeProcessor>.Instance);

        return (processor, mailbox, intake);
    }

    [Fact]
    public async Task OpensAnIncidentForAnIncidentEmailFromARegisteredUser()
    {
        var (processor, mailbox, intake) = Create(registeredSenders: "rita@company.test");
        mailbox.Unread.Add(Email("1", "Rita@Company.test", "VPN en panne", "Le VPN ne fonctionne plus depuis ce matin."));

        var result = await processor.ProcessAsync(DateTime.UtcNow.AddHours(-1));

        Assert.Equal(new MailboxPollResult(1, 1, 0, 0), result);
        var request = Assert.Single(intake.Requests);
        Assert.Equal("rita@company.test", request.From);
        Assert.Equal(IncidentCategory.Network, request.AiAnalysis.SuggestedCategory);
        Assert.Equal(new[] { "1" }, mailbox.MarkedRead);
    }

    [Fact]
    public async Task SkipsAutomatedSelfSentUnknownAndNonIncidentEmails_AndLeavesThemUnread()
    {
        var (processor, mailbox, intake) = Create(registeredSenders: "rita@company.test");
        mailbox.Unread.AddRange(new[]
        {
            Email("1", "rita@company.test", "Out of office", "Server down? I'm away.", automated: true),
            Email("2", "rita@company.test", "RE: [Incident #1a2b3c4d] We received your report", "Server still down?"),
            Email("3", "stranger@spam.test", "Urgent: server down", "Click here, server down!"),
            Email("4", "rita@company.test", "Merci", "Merci pour votre aide, tout est parfait.")
        });

        var result = await processor.ProcessAsync(DateTime.UtcNow.AddHours(-1));

        Assert.Equal(new MailboxPollResult(4, 0, 4, 0), result);
        Assert.Empty(intake.Requests);
        // People reading the mailbox still see these as unread
        Assert.Empty(mailbox.MarkedRead);

        // ...and they are not fetched or analyzed again on the next poll
        var second = await processor.ProcessAsync(DateTime.UtcNow.AddHours(-1));
        Assert.Equal(new MailboxPollResult(0, 0, 0, 0), second);
    }

    [Fact]
    public async Task RetriesAFailedEmailOnTheNextPoll()
    {
        var (processor, mailbox, intake) = Create(registeredSenders: "rita@company.test");
        intake.Fail = true;
        mailbox.Unread.Add(Email("1", "rita@company.test", "Réseau en panne", "Le réseau est en panne."));
        await processor.ProcessAsync(DateTime.UtcNow.AddHours(-1));

        intake.Fail = false;
        var second = await processor.ProcessAsync(DateTime.UtcNow.AddHours(-1));

        Assert.Equal(new MailboxPollResult(1, 1, 0, 0), second);
        Assert.Equal(new[] { "1" }, mailbox.MarkedRead);
    }

    [Fact]
    public async Task AcceptsUnknownSendersWhenAllowed()
    {
        var (processor, mailbox, intake) = Create(allowUnknownSenders: true);
        mailbox.Unread.Add(Email("1", "new.person@company.test", "Imprimante en panne", "L'imprimante du 2e étage est hors service."));

        await processor.ProcessAsync(DateTime.UtcNow.AddHours(-1));

        Assert.Single(intake.Requests);
    }

    [Fact]
    public async Task LeavesFailedEmailsUnreadSoTheyAreRetried()
    {
        var (processor, mailbox, intake) = Create(registeredSenders: "rita@company.test");
        intake.Fail = true;
        mailbox.Unread.Add(Email("1", "rita@company.test", "Base de données en panne", "Erreur SQL sur la base de données."));

        var result = await processor.ProcessAsync(DateTime.UtcNow.AddHours(-1));

        Assert.Equal(new MailboxPollResult(1, 0, 0, 1), result);
        Assert.Empty(mailbox.MarkedRead);
    }

    [Fact]
    public void ConvertsAMimeMessage_FallingBackToHtmlAndDetectingAutoReplies()
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("Rita", "rita@company.test"));
        message.Subject = "Site inaccessible";
        message.MessageId = "abc@mail.test";
        message.Date = new DateTimeOffset(2026, 11, 11, 9, 30, 0, TimeSpan.FromHours(1));
        message.Body = new TextPart("html") { Text = "<p>Le site est <b>inaccessible</b> &amp; lent.</p><script>x()</script>" };

        var email = ImapMailboxClient.ToInboundEmail(message, "42");

        Assert.Equal("42", email.Id);
        Assert.Equal("rita@company.test", email.From);
        Assert.Equal("abc@mail.test", email.MessageId);
        Assert.Equal(new DateTime(2026, 11, 11, 8, 30, 0, DateTimeKind.Utc), email.ReceivedAtUtc);
        Assert.Equal("Le site est inaccessible & lent.", email.Body);
        Assert.DoesNotContain("x()", email.Body);
        Assert.False(email.IsAutomated);

        message.Headers.Add(HeaderId.AutoSubmitted, "auto-replied");
        Assert.True(ImapMailboxClient.ToInboundEmail(message, "42").IsAutomated);
    }

    [Fact]
    public void UsesTheImapUidWhenTheMessageIdIsMissing()
    {
        var message = new MimeMessage { Subject = "Test", Body = new TextPart("plain") { Text = "hello" } };
        message.From.Add(new MailboxAddress("", "a@b.test"));
        // MimeKit generates one by default; simulate a message without it
        message.Headers.Remove(HeaderId.MessageId);

        Assert.Equal("imap-uid-7", ImapMailboxClient.ToInboundEmail(message, "7").MessageId);
    }

    [Fact]
    public async Task AcceptsIncidentsSentFromTheMailboxAddressItself()
    {
        // The mailbox owner can report an incident too; our own notifications are recognised by
        // their Auto-Submitted header instead
        var (processor, mailbox, intake) = Create(registeredSenders: MailboxAddress);
        mailbox.Unread.Add(Email("1", MailboxAddress, "VPN en panne", "Le VPN ne fonctionne plus."));

        await processor.ProcessAsync(DateTime.UtcNow.AddHours(-1));

        Assert.Single(intake.Requests);
    }
}
