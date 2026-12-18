using System.Text.RegularExpressions;
using IncidentReporting.Application.Common.Interfaces;
using IncidentReporting.Application.Common.Interfaces.Repositories;
using IncidentReporting.Application.Common.Models;
using IncidentReporting.Application.Common.Settings;
using IncidentReporting.Application.Insights.Dtos;
using IncidentReporting.Application.Knowledge;
using IncidentReporting.Domain.Entities;
using IncidentReporting.Domain.Enums;
using Microsoft.Extensions.Options;

namespace IncidentReporting.Application.Insights;

// Outside events pushed by n8n (provider outages, exploited vulnerabilities), matched against
// the company's technology watchlist and against incidents that mention them
public class ExternalSignalService
{
    private const int MaxSignalsPerBatch = 500;

    private readonly IExternalSignalRepository _signals;
    private readonly IN8nService _events;
    private readonly InsightsSettings _settings;

    public ExternalSignalService(IExternalSignalRepository signals, IN8nService events, IOptions<InsightsSettings> settings)
    {
        _signals = signals;
        _events = events;
        _settings = settings.Value;
    }

    public async Task<ApiResponse<ExternalSignalBatchResult>> IngestAsync(ExternalSignalBatchRequest request, CancellationToken cancellationToken = default)
    {
        var source = request.Source?.Trim() ?? string.Empty;
        if (source.Length is 0 or > 100 || !Enum.IsDefined(request.Kind) || request.Signals.Count > MaxSignalsPerBatch)
        {
            return new ApiResponse<ExternalSignalBatchResult>
            {
                Success = false,
                Message = "Invalid batch.",
                Errors = new List<string> { $"A source (1-100 characters), a known kind and at most {MaxSignalsPerBatch} signals are required." }
            };
        }

        var now = DateTime.UtcNow;
        var existing = (await _signals.GetBySourceAsync(source, request.Kind, cancellationToken))
            .ToDictionary(s => s.ExternalKey, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new ExternalSignalBatchResult();
        var created = new List<ExternalSignal>();

        foreach (var item in request.Signals)
        {
            var key = Truncate(item.ExternalKey?.Trim() ?? string.Empty, 200);
            if (key.Length == 0 || !seen.Add(key))
                continue;

            var components = string.Join(", ", item.Components.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()).Distinct());
            if (existing.TryGetValue(key, out var signal))
            {
                signal.Title = Truncate(item.Title.Trim(), 300);
                signal.Description = item.Description is null ? null : Truncate(item.Description.Trim(), 1000);
                signal.Severity = Truncate(item.Severity.Trim(), 50);
                signal.Url = item.Url is null ? null : Truncate(item.Url.Trim(), 500);
                signal.Components = Truncate(components, 1000);
                signal.ResolvedAtUtc = item.ResolvedAtUtc;
                signal.Relevant = IsRelevant(signal);
                signal.LastSeenAtUtc = now;
                result.Updated++;
            }
            else
            {
                signal = new ExternalSignal
                {
                    Id = Guid.NewGuid(),
                    Kind = request.Kind,
                    Source = source,
                    ExternalKey = key,
                    Title = Truncate(item.Title.Trim(), 300),
                    Description = item.Description is null ? null : Truncate(item.Description.Trim(), 1000),
                    Severity = Truncate(item.Severity.Trim(), 50),
                    Url = item.Url is null ? null : Truncate(item.Url.Trim(), 500),
                    Components = Truncate(components, 1000),
                    StartedAtUtc = item.StartedAtUtc ?? now,
                    ResolvedAtUtc = item.ResolvedAtUtc,
                    FirstSeenAtUtc = now,
                    LastSeenAtUtc = now
                };
                signal.Relevant = IsRelevant(signal);
                await _signals.AddAsync(signal, cancellationToken);
                created.Add(signal);
                result.Created++;
            }
        }

        // Whatever the source no longer lists is over
        if (request.ReplaceActive)
        {
            foreach (var signal in existing.Values.Where(s => s.ResolvedAtUtc is null && !seen.Contains(s.ExternalKey)))
            {
                signal.ResolvedAtUtc = now;
                result.Resolved++;
            }
        }

        await _signals.SaveChangesAsync(cancellationToken);

        // Only what concerns the company is announced; everything is visible on the Insights page
        foreach (var signal in created.Where(s => s.Relevant && s.ResolvedAtUtc is null))
        {
            await _events.NotifyExternalSignalAsync(ToDto(signal), cancellationToken);
            result.Alerted++;
        }

        return new ApiResponse<ExternalSignalBatchResult> { Success = true, Message = "Signals recorded.", Data = result };
    }

