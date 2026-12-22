using System.Text;
using IncidentReporting.Application.Common.Interfaces.Repositories;
using IncidentReporting.Application.Common.Models;
using IncidentReporting.Application.Copilot.Dtos;
using IncidentReporting.Domain.Entities;
using IncidentReporting.Domain.Enums;

namespace IncidentReporting.Application.Copilot;

// Engineer assistant on one incident: answers questions, drafts a reply to the reporter and a
// post-mortem. It never acts: everything it writes is shown to a person who decides.
public class CopilotService
{
    public const int MaxMessages = 20;
    public const int MaxMessageLength = 2000;

    private readonly IncidentContextBuilder _context;
    private readonly ICopilotModel _model;
    private readonly IAiDecisionLogRepository _decisions;

    public CopilotService(IncidentContextBuilder context, ICopilotModel model, IAiDecisionLogRepository decisions)
    {
        _context = context;
        _model = model;
        _decisions = decisions;
    }

    public async Task<ApiResponse<CopilotReplyDto>> AskAsync(Guid incidentId, CopilotRequest request, CancellationToken cancellationToken = default)
    {
        var messages = request.Messages
            .Where(m => !string.IsNullOrWhiteSpace(m.Content))
            .Select(m => new CopilotMessageDto { Role = m.Role == "assistant" ? "assistant" : "user", Content = m.Content.Trim() })
            .ToList();

        if (messages.Count == 0 || messages[^1].Role != "user" || messages.Count > MaxMessages || messages.Any(m => m.Content.Length > MaxMessageLength))
        {
            return new ApiResponse<CopilotReplyDto>
            {
                Success = false,
                Message = "Invalid conversation.",
                Errors = new List<string> { $"End with a question, at most {MaxMessages} messages of {MaxMessageLength} characters." }
            };
        }

        var facts = await _context.BuildAsync(incidentId, cancellationToken);
        if (facts is null)
            return NotFound<CopilotReplyDto>();

        var warning = IncidentContextBuilder.HasInjection(facts);
        if (!_model.IsAvailable)
        {
            return Ok(new CopilotReplyDto
            {
                Answer = "The assistant needs an AI model (see \"Assistant IA\" in deploy/README.md). The reply and post-mortem drafts below work without one.",
                GeneratedBy = "unavailable",
                InjectionWarning = warning
            });
        }

        var answer = await _model.AskAsync(facts, messages, cancellationToken);
        await LogAsync(facts.Incident, AiDecisionKind.Copilot, answer.Provider, answer.Model, answer.LatencyMs, warning, cancellationToken);

        return Ok(new CopilotReplyDto
        {
            Answer = answer.Answer,
            GeneratedBy = "llm",
            Model = answer.Model,
            ToolsUsed = answer.ToolsUsed.ToList(),
            Sources = answer.Sources.ToList(),
            InjectionWarning = warning
        });
    }

    // A message to the reporter about where things stand
    public async Task<ApiResponse<DraftDto>> DraftReplyAsync(Guid incidentId, CancellationToken cancellationToken = default)
    {
        var facts = await _context.BuildAsync(incidentId, cancellationToken);
        if (facts is null)
            return NotFound<DraftDto>();

        var title = $"Update on incident #{facts.Reference}";
        var written = IncidentContextBuilder.HasInjection(facts) ? null : await _model.WriteAsync(facts,
            "Write a short, friendly update to the person who reported this incident, in the language of the report. " +
            "Say where things stand (status, who handles it, what was found or done, what happens next) using only the facts given. " +
            "No promises of dates that are not in the facts, no internal jargon, no names of internal servers. 4 to 6 sentences, no greeting signature.",
            cancellationToken);

        var draft = written is { } w
            ? new DraftDto { Kind = "reply", Title = title, Content = w.Text, GeneratedBy = "llm", Model = w.Model }
            : new DraftDto { Kind = "reply", Title = title, Content = TemplateReply(facts), GeneratedBy = "template" };

        if (written is { } logged)
            await LogAsync(facts.Incident, AiDecisionKind.Draft, "reply", logged.Model, logged.LatencyMs, false, cancellationToken);
        return Ok(draft);
    }

