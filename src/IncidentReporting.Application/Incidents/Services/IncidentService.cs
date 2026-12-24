using IncidentReporting.Application.Telemetry;
using IncidentReporting.Application.Common.Interfaces.Repositories;
using IncidentReporting.Application.Common.Models;
using IncidentReporting.Application.Incidents.Dtos;
using IncidentReporting.Domain.Entities;
using IncidentReporting.Domain.Enums;
using IncidentReporting.Application.Common.Interfaces;
using IncidentReporting.Application.AI;
using IncidentReporting.Application.Incidents.Assignment;
using IncidentReporting.Application.AI.Dtos;
using IncidentReporting.Application.Knowledge;
using IncidentReporting.Application.Common.Settings;
using IncidentReporting.Application.Incidents.Sla;
using Microsoft.Extensions.Options;
namespace IncidentReporting.Application.Incidents.Services;

public class IncidentService : IIncidentService
{
    private readonly IIncidentRepository _incidentRepository;
    private readonly ICurrentUserService _currentUserService;
    private readonly IAiIncidentAnalyzer _aiIncidentAnalyzer;
    private readonly IN8nService _n8nService;
    private readonly IUserRepository _userRepository;
    private readonly IAiDecisionLogRepository? _aiDecisionLogRepository;
    private readonly IKnowledgeIndexQueue? _knowledgeIndexQueue;
    private readonly SlaSettings _sla;

    private const int ResolutionNotesMaxLength = 4000;

    public IncidentService(
        IIncidentRepository incidentRepository,
        ICurrentUserService currentUserService,
        IAiIncidentAnalyzer aiIncidentAnalyzer,
        IN8nService n8nService,
        IUserRepository userRepository,
        IAiDecisionLogRepository? aiDecisionLogRepository = null,
        IKnowledgeIndexQueue? knowledgeIndexQueue = null,
        IOptions<SlaSettings>? slaSettings = null)
    {
        _sla = slaSettings?.Value ?? new SlaSettings();
        _incidentRepository = incidentRepository;
        _currentUserService = currentUserService;
        _aiIncidentAnalyzer = aiIncidentAnalyzer;
        _n8nService = n8nService;
        _userRepository = userRepository;
        _aiDecisionLogRepository = aiDecisionLogRepository;
        _knowledgeIndexQueue = knowledgeIndexQueue;
    }

    public async Task<ApiResponse<IncidentDto>> CreateAsync(
        CreateIncidentRequest request,
        IncidentCreationContext? creationContext = null,
        CancellationToken cancellationToken = default)
    {
        var context = creationContext ?? new IncidentCreationContext(_currentUserService.UserId, IncidentSource.Manual);

        var aiResult = context.PrecomputedAiAnalysis
            ?? await _aiIncidentAnalyzer.AnalyzeIncidentAsync(request.Title, request.Description, cancellationToken);

        var aiSuggestedResolution = !string.IsNullOrWhiteSpace(aiResult.SuggestedResolution)
            ? aiResult.SuggestedResolution
            : $"Suggested Category: {aiResult.SuggestedCategory}, Priority: {aiResult.SuggestedPriority}. Keywords: {string.Join(", ", aiResult.KeyPhrases)}. Urgent: {aiResult.IsUrgent}";

        var incident = new Incident
        {
            Id = Guid.NewGuid(),
            Title = request.Title,
            Description = request.Description,
            Priority = request.Priority,
            Category = request.Category,
            Status = IncidentStatus.New,
            CreatedByUserId = context.CreatedByUserId,
            Source = context.Source,
            SourceMessageId = context.SourceMessageId,
            CreatedAtUtc = DateTime.UtcNow,
            AiSummary = aiResult.Summary,
            AiSuggestedResolution = aiSuggestedResolution,
            AiConfidenceScore = aiResult.ConfidenceScore
        };

        incident.Histories.Add(new IncidentHistory
        {
            Id = Guid.NewGuid(),
            IncidentId = incident.Id,
            Action = IncidentHistoryAction.Created,
            Description = $"Incident created by User {context.CreatedByUserId} (Source: {context.Source}).",
            ChangedByUserId = context.CreatedByUserId,
            CreatedAtUtc = DateTime.UtcNow
        });

        var analyzedBy = aiResult.Provider == "rules" ? "keyword rules" : $"{aiResult.Provider} {aiResult.Model}".Trim();
        var aiAnalysisDescription = (context.PrecomputedAiAnalysis is not null
            ? $"AI Analysis (email/n8n triage) applied. Suggested Category: {aiResult.SuggestedCategory}, Suggested Priority: {aiResult.SuggestedPriority}."
            : $"AI Analysis completed. Suggested Category: {aiResult.SuggestedCategory}, Suggested Priority: {aiResult.SuggestedPriority}.")
            + $" Analyzed by {analyzedBy}."
            + (aiResult.InjectionSuspected ? " The report contained instructions aimed at the AI; it was triaged by rules only." : "");

        incident.Histories.Add(new IncidentHistory
        {
            Id = Guid.NewGuid(),
            IncidentId = incident.Id,
            Action = IncidentHistoryAction.AiAnalysisGenerated,
            Description = aiAnalysisDescription,
            ChangedByUserId = null,
            CreatedAtUtc = DateTime.UtcNow
        });

        var createdIncident = await _incidentRepository.AddAsync(incident, cancellationToken);
        var dto = MapToDto(createdIncident);

        AppMetrics.IncidentsCreated.Add(1, AppMetrics.Tag("category", createdIncident.Category), AppMetrics.Tag("priority", createdIncident.Priority), AppMetrics.Tag("source", createdIncident.Source));
        await LogTriageAsync(createdIncident, aiResult, cancellationToken);
        _knowledgeIndexQueue?.EnqueueIncident(createdIncident.Id);

        await _n8nService.NotifyIncidentCreatedAsync(dto, cancellationToken);

        return new ApiResponse<IncidentDto>
        {
            Success = true,
            Message = "Incident created successfully.",
            Data = dto
        };
    }

