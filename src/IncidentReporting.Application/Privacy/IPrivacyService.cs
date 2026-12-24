using IncidentReporting.Application.Common.Models;

namespace IncidentReporting.Application.Privacy;

public interface IPrivacyService
{
    // GDPR articles 15 and 20: everything held about a person, machine-readable. Null if unknown.
    Task<PersonalDataExport?> ExportAsync(Guid userId, CancellationToken cancellationToken = default);

    // GDPR article 17: the account becomes "Former user"; name and email are masked in every text.
    // confirmEmail must match the account, so the wrong row is never erased.
    Task<ApiResponse<ErasureResult>> EraseAsync(Guid userId, string confirmEmail, Guid requestedByUserId, CancellationToken cancellationToken = default);

    // Counts only. months: try a period before configuring it
    Task<RetentionReport> PreviewRetentionAsync(int? months = null, CancellationToken cancellationToken = default);

    // Masks personal data and deletes files of incidents finished longer ago than the retention period
    Task<RetentionReport> ApplyRetentionAsync(CancellationToken cancellationToken = default);
}

public sealed record RetentionReport(int RetentionMonths, DateTime? CutoffUtc, int Incidents, int Files);

public sealed record ErasureResult(int IncidentsMasked, int CommentsMasked, int FilesDeleted);

public class PersonalDataExport
{
    public DateTime GeneratedAtUtc { get; set; }
    public object Account { get; set; } = new();
    public List<object> IncidentsReported { get; set; } = new();
    public List<object> CommentsWritten { get; set; } = new();
    public List<object> FilesUploaded { get; set; } = new();
    public List<object> Activity { get; set; } = new();
}