    public async Task<WatchDto> GetWatchAsync(CancellationToken cancellationToken = default)
    {
        var signals = await _signals.GetWatchListAsync(DateTime.UtcNow.AddDays(-30), cancellationToken);
        return new WatchDto
        {
            ProviderIncidents = signals.Where(s => s.Kind == ExternalSignalKind.ProviderStatus)
                .OrderByDescending(s => s.Relevant).ThenByDescending(s => s.StartedAtUtc).Take(50).Select(ToDto).ToList(),
            Vulnerabilities = signals.Where(s => s.Kind == ExternalSignalKind.Vulnerability)
                .OrderByDescending(s => s.Relevant).ThenByDescending(s => s.StartedAtUtc).Take(50).Select(ToDto).ToList(),
            TechnologyWatchlist = Watchlist().ToList()
        };
    }

    // Outside events active around the report that name the provider, a component or a product it mentions
    public async Task<List<ExternalSignalDto>> GetRelatedAsync(Incident incident, CancellationToken cancellationToken = default)
    {
        var signals = await _signals.GetActiveBetweenAsync(incident.CreatedAtUtc.AddHours(-2), incident.CreatedAtUtc.AddHours(1), cancellationToken);
        var text = TextTokenizer.Normalize($"{incident.Title} {incident.Description}");

        return signals
            .Where(s => Terms(s).Any(term => Mentions(text, term)))
            .OrderByDescending(s => s.Relevant).ThenByDescending(s => s.StartedAtUtc)
            .Take(5)
            .Select(ToDto)
            .ToList();
    }

    private bool IsRelevant(ExternalSignal signal)
    {
        var text = TextTokenizer.Normalize($"{signal.Source} {signal.Title} {signal.Components}");
        return Watchlist().Any(term => Mentions(text, TextTokenizer.Normalize(term)));
    }

    private IEnumerable<string> Watchlist() => _settings.Terms();

    // The provider name, then components / vendor / product
    private static IEnumerable<string> Terms(ExternalSignal signal)
    {
        var terms = new List<string>();
        if (signal.Kind == ExternalSignalKind.ProviderStatus)
            terms.Add(signal.Source);
        terms.AddRange(signal.Components.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return terms.Select(TextTokenizer.Normalize).Where(t => t.Length >= 3);
    }

    // Whole words only, so "git" does not match "digital"
    private static bool Mentions(string normalizedText, string normalizedTerm) =>
        normalizedTerm.Length > 0 &&
        Regex.IsMatch(normalizedText, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(normalizedTerm)}(?![\p{{L}}\p{{N}}])");

    public static ExternalSignalDto ToDto(ExternalSignal signal) => new()
    {
        Id = signal.Id,
        Kind = signal.Kind,
        Source = signal.Source,
        ExternalKey = signal.ExternalKey,
        Title = signal.Title,
        Description = signal.Description,
        Severity = signal.Severity,
        Url = signal.Url,
        Components = signal.Components.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
        Relevant = signal.Relevant,
        StartedAtUtc = signal.StartedAtUtc,
        ResolvedAtUtc = signal.ResolvedAtUtc
    };

    private static string Truncate(string text, int max) => text.Length > max ? text[..max] : text;
}