    // A post-mortem: facts computed here, narrative written by the model when there is one
    public async Task<ApiResponse<DraftDto>> DraftPostmortemAsync(Guid incidentId, CancellationToken cancellationToken = default)
    {
        var facts = await _context.BuildAsync(incidentId, cancellationToken);
        if (facts is null)
            return NotFound<DraftDto>();

        var i = facts.Incident;
        if (i.Status is not (IncidentStatus.Resolved or IncidentStatus.Closed))
        {
            return new ApiResponse<DraftDto>
            {
                Success = false,
                Message = "A post-mortem is written once the incident is resolved.",
                Errors = new List<string> { "Resolve the incident first." }
            };
        }

        var written = IncidentContextBuilder.HasInjection(facts) ? null : await _model.WriteAsync(facts,
            "Write the analysis sections of a blameless post-mortem for this incident, using only the facts given, in the language of the report. " +
            "Exactly three markdown sections: '## Root cause', '## What went well', '## What to improve' (each 2-4 bullet points). " +
            "Where the facts do not say, write 'To be completed by the team.' Do not invent causes, people or numbers.",
            cancellationToken);

        var content = new StringBuilder();
        content.AppendLine($"# Post-mortem: {i.Title}");
        content.AppendLine();
        content.AppendLine("## Summary");
        content.AppendLine($"- Incident #{facts.Reference}, {i.Priority} priority, {i.Category}{(i.IsMajor ? $", major incident grouping {facts.GroupedReports} reports" : "")}.");
        content.AppendLine($"- Reported {i.CreatedAtUtc:yyyy-MM-dd HH:mm} UTC, resolved {i.ResolvedAtUtc:yyyy-MM-dd HH:mm} UTC ({Duration(facts.TimeToResolve)}).");
        if (facts.Sla is { } sla)
            content.AppendLine($"- SLA: response {(sla.ResponseBreached ? "missed" : "met")}, resolution {(sla.ResolutionBreached ? "missed" : "met")}.");
        content.AppendLine($"- Handled by {facts.AssigneeName ?? "nobody (unassigned)"}.");
        content.AppendLine();
        content.AppendLine("## Timeline (UTC)");
        facts.Timeline.ForEach(t => content.AppendLine($"- {t.AtUtc:yyyy-MM-dd HH:mm} {t.Text}"));
        content.AppendLine();
        content.AppendLine("## Resolution");
        content.AppendLine(string.IsNullOrWhiteSpace(i.ResolutionNotes) ? "To be completed by the team." : i.ResolutionNotes);
        content.AppendLine();
        content.AppendLine(written?.Text.Trim() ?? "## Root cause\nTo be completed by the team.\n\n## What went well\nTo be completed by the team.\n\n## What to improve\nTo be completed by the team.");
        content.AppendLine();
        content.AppendLine("## Action items");
        content.AppendLine("- [ ] To be completed by the team (owner, due date).");

        if (written is { } logged)
            await LogAsync(i, AiDecisionKind.Draft, "postmortem", logged.Model, logged.LatencyMs, false, cancellationToken);

        return Ok(new DraftDto
        {
            Kind = "postmortem",
            Title = $"Post-mortem: {Truncate(i.Title, 180)}",
            Content = content.ToString().Trim(),
            GeneratedBy = written is null ? "template" : "llm",
            Model = written?.Model ?? string.Empty
        });
    }

    public static string TemplateReply(IncidentFacts facts)
    {
        var i = facts.Incident;
        var handler = facts.AssigneeName is null ? "It will be assigned to an engineer shortly." : $"{facts.AssigneeName} is handling it.";
        var wider = i.ParentIncidentId is not null ? " Several people reported the same problem: it is handled as one major incident, and your report will be resolved with it." : "";
        return i.Status switch
        {
            IncidentStatus.Resolved or IncidentStatus.Closed =>
                $"Hello,\n\nYour incident #{facts.Reference} \"{i.Title}\" has been resolved." +
                (string.IsNullOrWhiteSpace(i.ResolutionNotes) ? "" : $" What was done: {i.ResolutionNotes}") +
                "\n\nIf the problem is still there, just reply and we will look again.",
            IncidentStatus.InProgress =>
                $"Hello,\n\nWe are working on your incident #{facts.Reference} \"{i.Title}\". {handler}{wider}\n\nWe will let you know as soon as it is fixed.",
            _ =>
                $"Hello,\n\nWe received your incident #{facts.Reference} \"{i.Title}\" ({i.Priority} priority). {handler}{wider}\n\nWe will keep you informed."
        };
    }

    private async Task LogAsync(Incident incident, AiDecisionKind kind, string provider, string model, int latencyMs, bool injection, CancellationToken cancellationToken)
    {
        await _decisions.AddAsync(new AiDecisionLog
        {
            Id = Guid.NewGuid(),
            IncidentId = incident.Id,
            Kind = kind,
            Provider = provider,
            Model = model,
            PromptVersion = kind == AiDecisionKind.Copilot ? "copilot-v1" : "draft-v1",
            LatencyMs = latencyMs,
            InjectionSuspected = injection,
            CreatedAtUtc = DateTime.UtcNow
        }, cancellationToken);
    }

    private static string Duration(TimeSpan? span) => span is not { } s ? "unknown duration"
        : s.TotalHours < 1 ? $"{Math.Max(1, (int)s.TotalMinutes)} min"
        : s.TotalDays < 1 ? $"{s.TotalHours:0.#} h"
        : $"{s.TotalDays:0.#} days";

    private static string Truncate(string text, int max) => text.Length > max ? text[..max] : text;

    private static ApiResponse<T> Ok<T>(T data) => new() { Success = true, Message = "Done.", Data = data };

    private static ApiResponse<T> NotFound<T>() => new()
    {
        Success = false,
        Message = "Incident not found.",
        Errors = new List<string> { "No incident exists with the provided id." }
    };
}
