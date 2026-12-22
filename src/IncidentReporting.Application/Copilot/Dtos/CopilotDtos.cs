namespace IncidentReporting.Application.Copilot.Dtos;

public class CopilotMessageDto
{
    // "user" (the Engineer) or "assistant" (a previous answer)
    public string Role { get; set; } = "user";
    public string Content { get; set; } = string.Empty;
}

public class CopilotRequest
{
    // The whole conversation so far; the API keeps nothing between calls
    public List<CopilotMessageDto> Messages { get; set; } = new();
}

public class CopilotSourceDto
{
    // "incident" or "article"
    public string Type { get; set; } = string.Empty;
    public Guid Id { get; set; }
    public string Title { get; set; } = string.Empty;
}

public class CopilotReplyDto
{
    public string Answer { get; set; } = string.Empty;

    // "llm", or "unavailable" when no model is configured
    public string GeneratedBy { get; set; } = string.Empty;

    public string Model { get; set; } = string.Empty;

    // Read-only lookups the assistant made to answer
    public List<string> ToolsUsed { get; set; } = new();

    public List<CopilotSourceDto> Sources { get; set; } = new();

    // The report contains text aimed at the AI: answers deserve extra care
    public bool InjectionWarning { get; set; }
}

public class DraftDto
{
    // "reply" or "postmortem"
    public string Kind { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;

    // "llm" or "template"
    public string GeneratedBy { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
}