    public async Task<ApiResponse<PagedResult<IncidentDto>>> GetAllAsync(
        GetIncidentsRequest request,
        CancellationToken cancellationToken = default)
    {
        var (items, totalCount) = await _incidentRepository.GetPagedAsync(request, cancellationToken);

        var pageSize = Math.Clamp(request.PageSize, 1, 100);
        var pageNumber = Math.Max(request.PageNumber, 1);

        return new ApiResponse<PagedResult<IncidentDto>>
        {
            Success = true,
            Message = "Incidents retrieved successfully.",
            Data = new PagedResult<IncidentDto>
            {
                Items = items.Select(MapToDto).ToList(),
                PageNumber = pageNumber,
                PageSize = pageSize,
                TotalCount = totalCount
            }
        };
    }

    public async Task<ApiResponse<IncidentDto>> GetByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var incident = await _incidentRepository.GetByIdAsync(id, cancellationToken);

        if (incident is null)
        {
            return new ApiResponse<IncidentDto>
            {
                Success = false,
                Message = "Incident not found.",
                Errors = new List<string> { "No incident exists with the provided id." }
            };
        }

        return new ApiResponse<IncidentDto>
        {
            Success = true,
            Message = "Incident retrieved successfully.",
            Data = MapToDto(incident)
        };
    }

