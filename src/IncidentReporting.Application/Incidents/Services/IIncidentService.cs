using IncidentReporting.Application.Common.Models;
using IncidentReporting.Application.Incidents.Dtos;

namespace IncidentReporting.Application.Incidents.Services;

public interface IIncidentService
{
    Task<ApiResponse<IncidentDto>> CreateAsync(
        CreateIncidentRequest request,
        IncidentCreationContext? creationContext = null,
        CancellationToken cancellationToken = default);

    Task<ApiResponse<PagedResult<IncidentDto>>> GetAllAsync(
        GetIncidentsRequest request,
        CancellationToken cancellationToken = default);

    Task<ApiResponse<IncidentDto>> GetByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    Task<ApiResponse<IncidentDto>> AssignAsync(
        Guid incidentId,
        AssignIncidentRequest request,
        CancellationToken cancellationToken = default);
    // Assigns an unassigned incident to the best Engineer (see AssigneeSelector); no-op otherwise
    Task<ApiResponse<IncidentDto>> AutoAssignAsync(
        Guid incidentId,
        CancellationToken cancellationToken = default);

    Task<ApiResponse<IncidentDto>> UpdateStatusAsync(
    Guid incidentId,
    UpdateIncidentStatusRequest request,
    CancellationToken cancellationToken = default);
    Task<ApiResponse<IncidentDto>> AddCommentAsync(
    Guid incidentId,
    AddIncidentCommentRequest request,
    CancellationToken cancellationToken = default);

    // Staff correction of the category / priority (also records whether the AI was right)
    Task<ApiResponse<IncidentDto>> ReclassifyAsync(
        Guid incidentId,
        ReclassifyIncidentRequest request,
        CancellationToken cancellationToken = default);

    // Another report of an open incident (e.g. a second email about the same outage):
    // kept as a comment from that reporter instead of a new incident
    Task<ApiResponse<IncidentDto>> AddDuplicateReportAsync(
        Guid incidentId,
        Guid reportedByUserId,
        string report,
        CancellationToken cancellationToken = default);

    // Staff: a report wrongly grouped into a major incident is detached and never grouped again
    Task<ApiResponse<IncidentDto>> DetachFromMajorAsync(
        Guid incidentId,
        CancellationToken cancellationToken = default);

    Task<ApiResponse<List<IncidentHistoryDto>>> GetTimelineAsync(
        Guid incidentId,
        CancellationToken cancellationToken = default);
}
