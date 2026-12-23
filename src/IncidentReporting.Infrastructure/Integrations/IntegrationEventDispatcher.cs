using IncidentReporting.Application.Telemetry;
using System.Net.Http.Headers;
using System.Text;
using IncidentReporting.Application.Common.Interfaces.Repositories;
using IncidentReporting.Application.Common.Settings;
using IncidentReporting.Domain.Entities;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace IncidentReporting.Infrastructure.Integrations;

// Delivers due outbox events to the n8n webhook: signed, at least once, with exponential backoff
public class IntegrationEventDispatcher
{
    public const int BatchSize = 20;
    private static readonly TimeSpan FirstRetryDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromHours(1);

    private readonly HttpClient _http;
    private readonly IIntegrationEventRepository _events;
    private readonly N8nSettings _settings;
    private readonly ILogger<IntegrationEventDispatcher> _logger;
    private readonly TimeProvider _clock;

    public IntegrationEventDispatcher(
        HttpClient http,
        IIntegrationEventRepository events,
        IOptions<N8nSettings> settings,
        ILogger<IntegrationEventDispatcher> logger,
        TimeProvider? clock = null)
    {
        _http = http;
        _events = events;
        _settings = settings.Value;
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
    }

    // Returns the number of events delivered
    public async Task<int> DispatchDueAsync(CancellationToken cancellationToken = default)
    {
        if (!_settings.IsEnabled || string.IsNullOrWhiteSpace(_settings.WebhookUrl))
            return 0;

        if (string.IsNullOrWhiteSpace(_settings.SigningSecret))
        {
            // Unsigned events could be forged by anyone who finds the webhook URL
            _logger.LogError("n8n is enabled but n8n:SigningSecret is empty; events are kept and not sent.");
            return 0;
        }

        var now = _clock.GetUtcNow().UtcDateTime;
        var due = await _events.GetDueAsync(now, BatchSize, cancellationToken);
        var delivered = 0;

        foreach (var integrationEvent in due)
        {
            if (await DeliverAsync(integrationEvent, cancellationToken))
                delivered++;
        }

        return delivered;
    }

    private async Task<bool> DeliverAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow();
        integrationEvent.Attempts++;

        try
        {
            var timestamp = now.ToUnixTimeSeconds();
            using var request = new HttpRequestMessage(HttpMethod.Post, _settings.WebhookUrl)
            {
                Content = new StringContent(integrationEvent.PayloadJson, Encoding.UTF8, "application/json")
            };
            request.Headers.Add(WebhookSigner.EventIdHeader, integrationEvent.Id.ToString());
            request.Headers.Add(WebhookSigner.EventTypeHeader, integrationEvent.Type);
            request.Headers.Add(WebhookSigner.TimestampHeader, timestamp.ToString());
            request.Headers.Add(WebhookSigner.SignatureHeader, WebhookSigner.Sign(_settings.SigningSecret, timestamp, integrationEvent.PayloadJson));
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("IncidentReporting", "1.0"));

            using var response = await _http.SendAsync(request, cancellationToken);
            integrationEvent.LastStatusCode = (int)response.StatusCode;

            if (response.IsSuccessStatusCode)
            {
                integrationEvent.DeliveredAtUtc = now.UtcDateTime;
                AppMetrics.EventDeliveries.Add(1, AppMetrics.Tag("result", "delivered"));
                integrationEvent.LastError = null;
                await _events.UpdateAsync(integrationEvent, cancellationToken);
                return true;
            }

            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            await FailAsync(integrationEvent, $"HTTP {(int)response.StatusCode}: {Truncate(body, 300)}", now.UtcDateTime, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            integrationEvent.LastStatusCode = null;
            await FailAsync(integrationEvent, Truncate(ex.Message, 300), now.UtcDateTime, cancellationToken);
        }

        return false;
    }

    private async Task FailAsync(IntegrationEvent integrationEvent, string error, DateTime now, CancellationToken cancellationToken)
    {
        integrationEvent.LastError = error;
        AppMetrics.EventDeliveries.Add(1, AppMetrics.Tag("result", "failed"));
        if (integrationEvent.Attempts >= Math.Max(1, _settings.MaxAttempts))
        {
            integrationEvent.FailedAtUtc = now;
            _logger.LogError("Event {EventId} ({Type}) could not be delivered after {Attempts} attempts: {Error}",
                integrationEvent.Id, integrationEvent.Type, integrationEvent.Attempts, error);
        }
        else
        {
            integrationEvent.NextAttemptAtUtc = now + RetryDelay(integrationEvent.Attempts);
            _logger.LogWarning("Event {EventId} ({Type}) delivery failed (attempt {Attempts}), retry at {NextAttempt}: {Error}",
                integrationEvent.Id, integrationEvent.Type, integrationEvent.Attempts, integrationEvent.NextAttemptAtUtc, error);
        }

        await _events.UpdateAsync(integrationEvent, cancellationToken);
    }

    // 30 s, 1 min, 2 min, 4 min... capped at 1 hour
    public static TimeSpan RetryDelay(int attempts)
    {
        var seconds = FirstRetryDelay.TotalSeconds * Math.Pow(2, Math.Max(0, attempts - 1));
        return TimeSpan.FromSeconds(Math.Min(seconds, MaxRetryDelay.TotalSeconds));
    }

    private static string Truncate(string text, int max) => text.Length > max ? text[..max] : text;
}
