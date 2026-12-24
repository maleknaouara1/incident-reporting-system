using System.Security.Cryptography;
using IncidentReporting.Application.Common.Interfaces;
using IncidentReporting.Application.Common.Models;
using IncidentReporting.Application.Common.Settings;
using IncidentReporting.Application.Knowledge;
using IncidentReporting.Application.Privacy;
using IncidentReporting.Domain;
using IncidentReporting.Domain.Entities;
using IncidentReporting.Domain.Enums;
using IncidentReporting.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace IncidentReporting.Infrastructure.Privacy;

public class PrivacyService : IPrivacyService
{
    private const int BatchSize = 50;

    private readonly AppDbContext _context;
    private readonly IAttachmentStorage _storage;
    private readonly IKnowledgeIndexQueue _index;
    private readonly PrivacySettings _settings;
    private readonly ILogger<PrivacyService> _logger;

    public PrivacyService(AppDbContext context, IAttachmentStorage storage, IKnowledgeIndexQueue index, IOptions<PrivacySettings> settings, ILogger<PrivacyService> logger)
    {
        _context = context;
        _storage = storage;
        _index = index;
        _settings = settings.Value;
        _logger = logger;
    }

    public async Task<PersonalDataExport?> ExportAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var user = await _context.Users.AsNoTracking().Include(u => u.Specialties).FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);
        if (user is null)
            return null;

        return new PersonalDataExport
        {
            GeneratedAtUtc = DateTime.UtcNow,
            // Never the password hash or tokens: secrets, not information about the person
            Account = new { user.Id, user.FullName, user.Email, Role = user.Role.ToString(), user.IsActive, user.CreatedAtUtc, Specialties = user.Specialties.Select(s => s.Category.ToString()) },
            IncidentsReported = (await _context.Incidents.AsNoTracking().Where(i => i.CreatedByUserId == userId).OrderBy(i => i.CreatedAtUtc)
                .Select(i => new { i.Id, i.Title, i.Description, i.Status, i.Priority, i.Category, i.Source, i.CreatedAtUtc, i.ResolvedAtUtc }).ToListAsync(cancellationToken))
                .Select(i => (object)new { i.Id, i.Title, i.Description, Status = i.Status.ToString(), Priority = i.Priority.ToString(), Category = i.Category.ToString(), Source = i.Source.ToString(), i.CreatedAtUtc, i.ResolvedAtUtc }).ToList(),
            CommentsWritten = (await _context.IncidentComments.AsNoTracking().Where(c => c.AuthorUserId == userId).OrderBy(c => c.CreatedAtUtc)
                .Select(c => new { c.IncidentId, c.Message, c.CreatedAtUtc }).ToListAsync(cancellationToken)).Cast<object>().ToList(),
            FilesUploaded = (await _context.IncidentAttachments.AsNoTracking().Where(a => a.UploadedByUserId == userId).OrderBy(a => a.UploadedAtUtc)
                .Select(a => new { a.IncidentId, a.FileName, a.ContentType, a.SizeBytes, a.UploadedAtUtc }).ToListAsync(cancellationToken)).Cast<object>().ToList(),
            Activity = (await _context.IncidentHistories.AsNoTracking().Where(h => h.ChangedByUserId == userId).OrderBy(h => h.CreatedAtUtc)
                .Select(h => new { h.IncidentId, h.Action, h.CreatedAtUtc }).ToListAsync(cancellationToken))
                .Select(h => (object)new { h.IncidentId, Action = h.Action.ToString(), h.CreatedAtUtc }).ToList()
        };
    }

    public async Task<ApiResponse<ErasureResult>> EraseAsync(Guid userId, string confirmEmail, Guid requestedByUserId, CancellationToken cancellationToken = default)
    {
        var user = await _context.Users.Include(u => u.Specialties).FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);
        if (user is null)
            return Fail("User not found.");
        if (userId == requestedByUserId)
            return Fail("You cannot erase your own account.");
        if (!string.Equals(user.Email, confirmEmail?.Trim(), StringComparison.OrdinalIgnoreCase))
            return Fail("The email typed does not match this account.");
        if (user.Role == UserRole.Admin && user.IsActive && await _context.Users.CountAsync(u => u.Role == UserRole.Admin && u.IsActive, cancellationToken) <= 1)
            return Fail("The last active Admin cannot be erased.");

        var fullName = user.FullName;
        var email = user.Email;
        var names = new[] { fullName };
        // A one or two letter name would match half of the texts
        var byName = fullName.Trim().Length >= 3;
        await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);

        // Everything they reported or wrote, and every text that names them
        var incidents = await _context.Incidents.Include(i => i.Comments).Include(i => i.Histories)
            .Where(i => i.CreatedByUserId == userId
                || i.Comments.Any(c => c.AuthorUserId == userId || c.Message.Contains(email) || (byName && c.Message.Contains(fullName)))
                || i.Title.Contains(email) || i.Description.Contains(email) || (i.ResolutionNotes != null && i.ResolutionNotes.Contains(email))
                || (byName && (i.Title.Contains(fullName) || i.Description.Contains(fullName) || (i.ResolutionNotes != null && i.ResolutionNotes.Contains(fullName))))
                || i.Histories.Any(h => h.Description != null && (h.Description.Contains(email) || (byName && h.Description.Contains(fullName)))))
            .AsSplitQuery()
            .ToListAsync(cancellationToken);

        // What they wrote loses all personal data; what others wrote only loses this person's name and email
        string All(string text) => PersonalDataMasker.Mask(text, names);
        string OnlyThem(string text) => PersonalDataMasker.MaskPerson(text, fullName, email);

        var comments = 0;
        foreach (var incident in incidents)
        {
            MaskIncident(incident, incident.CreatedByUserId == userId ? All : OnlyThem, c => c.AuthorUserId == userId ? All : OnlyThem);
            comments += incident.Comments.Count(c => c.AuthorUserId == userId);
        }

        // Screenshots and documents cannot be masked: the files they sent are removed
        var files = await _context.IncidentAttachments.Where(a => a.UploadedByUserId == userId).ToListAsync(cancellationToken);
        _context.IncidentAttachments.RemoveRange(files);

        // The row stays, without identity, so histories keep pointing to someone ("Former user")
        user.FullName = "Former user";
        user.Email = $"erased-{user.Id:N}@erased.invalid";
        user.PasswordHash = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        user.IsActive = false;
        user.Specialties.Clear();

        await _context.SaveChangesAsync(cancellationToken);
        await _context.RefreshTokens.Where(t => t.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        await _context.PasswordResetTokens.Where(t => t.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        await DropEventsAsync(incidents.Select(i => i.Id).ToList(), cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        foreach (var file in files)
        {
            try
            {
                await _storage.DeleteAsync(file.StoragePath, CancellationToken.None);
            }
            catch (IOException ex)
            {
                _logger.LogError(ex, "File {StoragePath} of the erased account {UserId} must be deleted by hand.", file.StoragePath, userId);
            }
        }

        incidents.ForEach(i => _index.EnqueueIncident(i.Id));
        _logger.LogWarning("Account {UserId} erased by {AdminId}: {Incidents} incident(s) masked.", userId, requestedByUserId, incidents.Count);
        return new ApiResponse<ErasureResult> { Success = true, Message = "Account erased.", Data = new ErasureResult(incidents.Count, comments, files.Count) };
    }

    public async Task<RetentionReport> PreviewRetentionAsync(int? months = null, CancellationToken cancellationToken = default)
    {
        var period = months ?? _settings.RetentionMonths;
        if (Cutoff(period) is not { } cutoff)
            return new RetentionReport(0, null, 0, 0);

        var expired = Expired(cutoff);
        return new RetentionReport(period, cutoff,
            await expired.CountAsync(cancellationToken),
            await expired.SelectMany(i => i.Attachments).CountAsync(cancellationToken));
    }

    public async Task<RetentionReport> ApplyRetentionAsync(CancellationToken cancellationToken = default)
    {
        if (Cutoff(_settings.RetentionMonths) is not { } cutoff)
            return new RetentionReport(0, null, 0, 0);

        var names = await _context.Users.AsNoTracking().Select(u => u.FullName).ToListAsync(cancellationToken);
        names.RemoveAll(n => n == "Former user");
        int incidents = 0, files = 0;

        while (true)
        {
            var batch = await Expired(cutoff).Include(i => i.Comments).Include(i => i.Histories).Include(i => i.Attachments)
                .OrderBy(i => i.CreatedAtUtc).ThenBy(i => i.Id).Take(BatchSize).AsSplitQuery().ToListAsync(cancellationToken);
            if (batch.Count == 0)
                break;

            foreach (var incident in batch)
            {
                string All(string text) => PersonalDataMasker.Mask(text, names);
                MaskIncident(incident, All, _ => All);
                if (incident.CreatedByUserId != WellKnownUsers.System)
                    incident.CreatedByUserId = WellKnownUsers.Former;
                incident.SourceMessageId = null;
                incident.Comments.ForEach(c => c.AuthorUserId = WellKnownUsers.Former);
                foreach (var h in incident.Histories)
                {
                    if (h.ChangedByUserId is not null) h.ChangedByUserId = WellKnownUsers.Former;
                    // This one stores who reported the incident again
                    if (h.Action == IncidentHistoryAction.DuplicateReported) h.NewValue = null;
                }

                // Files first: if one cannot be deleted, the incident stays to be retried
                foreach (var file in incident.Attachments.ToList())
                {
                    await _storage.DeleteAsync(file.StoragePath, cancellationToken);
                    _context.IncidentAttachments.Remove(file);
                    files++;
                }

                incident.AnonymizedAtUtc = DateTime.UtcNow;
                incident.Histories.Add(new IncidentHistory
                {
                    Id = Guid.NewGuid(),
                    IncidentId = incident.Id,
                    Action = IncidentHistoryAction.PersonalDataMasked,
                    Description = $"Personal data masked after {_settings.RetentionMonths} months (retention policy).",
                    CreatedAtUtc = DateTime.UtcNow
                });
            }

            await _context.SaveChangesAsync(cancellationToken);
            await DropEventsAsync(batch.Select(i => i.Id).ToList(), cancellationToken);
            batch.ForEach(i => _index.EnqueueIncident(i.Id));
            incidents += batch.Count;
            _context.ChangeTracker.Clear();
        }

        if (incidents > 0)
            _logger.LogWarning("Retention: {Incidents} incident(s) masked, {Files} file(s) deleted.", incidents, files);
        return new RetentionReport(_settings.RetentionMonths, cutoff, incidents, files);
    }

    private static DateTime? Cutoff(int months) => months <= 0 ? null : DateTime.UtcNow.AddMonths(-months);

    // Finished long enough ago, not masked yet, and no regulatory file still open. Resolved counts:
    // many incidents are never closed, and their data would be kept forever.
    private IQueryable<Incident> Expired(DateTime cutoff) => _context.Incidents
        .Where(i => i.AnonymizedAtUtc == null
            && ((i.Status == IncidentStatus.Closed && (i.ClosedAtUtc ?? i.ResolvedAtUtc) < cutoff)
                || (i.Status == IncidentStatus.Resolved && i.ResolvedAtUtc < cutoff))
            && !_context.RegulatoryCases.Any(r => r.IncidentId == i.Id && r.WithdrawnAtUtc == null && r.FinalReportSentAtUtc == null));

    private static void MaskIncident(Incident incident, Func<string, string> mask, Func<IncidentComment, Func<string, string>> maskComment)
    {
        incident.Title = Fit(mask(incident.Title), 200);
        incident.Description = Fit(mask(incident.Description), 4000);
        if (incident.ResolutionNotes is not null) incident.ResolutionNotes = Fit(mask(incident.ResolutionNotes), 4000);
        if (incident.AiSummary is not null) incident.AiSummary = Fit(mask(incident.AiSummary), 2000);
        if (incident.AiSuggestedResolution is not null) incident.AiSuggestedResolution = Fit(mask(incident.AiSuggestedResolution), 4000);
        foreach (var c in incident.Comments) c.Message = Fit(maskComment(c)(c.Message), 2000);
        foreach (var h in incident.Histories.Where(h => h.Description is not null)) h.Description = Fit(mask(h.Description!), 1000);
    }

    // Events already sent to n8n hold the title and an excerpt
    private Task<int> DropEventsAsync(List<Guid> incidentIds, CancellationToken cancellationToken) =>
        _context.IntegrationEvents.Where(e => e.IncidentId != null && incidentIds.Contains(e.IncidentId.Value)
            && (e.DeliveredAtUtc != null || e.FailedAtUtc != null)).ExecuteDeleteAsync(cancellationToken);

    // A placeholder can be longer than what it replaces
    private static string Fit(string text, int max) => text.Length > max ? text[..max] : text;

    private static ApiResponse<ErasureResult> Fail(string message) => new() { Success = false, Message = message, Errors = new List<string> { message } };
}
