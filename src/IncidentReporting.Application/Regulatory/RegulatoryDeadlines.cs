using IncidentReporting.Domain.Entities;

namespace IncidentReporting.Application.Regulatory;

public enum RegulatoryStep
{
    EarlyWarning = 1,
    Notification = 2,
    FinalReport = 3
}

public sealed record StepState(RegulatoryStep Step, DateTime DueAtUtc, DateTime? SentAtUtc, string? Reference)
{
    public bool IsLate(DateTime nowUtc) => (SentAtUtc ?? nowUtc) > DueAtUtc;
}

// NIS2 article 23(4): early warning within 24 hours and incident notification within 72 hours of
// becoming aware; final report within one month of the incident notification.
public static class RegulatoryDeadlines
{
    public static readonly TimeSpan EarlyWarning = TimeSpan.FromHours(24);
    public static readonly TimeSpan Notification = TimeSpan.FromHours(72);

    public static IReadOnlyList<StepState> For(RegulatoryCase c)
    {
        var notificationDue = c.AwareAtUtc + Notification;
        return new[]
        {
            new StepState(RegulatoryStep.EarlyWarning, c.AwareAtUtc + EarlyWarning, c.EarlyWarningSentAtUtc, c.EarlyWarningReference),
            new StepState(RegulatoryStep.Notification, notificationDue, c.NotificationSentAtUtc, c.NotificationReference),
            // Until the notification is sent, the latest date it could give
            new StepState(RegulatoryStep.FinalReport, (c.NotificationSentAtUtc ?? notificationDue).AddMonths(1), c.FinalReportSentAtUtc, c.FinalReportReference)
        };
    }

    // How long before each deadline people are reminded
    public static TimeSpan ReminderLead(RegulatoryStep step) => step switch
    {
        RegulatoryStep.EarlyWarning => TimeSpan.FromHours(6),
        RegulatoryStep.Notification => TimeSpan.FromHours(12),
        _ => TimeSpan.FromDays(7)
    };

    public static string Label(RegulatoryStep step) => step switch
    {
        RegulatoryStep.EarlyWarning => "early warning (24 h)",
        RegulatoryStep.Notification => "incident notification (72 h)",
        _ => "final report (1 month)"
    };
}
