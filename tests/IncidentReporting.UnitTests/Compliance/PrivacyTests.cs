using System.Text.Json;
using IncidentReporting.Application.Common.Interfaces;
using IncidentReporting.Application.Common.Settings;
using IncidentReporting.Application.Knowledge;
using IncidentReporting.Domain;
using IncidentReporting.Domain.Entities;
using IncidentReporting.Domain.Enums;
using IncidentReporting.Infrastructure.Data;
using IncidentReporting.Infrastructure.Privacy;
using IncidentReporting.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace IncidentReporting.UnitTests.Compliance;

// Runs on a real relational database (SQLite in memory): queries, cascades and transactions included
public sealed class PrivacyTests : IDisposable
{
    private sealed class Storage : IAttachmentStorage
    {
        public List<string> Deleted { get; } = new();
        public Task<string> SaveAsync(Stream content, string suggestedFileName, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<Stream> OpenReadAsync(string storagePath, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task DeleteAsync(string storagePath, CancellationToken cancellationToken = default) { Deleted.Add(storagePath); return Task.CompletedTask; }
    }

    private sealed class IndexQueue : IKnowledgeIndexQueue
    {
        public List<Guid> Incidents { get; } = new();
        public void EnqueueIncident(Guid incidentId) => Incidents.Add(incidentId);
        public void EnqueueArticle(Guid articleId) { }
    }

    private sealed class Notifier : IIncidentChangeNotifier
    {
        public List<IncidentChange> Changes { get; } = new();
        public bool Fails { get; set; }
        public Task IncidentsChangedAsync(IReadOnlyCollection<IncidentChange> changes, CancellationToken cancellationToken = default)
        {
            if (Fails) throw new InvalidOperationException("hub down");
            Changes.AddRange(changes);
            return Task.CompletedTask;
        }
    }

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly Storage _storage = new();
    private readonly IndexQueue _index = new();
    private readonly Notifier _notifier = new();

    private readonly ApplicationUser _rita = new() { Id = Guid.NewGuid(), FullName = "Rita Martin", Email = "rita@corp.test", PasswordHash = "x", Role = UserRole.Reporter };
    private readonly ApplicationUser _admin = new() { Id = Guid.NewGuid(), FullName = "Ada Admin", Email = "ada@corp.test", PasswordHash = "x", Role = UserRole.Admin };

    public PrivacyTests()
    {
        _connection.Open();
        using var db = Db();
        db.Database.EnsureCreated();
        db.Users.AddRange(_rita, _admin);
        db.SaveChanges();
    }

    public void Dispose() => _connection.Dispose();

    private AppDbContext Db() => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection)
        .AddInterceptors(new IncidentChangeInterceptor(_notifier, NullLogger<IncidentChangeInterceptor>.Instance)).Options);

    private PrivacyService Service(AppDbContext db, int months = 0) =>
        new(db, _storage, _index, Options.Create(new PrivacySettings { RetentionMonths = months }), NullLogger<PrivacyService>.Instance);

    private Incident Add(Guid reporter, string description, IncidentStatus status = IncidentStatus.New, int finishedMonthsAgo = 0)
    {
        var finished = DateTime.UtcNow.AddMonths(-finishedMonthsAgo);
        var incident = new Incident
        {
            Id = Guid.NewGuid(), Title = "Printer", Description = description, Status = status, CreatedByUserId = reporter,
            Priority = IncidentPriority.Low, Category = IncidentCategory.Other, CreatedAtUtc = finished.AddDays(-1),
            ResolvedAtUtc = status >= IncidentStatus.Resolved ? finished : null,
            ClosedAtUtc = status == IncidentStatus.Closed ? finished : null
        };
        using var db = Db();
        db.Incidents.Add(incident);
        db.SaveChangesAsync().GetAwaiter().GetResult();
        return incident;
    }

    private Incident Load(Guid id)
    {
        using var db = Db();
        return db.Incidents.Include(i => i.Comments).Include(i => i.Attachments).Include(i => i.Histories).Single(i => i.Id == id);
    }

