using IncidentReporting.Domain.Enums;

namespace IncidentReporting.Application.Common.Settings;

public class EmailIntakeSettings
{
    public const string SectionName = "EmailIntake";

    public bool IsEnabled { get; set; }

    public string ApiKey { get; set; } = string.Empty;

    public Guid SystemUserId { get; set; }

    public IncidentCategory DefaultCategory { get; set; } = IncidentCategory.Other;

    public IncidentPriority DefaultPriority { get; set; } = IncidentPriority.Medium;

    // Give email-reported incidents to the least busy Engineer of the right category
    public bool AutoAssign { get; set; } = true;

    // Email the assigned Engineer, and acknowledge registered senders
    public bool SendNotifications { get; set; } = true;

    // A new email about an open incident of the last hours is added to it instead of opening another one
    public bool DetectDuplicates { get; set; } = true;

    public int DuplicateWindowHours { get; set; } = 72;
}
