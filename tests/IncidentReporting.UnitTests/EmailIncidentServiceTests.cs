using IncidentReporting.Application.Common.Models;
using IncidentReporting.Application.AI;
using IncidentReporting.Application.AI.Dtos;
using IncidentReporting.Application.Common.Interfaces;
using IncidentReporting.Application.Common.Interfaces.Repositories;
using IncidentReporting.Application.Common.Settings;
using IncidentReporting.Application.Incidents.Dtos;
using IncidentReporting.Application.Incidents.Services;
using IncidentReporting.Domain.Entities;
using IncidentReporting.Domain.Enums;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace IncidentReporting.UnitTests;

public class EmailIncidentServiceTests
{
    private class CountingAiIncidentAnalyzer : IAiIncidentAnalyzer
    {
        public int CallCount { get; private set; }

        public Task<AiAnalysisResultDto> AnalyzeIncidentAsync(string title, string description, CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult(new AiAnalysisResultDto
            {
                Summary = "Should not be used for the email intake path.",
                SuggestedCategory = IncidentCategory.Other,
                SuggestedPriority = IncidentPriority.Low
            });
        }
    }

    private class InMemoryIncidentRepository : IIncidentRepository
    {
        private readonly List<Incident> _incidents = new();
        public int AddCount { get; private set; }
        public IReadOnlyList<Incident> Incidents => _incidents;

        public Task<Incident> AddAsync(Incident incident, CancellationToken cancellationToken = default)
        {
            AddCount++;
            _incidents.Add(incident);
            return Task.FromResult(incident);
        }