    [Fact]
    public async Task ExportHoldsWhatThePersonGave_ButNoSecretAndNoOneElsesData()
    {
        Add(_rita.Id, "My screen is black");
        Add(_admin.Id, "Someone else's problem");

        using var db = Db();
        var json = JsonSerializer.Serialize(await Service(db).ExportAsync(_rita.Id));

        Assert.Contains("rita@corp.test", json);
        Assert.Contains("My screen is black", json);
        Assert.DoesNotContain("Someone else", json);
        Assert.DoesNotContain("PasswordHash", json);
        Assert.Null(await Service(db).ExportAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task ErasureRemovesThePersonEverywhere_WithoutTouchingOtherPeoplesData()
    {
        var own = Add(_rita.Id, "Call Rita Martin on 06 12 34 56 78");
        var other = Add(_admin.Id, "Rita Martin saw it too, contact bob@corp.test");
        var unrelated = Add(_admin.Id, "Contact bob@corp.test");
        using (var db = Db())
        {
            db.IncidentAttachments.Add(new IncidentAttachment { Id = Guid.NewGuid(), IncidentId = own.Id, FileName = "me.png", ContentType = "image/png", StoragePath = "rita.png", UploadedByUserId = _rita.Id });
            db.IncidentAttachments.Add(new IncidentAttachment { Id = Guid.NewGuid(), IncidentId = own.Id, FileName = "log.txt", ContentType = "text/plain", StoragePath = "admin.txt", UploadedByUserId = _admin.Id });
            db.RefreshTokens.Add(new RefreshToken { Id = Guid.NewGuid(), UserId = _rita.Id, TokenHash = "h", ExpiresAtUtc = DateTime.UtcNow.AddDays(1) });
            await db.SaveChangesAsync();
        }

        using (var db = Db())
            Assert.True((await Service(db).EraseAsync(_rita.Id, " RITA@corp.test ", _admin.Id)).Success);

        Assert.Equal("Call [name] on [phone]", Load(own.Id).Description);
        Assert.Equal("admin.txt", Assert.Single(Load(own.Id).Attachments).StoragePath);
        Assert.Equal(new[] { "rita.png" }, _storage.Deleted);
        Assert.Equal("[name] saw it too, contact bob@corp.test", Load(other.Id).Description);
        Assert.Equal("Contact bob@corp.test", Load(unrelated.Id).Description);
        using var check = Db();
        var user = check.Users.Single(u => u.Id == _rita.Id);
        Assert.Equal(("Former user", false), (user.FullName, user.IsActive));
        Assert.DoesNotContain("rita", user.Email);
        Assert.Empty(check.RefreshTokens);
    }

    [Fact]
    public async Task ErasureNeedsTheRightEmail_AndNeverOneself()
    {
        using var db = Db();
        Assert.False((await Service(db).EraseAsync(_rita.Id, "bob@corp.test", _admin.Id)).Success);
        Assert.False((await Service(db).EraseAsync(_admin.Id, _admin.Email, _admin.Id)).Success);
        Assert.False((await Service(db).EraseAsync(Guid.NewGuid(), "x", _admin.Id)).Success);
        Assert.Equal("Rita Martin", db.Users.Single(u => u.Id == _rita.Id).FullName);
    }

    [Fact]
    public async Task RetentionIsOffByDefault_AndThePreviewChangesNothing()
    {
        var old = Add(_rita.Id, "rita@corp.test", IncidentStatus.Closed, 30);
        using var db = Db();

        Assert.Equal(0, (await Service(db).ApplyRetentionAsync()).Incidents);
        Assert.Equal(0, (await Service(db).PreviewRetentionAsync()).Incidents);
        Assert.Equal(1, (await Service(db).PreviewRetentionAsync(24)).Incidents);
        Assert.Equal("rita@corp.test", Load(old.Id).Description);
    }

    [Fact]
    public async Task RetentionMasksOnlyOldFinishedIncidents_Once()
    {
        var closed = Add(_rita.Id, "Rita Martin rita@corp.test", IncidentStatus.Closed, 30);
        var resolved = Add(_rita.Id, "rita@corp.test", IncidentStatus.Resolved, 30);
        var recent = Add(_rita.Id, "rita@corp.test", IncidentStatus.Closed, 3);
        var open = Add(_rita.Id, "rita@corp.test", IncidentStatus.InProgress, 30);
        var regulated = Add(_rita.Id, "rita@corp.test", IncidentStatus.Closed, 30);
        using (var db = Db())
        {
            db.RegulatoryCases.Add(new RegulatoryCase { Id = Guid.NewGuid(), IncidentId = regulated.Id, Reason = "x" });
            db.IncidentAttachments.Add(new IncidentAttachment { Id = Guid.NewGuid(), IncidentId = closed.Id, FileName = "a", ContentType = "b", StoragePath = "old.png", UploadedByUserId = _rita.Id });
            await db.SaveChangesAsync();
        }

        using (var db = Db())
        {
            var report = await Service(db, 24).ApplyRetentionAsync();
            Assert.Equal((2, 1), (report.Incidents, report.Files));
        }
        using (var db = Db())
            Assert.Equal(0, (await Service(db, 24).ApplyRetentionAsync()).Incidents);

        var masked = Load(closed.Id);
        Assert.Equal("[name] [email]", masked.Description);
        Assert.Equal(WellKnownUsers.Former, masked.CreatedByUserId);
        Assert.Empty(masked.Attachments);
        Assert.NotNull(masked.AnonymizedAtUtc);
        Assert.Equal(new[] { "old.png" }, _storage.Deleted);
        Assert.NotNull(Load(resolved.Id).AnonymizedAtUtc);
        foreach (var kept in new[] { recent, open, regulated })
            Assert.Equal("rita@corp.test", Load(kept.Id).Description);
    }

    [Fact]
    public async Task SavedChangesAreAnnounced_AndAnnouncementsNeverFailASave()
    {
        var incident = Add(_rita.Id, "x");
        Assert.Equal(new IncidentChange(incident.Id, _rita.Id, true), Assert.Single(_notifier.Changes));

        _notifier.Changes.Clear();
        using (var db = Db())
        {
            var tracked = await db.Incidents.SingleAsync(i => i.Id == incident.Id);
            db.IncidentComments.Add(new IncidentComment { Id = Guid.NewGuid(), IncidentId = tracked.Id, Message = "hello", AuthorUserId = _rita.Id });
            await db.SaveChangesAsync();
            Assert.False(Assert.Single(_notifier.Changes).IsNew);

            _notifier.Fails = true;
            tracked.Title = "Saved anyway";
            await db.SaveChangesAsync();
        }
        Assert.Equal("Saved anyway", Load(incident.Id).Title);
    }

    [Fact]
    public async Task StoredFilesCanBeDeleted_ButNothingOutsideTheFolder()
    {
        var parent = Directory.CreateTempSubdirectory("ir-storage-").FullName;
        try
        {
            var storage = new LocalFileAttachmentStorage(Options.Create(new AttachmentSettings { StorageRoot = Path.Combine(parent, "files") }));
            Directory.CreateDirectory(Path.Combine(parent, "files-other"));
            var outside = Path.Combine(parent, "files-other", "secret.txt");
            await File.WriteAllTextAsync(outside, "x");

            var key = await storage.SaveAsync(new MemoryStream(new byte[] { 1 }), "a.txt");
            await storage.DeleteAsync(key);
            await storage.DeleteAsync(key);

            Assert.False(File.Exists(Path.Combine(parent, "files", key)));
            await Assert.ThrowsAsync<InvalidOperationException>(() => storage.DeleteAsync("../files-other/secret.txt"));
            Assert.True(File.Exists(outside));
        }
        finally
        {
            Directory.Delete(parent, recursive: true);
        }
    }
}
