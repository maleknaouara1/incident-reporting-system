namespace IncidentReporting.Domain.Enums;

public enum IncidentHistoryAction
{
    Created = 1,
    AiAnalysisGenerated = 2,
    Assigned = 3,
    StatusChanged = 4,
    CommentAdded = 5,
    AttachmentAdded = 6,
    ClassificationChanged = 7,
    DuplicateReported = 8,
    SlaBreached = 9,
    AutomationNote = 10
}
