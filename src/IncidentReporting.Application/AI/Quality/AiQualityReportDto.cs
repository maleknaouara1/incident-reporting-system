using IncidentReporting.Domain.Enums;

namespace IncidentReporting.Application.AI.Quality;

public class AiQualityReportDto
{
    public DateTime SinceUtc { get; set; }

    public int TriageDecisions { get; set; }

    // Share of triage decisions people kept as is (category and priority not changed)
    public double? TriageAcceptanceRate { get; set; }

    public int CategoryOverrides { get; set; }

    public int PriorityOverrides { get; set; }

    public int FallbackDecisions { get; set; }

    public int InjectionSuspected { get; set; }

    public int Suggestions { get; set; }

    public int HelpfulSuggestions { get; set; }

    public int UnhelpfulSuggestions { get; set; }

    public List<AiProviderUsageDto> Providers { get; set; } = new();

    public List<AiCategoryAccuracyDto> Categories { get; set; } = new();
}

public class AiProviderUsageDto
{
    public string Provider { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public int Decisions { get; set; }
    public double AverageLatencyMs { get; set; }
}

public class AiCategoryAccuracyDto
{
    public IncidentCategory Category { get; set; }

    // Decisions where the AI suggested this category
    public int Suggested { get; set; }

    // ...and people kept it
    public int Kept { get; set; }
}