public async Task<ApiResponse<IncidentDto>> AssignAsync(
    Guid incidentId,
    AssignIncidentRequest request,
    CancellationToken cancellationToken = default)
{
    var incident = await _incidentRepository.GetByIdAsync(incidentId, cancellationToken);

    if (incident is null)
    {
        return new ApiResponse<IncidentDto>
        {
            Success = false,
            Message = "Incident not found.",
            Errors = new List<string> { "No incident exists with the provided id." }
        };
    }

    if (incident.Status == IncidentStatus.Closed)
    {
        return new ApiResponse<IncidentDto>
        {
            Success = false,
            Message = "Cannot assign a closed incident.",
            Errors = new List<string> { "Closed incidents cannot be assigned." }
        };
    }

    // Only active staff can own an incident; never trust the id sent by the client
    var assignee = await _userRepository.GetByIdAsync(request.AssignedToUserId, cancellationToken);

    if (assignee is null || !assignee.IsActive || assignee.Role == UserRole.Reporter)
    {
        return new ApiResponse<IncidentDto>
        {
            Success = false,
            Message = "Invalid assignee.",
            Errors = new List<string> { "Incidents can only be assigned to an active Engineer or Admin." }
        };
    }

    var oldAssignee = incident.AssignedToUserId;
    incident.AssignedToUserId = assignee.Id;

    // Reassigning keeps the current progress; only a new incident moves to Assigned
    if (incident.Status == IncidentStatus.New)
        incident.Status = IncidentStatus.Assigned;

    incident.UpdatedAtUtc = DateTime.UtcNow;

    incident.Histories.Add(new IncidentHistory
    {
        Id = Guid.NewGuid(),
        IncidentId = incident.Id,
        Action = IncidentHistoryAction.Assigned,
        Description = $"Incident assigned to {assignee.FullName}.",
        OldValue = oldAssignee?.ToString(),
        NewValue = assignee.Id.ToString(),
        ChangedByUserId = _currentUserService.UserId,
        CreatedAtUtc = DateTime.UtcNow
    });

    await _incidentRepository.UpdateAsync(incident, cancellationToken);

    var assignedDto = MapToDto(incident);
    await _n8nService.NotifyIncidentAssignedAsync(assignedDto, cancellationToken);

    return new ApiResponse<IncidentDto>
    {
        Success = true,
        Message = "Incident assigned successfully.",
        Data = assignedDto
    };
}
public async Task<ApiResponse<IncidentDto>> AutoAssignAsync(
    Guid incidentId,
    CancellationToken cancellationToken = default)
{
    var incident = await _incidentRepository.GetByIdAsync(incidentId, cancellationToken);

    if (incident is null)
    {
        return new ApiResponse<IncidentDto>
        {
            Success = false,
            Message = "Incident not found.",
            Errors = new List<string> { "No incident exists with the provided id." }
        };
    }

    // Never override a human decision or touch a finished incident
    if (incident.AssignedToUserId is not null || incident.Status is IncidentStatus.Resolved or IncidentStatus.Closed)
    {
        return new ApiResponse<IncidentDto>
        {
            Success = true,
            Message = "Incident already assigned; auto-assignment skipped.",
            Data = MapToDto(incident)
        };
    }

    var users = await _userRepository.GetAllAsync(cancellationToken);
    var workload = await _incidentRepository.GetOpenAssignmentCountsAsync(cancellationToken);
    var choice = AssigneeSelector.Choose(users, incident.Category, workload);

    if (choice is null)
    {
        return new ApiResponse<IncidentDto>
        {
            Success = true,
            Message = "No active Engineer available; the incident stays unassigned.",
            Data = MapToDto(incident)
        };
    }

    var assignee = choice.User;
    var reason = choice.IsSpecialist
        ? $"{incident.Category} specialist"
        : $"no {incident.Category} specialist, least busy Engineer";

    incident.AssignedToUserId = assignee.Id;
    if (incident.Status == IncidentStatus.New)
        incident.Status = IncidentStatus.Assigned;
    incident.UpdatedAtUtc = DateTime.UtcNow;

    incident.Histories.Add(new IncidentHistory
    {
        Id = Guid.NewGuid(),
        IncidentId = incident.Id,
        Action = IncidentHistoryAction.Assigned,
        Description = $"Auto-assigned to {assignee.FullName} ({reason}, {choice.OpenIncidents} open incident(s)).",
        NewValue = assignee.Id.ToString(),
        // No person made this decision
        ChangedByUserId = null,
        CreatedAtUtc = DateTime.UtcNow
    });

    await _incidentRepository.UpdateAsync(incident, cancellationToken);

    var assignedDto = MapToDto(incident);
    await _n8nService.NotifyIncidentAssignedAsync(assignedDto, cancellationToken);

    return new ApiResponse<IncidentDto>
    {
        Success = true,
        Message = $"Incident auto-assigned to {assignee.FullName}.",
        Data = assignedDto
    };
}

