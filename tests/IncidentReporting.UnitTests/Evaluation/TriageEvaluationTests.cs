using System.Text.Json;
using System.Text.Json.Serialization;
using IncidentReporting.Application.AI;
using IncidentReporting.Domain.Enums;
using IncidentReporting.Infrastructure.AI;
using Xunit;
using Xunit.Abstractions;

namespace IncidentReporting.UnitTests.Evaluation;

// Measures triage quality on labelled French/English reports. Run in CI against the rules,
// so a change of keywords cannot silently lower accuracy; the same set can score a model
// (see deploy/README.md) before switching to it.
public class TriageEvaluationTests
{
    // Baselines measured on the rules; raise them when the rules improve, never lower them silently
    private const double MinIncidentAccuracy = 0.95;
    private const double MinCategoryAccuracy = 0.9;
    private const double MinPriorityWithinOneLevel = 0.95;

    private readonly ITestOutputHelper _output;

    public TriageEvaluationTests(ITestOutputHelper output) => _output = output;

    public sealed record Case(string Title, string Description, bool IsIncident, IncidentCategory Category, IncidentPriority Priority);

    public sealed record Report(int Cases, double IncidentAccuracy, double CategoryAccuracy, double PriorityExact, double PriorityWithinOne, List<string> Misses);

    public static List<Case> LoadCases()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Evaluation", "triage-golden-set.json");
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, Converters = { new JsonStringEnumConverter() } };
        return JsonSerializer.Deserialize<List<Case>>(File.ReadAllText(path), options)!;
    }

    public static async Task<Report> EvaluateAsync(IAiIncidentAnalyzer analyzer, IReadOnlyList<Case> cases)
    {
        int incident = 0, category = 0, priority = 0, priorityNear = 0, incidents = 0;
        var misses = new List<string>();

        foreach (var c in cases)
        {
            var result = await analyzer.AnalyzeIncidentAsync(c.Title, c.Description);
            if (result.IsIncident == c.IsIncident) incident++;
            else misses.Add($"isIncident  {c.Title}: expected {c.IsIncident}");

            // Category and priority only matter for real incidents
            if (!c.IsIncident) continue;
            incidents++;
            if (result.SuggestedCategory == c.Category) category++;
            else misses.Add($"category    {c.Title}: expected {c.Category}, got {result.SuggestedCategory}");
            if (result.SuggestedPriority == c.Priority) priority++;
            if (Math.Abs((int)result.SuggestedPriority - (int)c.Priority) <= 1) priorityNear++;
            else misses.Add($"priority    {c.Title}: expected {c.Priority}, got {result.SuggestedPriority}");
        }

        return new Report(cases.Count,
            Math.Round((double)incident / cases.Count, 3),
            Math.Round((double)category / incidents, 3),
            Math.Round((double)priority / incidents, 3),
            Math.Round((double)priorityNear / incidents, 3),
            misses);
    }

    [Fact]
    public async Task RuleBasedTriageMeetsTheBaseline()
    {
        var cases = LoadCases();
        Assert.True(cases.Count >= 50);

        var report = await EvaluateAsync(new RuleBasedIncidentAnalyzer(), cases);

        _output.WriteLine($"cases={report.Cases} incident={report.IncidentAccuracy} category={report.CategoryAccuracy} " +
                          $"priorityExact={report.PriorityExact} priorityWithinOne={report.PriorityWithinOne}");
        report.Misses.ForEach(_output.WriteLine);

        Assert.True(report.IncidentAccuracy >= MinIncidentAccuracy, $"isIncident accuracy {report.IncidentAccuracy}");
        Assert.True(report.CategoryAccuracy >= MinCategoryAccuracy, $"category accuracy {report.CategoryAccuracy}");
        Assert.True(report.PriorityWithinOne >= MinPriorityWithinOneLevel, $"priority within one level {report.PriorityWithinOne}");
    }
}
