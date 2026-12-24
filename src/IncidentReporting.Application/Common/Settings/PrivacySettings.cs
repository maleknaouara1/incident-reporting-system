namespace IncidentReporting.Application.Common.Settings;

public class PrivacySettings
{
    public const string SectionName = "Privacy";

    // Months after which resolved or closed incidents have their personal data masked and their files deleted.
    // 0 = never (default): this cannot be undone, so it is an explicit choice of the organisation.
    public int RetentionMonths { get; set; }
}