public async Task<ApiResponse<IncidentDto>> UpdateStatusAsync(
    Guid incidentId,
    UpdateIncidentStatusRequest request,
    CancellationToken cancellationToken = default)
{
    var incident = await _incidentRepository.GetByIdAsync(incidentId, cancellationToken);

    if (incident is null)
    {
        return new ApiResponse<IncidentDto>
        {
            Success = false,
            Message = "Incident not found.",
            Errors = new List<string> { "No incident exists with the provided id." }
        };
    }

    if (incident.Status == IncidentStatus.Closed)
    {
        return new ApiResponse<IncidentDto>
        {
            Success = false,
            Message = "Cannot update a closed incident.",
            Errors = new List<string> { "Closed incidents cannot be modified." }
        };
    }

    if (!IsValidTransition(incident.Status, request.Status))
    {
        return new ApiResponse<IncidentDto>
        {
            Success = false,
            Message = "Invalid status transition.",
            Errors = new List<string>
            {
                $"Cannot move from {incident.Status} to {request.Status}"
            }
        };
    }

    var oldStatus = incident.Status;
    incident.Status = request.Status;
    incident.UpdatedAtUtc = DateTime.UtcNow;

    var resolutionNotes = request.ResolutionNotes?.Trim();
    if (resolutionNotes?.Length > ResolutionNotesMaxLength)
    {
        return new ApiResponse<IncidentDto>
        {
            Success = false,
            Message = "Invalid resolution notes.",
            Errors = new List<string> { $"Resolution notes cannot exceed {ResolutionNotesMaxLength} characters." }
        };
    }

    // First time someone works on it: the SLA response time
    if (request.Status == IncidentStatus.InProgress && incident.FirstRespondedAtUtc is null)
        incident.FirstRespondedAtUtc = DateTime.UtcNow;

    if (request.Status == IncidentStatus.Resolved)
    {
        incident.ResolvedAtUtc = DateTime.UtcNow;
        if (!string.IsNullOrEmpty(resolutionNotes))
            incident.ResolutionNotes = resolutionNotes;
    }

    if (request.Status == IncidentStatus.Closed)
        incident.ClosedAtUtc = DateTime.UtcNow;

    incident.Histories.Add(new IncidentHistory
    {
        Id = Guid.NewGuid(),
        IncidentId = incident.Id,
        Action = IncidentHistoryAction.StatusChanged,
        Description = $"Incident status updated from {oldStatus} to {request.Status}.",
        OldValue = oldStatus.ToString(),
        NewValue = request.Status.ToString(),
        ChangedByUserId = _currentUserService.UserId,
        CreatedAtUtc = DateTime.UtcNow
    });

    await _incidentRepository.UpdateAsync(incident, cancellationToken);

    var statusChangedDto = MapToDto(incident);
    await _n8nService.NotifyIncidentStatusChangedAsync(statusChangedDto, oldStatus, cancellationToken);

    // A resolved incident (with how it was fixed) becomes knowledge for the next ones
    if (request.Status is IncidentStatus.Resolved or IncidentStatus.Closed)
        _knowledgeIndexQueue?.EnqueueIncident(incident.Id);

    // Fixing a major incident fixes every report it grouped
    if (incident.IsMajor && request.Status == IncidentStatus.Resolved)
        await ResolveChildrenAsync(incident, cancellationToken);

    return new ApiResponse<IncidentDto>
    {
        Success = true,
        Message = "Incident status updated successfully.",
        Data = statusChangedDto
    };
}private static bool IsValidTransition(
    IncidentStatus currentStatus,
    IncidentStatus newStatus)
{
    return currentStatus switch
    {
        IncidentStatus.New => newStatus == IncidentStatus.Assigned,
        IncidentStatus.Assigned => newStatus == IncidentStatus.InProgress,
        IncidentStatus.InProgress => newStatus == IncidentStatus.Resolved,
        IncidentStatus.Resolved => newStatus == IncidentStatus.Closed,
        IncidentStatus.Closed => false,
        _ => false
    };
}
public async Task<ApiResponse<IncidentDto>> AddCommentAsync(
    Guid incidentId,
    AddIncidentCommentRequest request,
    CancellationToken cancellationToken = default)
{
    var incident = await _incidentRepository.GetByIdAsync(incidentId, cancellationToken);

    if (incident is null)
    {
        return new ApiResponse<IncidentDto>
        {
            Success = false,
            Message = "Incident not found.",
            Errors = new List<string> { "No incident exists with the provided id." }
        };
    }

    if (incident.Status == IncidentStatus.Closed)
    {
        return new ApiResponse<IncidentDto>
        {
            Success = false,
            Message = "Cannot add comment to a closed incident.",
            Errors = new List<string> { "Closed incidents cannot be modified." }
        };
    }

    var message = request.Message?.Trim() ?? string.Empty;

    if (message.Length == 0 || message.Length > 2000)
    {
        return new ApiResponse<IncidentDto>
        {
            Success = false,
            Message = "Invalid comment.",
            Errors = new List<string> { "A comment must contain between 1 and 2000 characters." }
        };
    }

    // The author is always the signed-in user, so comments can't be posted in someone else's name
    var authorUserId = _currentUserService.UserId;

    incident.Comments.Add(new IncidentComment
    {
        Id = Guid.NewGuid(),
        IncidentId = incident.Id,
        Message = message,
        AuthorUserId = authorUserId,
        CreatedAtUtc = DateTime.UtcNow
    });

    incident.UpdatedAtUtc = DateTime.UtcNow;

    incident.Histories.Add(new IncidentHistory
    {
        Id = Guid.NewGuid(),
        IncidentId = incident.Id,
        Action = IncidentHistoryAction.CommentAdded,
        Description = $"Comment added by User {authorUserId}.",
        ChangedByUserId = _currentUserService.UserId,
        CreatedAtUtc = DateTime.UtcNow
    });

    await _incidentRepository.UpdateAsync(incident, cancellationToken);

    return new ApiResponse<IncidentDto>
    {
        Success = true,
        Message = "Comment added successfully.",
        Data = MapToDto(incident)
    };
}