        public Task<Incident?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_incidents.FirstOrDefault(x => x.Id == id));
        }

        public Task<List<Incident>> GetAllAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_incidents.ToList());
        }

        public Task<(List<Incident> Items, int TotalCount)> GetPagedAsync(GetIncidentsRequest request, CancellationToken cancellationToken = default)
        {
            return Task.FromResult((_incidents.ToList(), _incidents.Count));
        }

        public Task<Incident> UpdateAsync(Incident incident, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(incident);
        }

        public Task<List<IncidentHistory>> GetHistoryByIncidentIdAsync(Guid incidentId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new List<IncidentHistory>());
        }

        public Task<Incident?> GetBySourceMessageIdAsync(string sourceMessageId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_incidents.FirstOrDefault(x => x.SourceMessageId == sourceMessageId));
        }

        public Task<List<Incident>> GetOpenAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new List<Incident>());

        public Task<int> CountCreatedSinceAsync(DateTime sinceUtc, CancellationToken cancellationToken = default) => Task.FromResult(0);

        public Task<int> CountResolvedSinceAsync(DateTime sinceUtc, CancellationToken cancellationToken = default) => Task.FromResult(0);

        public Task<List<Incident>> GetCreatedBetweenAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default) =>
            Task.FromResult(new List<Incident>());

        public Task<List<Incident>> GetResolvedBetweenAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default) =>
            Task.FromResult(new List<Incident>());

        public Task<List<Incident>> GetChildrenAsync(Guid parentIncidentId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new List<Incident>());

        public Task<Dictionary<Guid, int>> GetOpenAssignmentCountsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new Dictionary<Guid, int>());
    }

    private class StubUserRepository : IUserRepository
    {
        public ApplicationUser? SystemUser { get; set; }

        // Registered people besides the system user (senders, Engineers)
        public List<ApplicationUser> People { get; } = new();

        private IEnumerable<ApplicationUser> Everyone => SystemUser is null ? People : People.Prepend(SystemUser);

        public Task<ApplicationUser?> GetByEmailAsync(string email, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(People.FirstOrDefault(u => u.Email == email));
        }

        public Task<ApplicationUser?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Everyone.FirstOrDefault(u => u.Id == id));
        }

        public Task<ApplicationUser> AddAsync(ApplicationUser user, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(user);
        }

        public Task UpdateAsync(ApplicationUser user, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }

        public Task<List<ApplicationUser>> GetAllAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Everyone.ToList());
        }

        public Task<bool> AnyWithRoleAsync(UserRole role, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(SystemUser is not null && SystemUser.Role == role);
        }

        public Task SetSpecialtiesAsync(Guid userId, IReadOnlyCollection<IncidentCategory> categories, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private class CapturingEmailSender : IEmailSender
    {
        public List<(string To, string Subject, string Body)> Sent { get; } = new();

        public Task SendAsync(string toEmail, string subject, string body, CancellationToken cancellationToken = default)
        {
            Sent.Add((toEmail, subject, body));
            return Task.CompletedTask;
        }
    }

    private class StubCurrentUserService : ICurrentUserService
    {
        public Guid UserId => Guid.NewGuid();
        public string Email => "manual@test.com";
        public UserRole Role => UserRole.Reporter;
        public bool IsAuthenticated => true;
    }

    private class NoOpN8nService : IN8nService
    {
        public Task NotifyIncidentCreatedAsync(IncidentDto incident, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task NotifyIncidentAssignedAsync(IncidentDto incident, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task NotifyIncidentStatusChangedAsync(IncidentDto incident, IncidentStatus oldStatus, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class FixedDuplicateFinder : IncidentReporting.Application.Knowledge.IKnowledgeSearchService
    {
        public Guid? DuplicateOf { get; set; }

        public Task<List<IncidentReporting.Application.Knowledge.Dtos.KnowledgeResultDto>> SearchAsync(string query, int maxResults, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<ApiResponse<List<IncidentReporting.Application.Knowledge.Dtos.KnowledgeResultDto>>> GetSimilarIncidentsAsync(Guid incidentId, int maxResults, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<IncidentReporting.Application.Knowledge.Dtos.DuplicateMatch?> FindOpenDuplicateAsync(string title, string description, TimeSpan window, CancellationToken cancellationToken = default) =>
            Task.FromResult(DuplicateOf is Guid id ? new IncidentReporting.Application.Knowledge.Dtos.DuplicateMatch(id, "VPN", 0.9) : null);
        public Task<ApiResponse<IncidentReporting.Application.Knowledge.Dtos.ResolutionSuggestionDto>> GetSuggestionAsync(Guid incidentId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<ApiResponse<bool>> RecordSuggestionFeedbackAsync(Guid incidentId, IncidentReporting.Application.Knowledge.Dtos.SuggestionFeedbackRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private static (EmailIncidentService Service, CountingAiIncidentAnalyzer Analyzer, InMemoryIncidentRepository Repository) CreateService(
        IEnumerable<ApplicationUser>? people = null,
        CapturingEmailSender? emailSender = null,
        FixedDuplicateFinder? duplicates = null)
    {
        var systemUserId = Guid.NewGuid();
        var analyzer = new CountingAiIncidentAnalyzer();
        var repository = new InMemoryIncidentRepository();
        var users = new StubUserRepository
        {
            SystemUser = new ApplicationUser { Id = systemUserId, Email = "system@intake.local", FullName = "System", IsActive = true }
        };
        users.People.AddRange(people ?? Enumerable.Empty<ApplicationUser>());
        var incidentService = new IncidentService(repository, new StubCurrentUserService(), analyzer, new NoOpN8nService(), users);
        var settings = Options.Create(new EmailIntakeSettings
        {
            IsEnabled = true,
            ApiKey = "test-key",
            SystemUserId = systemUserId,
            DefaultCategory = IncidentCategory.Other,
            DefaultPriority = IncidentPriority.Medium
        });

        var service = new EmailIncidentService(
            incidentService, repository, users, settings,
            emailSender ?? new CapturingEmailSender(),
            Options.Create(new FrontendSettings { BaseUrl = "https://app.example.test" }),
            NullLogger<EmailIncidentService>.Instance,
            duplicates);
        return (service, analyzer, repository);
    }

    private static EmailIncidentRequest ValidRequest(string messageId = "msg-1") => new()
    {
        From = "reporter@example.com",
        Subject = "Production database unavailable",
        Body = "All users cannot access the application.",
        ReceivedAtUtc = DateTime.UtcNow,
        MessageId = messageId,
        AiAnalysis = new AiAnalysisResultDto
        {
            IsIncident = true,
            Summary = "Production database outage affecting all users.",
            SuggestedCategory = IncidentCategory.Database,
            SuggestedPriority = IncidentPriority.Critical,
            SuggestedResolution = "Check database availability and service logs.",
            ConfidenceScore = 0.96,
            Sentiment = "Negative",
            KeyPhrases = new List<string> { "database unavailable", "all users affected" }
        }
    };

    [Fact]
    public async Task CreateFromEmailAsync_WithPrecomputedAnalysis_SkipsAnalyzerAndUsesSuppliedClassification()
    {
        var (service, analyzer, repository) = CreateService();

        var response = await service.CreateFromEmailAsync(ValidRequest());

        Assert.True(response.Success);
        Assert.Equal(0, analyzer.CallCount);
        Assert.Equal(1, repository.AddCount);
        Assert.Equal(IncidentCategory.Database, response.Data!.Category);
        Assert.Equal(IncidentPriority.Critical, response.Data.Priority);
        Assert.Equal(0.96, response.Data.AiConfidenceScore);
        Assert.Equal("Check database availability and service logs.", response.Data.AiSuggestedResolution);
        Assert.Equal(IncidentSource.Email, response.Data.Source);
    }

    [Fact]
    public async Task CreateFromEmailAsync_AboutAnOpenIncident_AddsTheReportToItInsteadOfCreatingAnother()
    {
        var reporter = new ApplicationUser { Id = Guid.NewGuid(), Email = "reporter@example.com", FullName = "Rita", IsActive = true, Role = UserRole.Reporter };
        var sender = new CapturingEmailSender();
        var duplicates = new FixedDuplicateFinder();
        var (service, _, repository) = CreateService(new[] { reporter }, sender, duplicates);
        var first = await service.CreateFromEmailAsync(ValidRequest("first"));
        sender.Sent.Clear();
        duplicates.DuplicateOf = first.Data!.Id;

        var second = await service.CreateFromEmailAsync(ValidRequest("second"));

        Assert.True(second.Success);
        Assert.Equal(first.Data.Id, second.Data!.Id);
        Assert.Equal(1, repository.AddCount);
        var comment = Assert.Single(second.Data.Comments);
        Assert.Equal(reporter.Id, comment.AuthorUserId);
        Assert.StartsWith("Also reported by email from reporter@example.com", comment.Message);
        var ack = Assert.Single(sender.Sent);
        Assert.Equal("reporter@example.com", ack.To);
        Assert.Contains("Already being handled", ack.Subject);
    }

    [Fact]
    public async Task CreateFromEmailAsync_WhenIsIncidentFalse_CreatesNothingAndDoesNotCallAnalyzer()
    {
        var (service, analyzer, repository) = CreateService();
        var request = ValidRequest();
        request.AiAnalysis.IsIncident = false;

        var response = await service.CreateFromEmailAsync(request);

        Assert.False(response.Success);
        Assert.Equal(0, analyzer.CallCount);
        Assert.Equal(0, repository.AddCount);
    }

    [Fact]
    public async Task CreateFromEmailAsync_WithDuplicateMessageId_ReturnsExistingIncidentAndCreatesNothingNew()
    {
        var (service, analyzer, repository) = CreateService();

        var first = await service.CreateFromEmailAsync(ValidRequest("dup-1"));
        Assert.True(first.Success);
        Assert.Equal(1, repository.AddCount);

        var second = await service.CreateFromEmailAsync(ValidRequest("dup-1"));

        Assert.True(second.Success);
        Assert.Equal(first.Data!.Id, second.Data!.Id);
        Assert.Equal(1, repository.AddCount);
        Assert.Equal(0, analyzer.CallCount);
    }

    private static ApplicationUser Engineer(string name, params IncidentCategory[] specialties)
    {
        var id = Guid.NewGuid();
        return new ApplicationUser
        {
            Id = id,
            FullName = name,
            Email = $"{name.Replace(' ', '.').ToLowerInvariant()}@example.com",
            Role = UserRole.Engineer,
            IsActive = true,
            Specialties = specialties.Select(c => new EngineerSpecialty { UserId = id, Category = c }).ToList()
        };
    }

    [Fact]
    public async Task CreateFromEmailAsync_AutoAssignsTheMatchingSpecialist_AndNotifies()
    {
        var dbExpert = Engineer("Dana Database", IncidentCategory.Database);
        var netExpert = Engineer("Nick Network", IncidentCategory.Network);
        var reporter = new ApplicationUser { Id = Guid.NewGuid(), FullName = "Rita", Email = "reporter@example.com", Role = UserRole.Reporter, IsActive = true };
        var mail = new CapturingEmailSender();
        var (service, _, repository) = CreateService(new[] { dbExpert, netExpert, reporter }, mail);

        var response = await service.CreateFromEmailAsync(ValidRequest());

        Assert.True(response.Success);
        Assert.Equal(dbExpert.Id, response.Data!.AssignedToUserId);
        Assert.Equal(IncidentStatus.Assigned, response.Data.Status);

        var history = repository.Incidents.Single().Histories.Single(h => h.Action == IncidentHistoryAction.Assigned);
        Assert.Null(history.ChangedByUserId);
        Assert.Contains("Auto-assigned to Dana Database", history.Description);

        Assert.Contains(mail.Sent, m => m.To == dbExpert.Email && m.Subject.Contains("assigned to you"));
        Assert.Contains(mail.Sent, m => m.To == "reporter@example.com" && m.Subject.Contains("We received your report"));
        Assert.Contains(mail.Sent, m => m.Body.Contains("https://app.example.test/incidents/"));
    }

    [Fact]
    public async Task CreateFromEmailAsync_DoesNotAcknowledgeUnknownSenders()
    {
        var mail = new CapturingEmailSender();
        var (service, _, _) = CreateService(new[] { Engineer("Eve Engineer") }, mail);

        var response = await service.CreateFromEmailAsync(ValidRequest());

        Assert.True(response.Success);
        // The Engineer is told, but nothing goes back to an address that has no account
        Assert.DoesNotContain(mail.Sent, m => m.To == "reporter@example.com");
        Assert.Single(mail.Sent);
    }

    [Fact]
    public async Task CreateFromEmailAsync_WithoutEngineers_LeavesTheIncidentUnassigned()
    {
        var (service, _, _) = CreateService();

        var response = await service.CreateFromEmailAsync(ValidRequest());

        Assert.True(response.Success);
        Assert.Null(response.Data!.AssignedToUserId);
        Assert.Equal(IncidentStatus.New, response.Data.Status);
    }
}