public async Task<ApiResponse<IncidentDto>> ReclassifyAsync(
    Guid incidentId,
    ReclassifyIncidentRequest request,
    CancellationToken cancellationToken = default)
{
    if (!Enum.IsDefined(request.Category) || !Enum.IsDefined(request.Priority))
    {
        return new ApiResponse<IncidentDto>
        {
            Success = false,
            Message = "Invalid classification.",
            Errors = new List<string> { "Unknown category or priority." }
        };
    }

    var incident = await _incidentRepository.GetByIdAsync(incidentId, cancellationToken);
    if (incident is null)
    {
        return new ApiResponse<IncidentDto>
        {
            Success = false,
            Message = "Incident not found.",
            Errors = new List<string> { "No incident exists with the provided id." }
        };
    }

    if (incident.Status == IncidentStatus.Closed)
    {
        return new ApiResponse<IncidentDto>
        {
            Success = false,
            Message = "Cannot reclassify a closed incident.",
            Errors = new List<string> { "Closed incidents cannot be modified." }
        };
    }

    if (incident.Category == request.Category && incident.Priority == request.Priority)
    {
        return new ApiResponse<IncidentDto>
        {
            Success = true,
            Message = "Classification unchanged.",
            Data = MapToDto(incident)
        };
    }

    var changes = new List<string>();
    if (incident.Category != request.Category)
        changes.Add($"category from {incident.Category} to {request.Category}");
    if (incident.Priority != request.Priority)
        changes.Add($"priority from {incident.Priority} to {request.Priority}");

    var oldValue = $"{incident.Category}/{incident.Priority}";
    incident.Category = request.Category;
    incident.Priority = request.Priority;
    incident.UpdatedAtUtc = DateTime.UtcNow;

    incident.Histories.Add(new IncidentHistory
    {
        Id = Guid.NewGuid(),
        IncidentId = incident.Id,
        Action = IncidentHistoryAction.ClassificationChanged,
        Description = $"Classification changed: {string.Join(", ", changes)}.",
        OldValue = oldValue,
        NewValue = $"{incident.Category}/{incident.Priority}",
        ChangedByUserId = _currentUserService.UserId,
        CreatedAtUtc = DateTime.UtcNow
    });

    await _incidentRepository.UpdateAsync(incident, cancellationToken);

    // Measures the AI: the final values are compared with what it suggested
    if (_aiDecisionLogRepository is not null)
    {
        var triage = await _aiDecisionLogRepository.GetLatestAsync(incident.Id, AiDecisionKind.Triage, cancellationToken);
        if (triage is not null)
        {
            triage.FinalCategory = incident.Category;
            triage.FinalPriority = incident.Priority;
            triage.Overridden = triage.SuggestedCategory != incident.Category || triage.SuggestedPriority != incident.Priority;
            triage.ReviewedByUserId = _currentUserService.UserId;
            await _aiDecisionLogRepository.UpdateAsync(triage, cancellationToken);
        }
    }

    _knowledgeIndexQueue?.EnqueueIncident(incident.Id);

    return new ApiResponse<IncidentDto>
    {
        Success = true,
        Message = "Incident reclassified successfully.",
        Data = MapToDto(incident)
    };
}

public async Task<ApiResponse<IncidentDto>> AddDuplicateReportAsync(
    Guid incidentId,
    Guid reportedByUserId,
    string report,
    CancellationToken cancellationToken = default)
{
    var incident = await _incidentRepository.GetByIdAsync(incidentId, cancellationToken);
    if (incident is null || incident.Status is IncidentStatus.Resolved or IncidentStatus.Closed)
    {
        return new ApiResponse<IncidentDto>
        {
            Success = false,
            Message = "Incident not found or no longer open.",
            Errors = new List<string> { "Duplicate reports can only be added to open incidents." }
        };
    }

    var message = report.Trim();
    if (message.Length > 2000)
        message = message[..2000];

    incident.Comments.Add(new IncidentComment
    {
        Id = Guid.NewGuid(),
        IncidentId = incident.Id,
        Message = message,
        AuthorUserId = reportedByUserId,
        CreatedAtUtc = DateTime.UtcNow
    });
    incident.UpdatedAtUtc = DateTime.UtcNow;

    incident.Histories.Add(new IncidentHistory
    {
        Id = Guid.NewGuid(),
        IncidentId = incident.Id,
        Action = IncidentHistoryAction.DuplicateReported,
        Description = "The same problem was reported again; the report was added as a comment instead of a new incident.",
        NewValue = reportedByUserId.ToString(),
        ChangedByUserId = null,
        CreatedAtUtc = DateTime.UtcNow
    });

    await _incidentRepository.UpdateAsync(incident, cancellationToken);

    return new ApiResponse<IncidentDto>
    {
        Success = true,
        Message = "Report added to the existing incident.",
        Data = MapToDto(incident)
    };
}

private async Task LogTriageAsync(Incident incident, AiAnalysisResultDto aiResult, CancellationToken cancellationToken)
{
    if (_aiDecisionLogRepository is null)
        return;

    await _aiDecisionLogRepository.AddAsync(new AiDecisionLog
    {
        Id = Guid.NewGuid(),
        IncidentId = incident.Id,
        Kind = AiDecisionKind.Triage,
        Provider = aiResult.Provider,
        Model = aiResult.Model,
        PromptVersion = aiResult.PromptVersion,
        SuggestedCategory = aiResult.SuggestedCategory,
        SuggestedPriority = aiResult.SuggestedPriority,
        Confidence = aiResult.ConfidenceScore,
        LatencyMs = aiResult.LatencyMs,
        UsedFallback = aiResult.UsedFallback,
        InjectionSuspected = aiResult.InjectionSuspected,
        // For a web report the user picked the values: a difference already says something
        FinalCategory = incident.Category,
        FinalPriority = incident.Priority,
        Overridden = aiResult.SuggestedCategory != incident.Category || aiResult.SuggestedPriority != incident.Priority,
        CreatedAtUtc = DateTime.UtcNow
    }, cancellationToken);
}

public async Task<ApiResponse<IncidentDto>> DetachFromMajorAsync(
    Guid incidentId,
    CancellationToken cancellationToken = default)
{
    var incident = await _incidentRepository.GetByIdAsync(incidentId, cancellationToken);
    if (incident is null)
    {
        return new ApiResponse<IncidentDto>
        {
            Success = false,
            Message = "Incident not found.",
            Errors = new List<string> { "No incident exists with the provided id." }
        };
    }

    if (incident.ParentIncidentId is not Guid parentId)
    {
        return new ApiResponse<IncidentDto>
        {
            Success = false,
            Message = "This incident is not part of a major incident.",
            Errors = new List<string> { "Nothing to detach." }
        };
    }

    incident.ParentIncidentId = null;
    incident.ExcludedFromStorms = true;
    incident.UpdatedAtUtc = DateTime.UtcNow;
    incident.Histories.Add(new IncidentHistory
    {
        Id = Guid.NewGuid(),
        IncidentId = incident.Id,
        Action = IncidentHistoryAction.DetachedFromMajorIncident,
        Description = $"Detached from major incident #{parentId.ToString()[..8]}: a different problem.",
        OldValue = parentId.ToString(),
        ChangedByUserId = _currentUserService.UserId,
        CreatedAtUtc = DateTime.UtcNow
    });

    await _incidentRepository.UpdateAsync(incident, cancellationToken);

    return new ApiResponse<IncidentDto>
    {
        Success = true,
        Message = "Incident detached from the major incident.",
        Data = MapToDto(incident)
    };
}

private async Task ResolveChildrenAsync(Incident major, CancellationToken cancellationToken)
{
    var now = DateTime.UtcNow;
    var reference = major.Id.ToString()[..8];
    foreach (var child in await _incidentRepository.GetChildrenAsync(major.Id, cancellationToken))
    {
        if (child.Status is IncidentStatus.Resolved or IncidentStatus.Closed)
            continue;

        var oldStatus = child.Status;
        child.Status = IncidentStatus.Resolved;
        child.ResolvedAtUtc = now;
        child.UpdatedAtUtc = now;
        child.ResolutionNotes ??= major.ResolutionNotes ?? $"Resolved with major incident #{reference}.";
        child.Histories.Add(new IncidentHistory
        {
            Id = Guid.NewGuid(),
            IncidentId = child.Id,
            Action = IncidentHistoryAction.ResolvedWithMajorIncident,
            Description = $"Resolved together with major incident #{reference}.",
            OldValue = oldStatus.ToString(),
            NewValue = IncidentStatus.Resolved.ToString(),
            ChangedByUserId = _currentUserService.UserId,
            CreatedAtUtc = now
        });
        await _incidentRepository.UpdateAsync(child, cancellationToken);
        _knowledgeIndexQueue?.EnqueueIncident(child.Id);
    }
}

public async Task<ApiResponse<List<IncidentHistoryDto>>> GetTimelineAsync(
    Guid incidentId,
    CancellationToken cancellationToken = default)
{
    var incident = await _incidentRepository.GetByIdAsync(incidentId, cancellationToken);
    if (incident is null)
    {
        return new ApiResponse<List<IncidentHistoryDto>>
        {
            Success = false,
            Message = "Incident not found.",
            Errors = new List<string> { "No incident exists with the provided id." }
        };
    }

    var histories = await _incidentRepository.GetHistoryByIncidentIdAsync(incidentId, cancellationToken);

    var dtos = histories.Select(h => new IncidentHistoryDto
    {
        Id = h.Id,
        IncidentId = h.IncidentId,
        Action = h.Action,
        Description = h.Description,
        OldValue = h.OldValue,
        NewValue = h.NewValue,
        ChangedByUserId = h.ChangedByUserId,
        CreatedAtUtc = h.CreatedAtUtc
    }).ToList();

    return new ApiResponse<List<IncidentHistoryDto>>
    {
        Success = true,
        Message = "Incident timeline retrieved successfully.",
        Data = dtos
    };
}

    private IncidentDto MapToDto(Incident incident)
    {
        var sla = SlaPolicy.Evaluate(incident, _sla, DateTime.UtcNow);
        return new IncidentDto
        {
            FirstRespondedAtUtc = incident.FirstRespondedAtUtc,
            SlaResponseDueAtUtc = sla?.ResponseDueAtUtc,
            SlaResolutionDueAtUtc = sla?.ResolutionDueAtUtc,
            SlaResponseBreached = sla?.ResponseBreached ?? false,
            SlaResolutionBreached = sla?.ResolutionBreached ?? false,
            Id = incident.Id,
            Title = incident.Title,
            Description = incident.Description,
            Priority = incident.Priority,
            Status = incident.Status,
            Category = incident.Category,
            CreatedByUserId = incident.CreatedByUserId,
            AssignedToUserId = incident.AssignedToUserId,
            Source = incident.Source,
            IsMajor = incident.IsMajor,
            ParentIncidentId = incident.ParentIncidentId,
            CreatedAtUtc = incident.CreatedAtUtc,
            UpdatedAtUtc = incident.UpdatedAtUtc,
            ResolvedAtUtc = incident.ResolvedAtUtc,
            ResolutionNotes = incident.ResolutionNotes,
            AiSummary = incident.AiSummary,
            AiSuggestedResolution = incident.AiSuggestedResolution,
            AiConfidenceScore = incident.AiConfidenceScore,
            Comments = incident.Comments.Select(comment => new IncidentCommentDto
                {
                    Id = comment.Id,
                    Message = comment.Message,
                    AuthorUserId = comment.AuthorUserId,
                    CreatedAtUtc = comment.CreatedAtUtc
                }).ToList()
        };
    }
}