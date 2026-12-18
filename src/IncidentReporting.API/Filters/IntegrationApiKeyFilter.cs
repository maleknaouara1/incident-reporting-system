using System.Security.Cryptography;
using System.Text;
using IncidentReporting.Application.Common.Settings;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;

namespace IncidentReporting.API.Filters;

// Calls from n8n carry X-Integration-Key; the endpoints are off until a key is configured
public class IntegrationApiKeyFilter : IAsyncActionFilter
{
    public const string HeaderName = "X-Integration-Key";

    private readonly IntegrationSettings _settings;
    private readonly ILogger<IntegrationApiKeyFilter> _logger;

    public IntegrationApiKeyFilter(IOptions<IntegrationSettings> settings, ILogger<IntegrationApiKeyFilter> logger)
    {
        _settings = settings.Value;
        _logger = logger;
    }

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (string.IsNullOrWhiteSpace(_settings.ApiKey))
        {
            context.Result = new StatusCodeResult(StatusCodes.Status503ServiceUnavailable);
            return;
        }

        var provided = Encoding.UTF8.GetBytes(context.HttpContext.Request.Headers[HeaderName].ToString());
        var expected = Encoding.UTF8.GetBytes(_settings.ApiKey);
        if (provided.Length != expected.Length || !CryptographicOperations.FixedTimeEquals(provided, expected))
        {
            _logger.LogWarning("Integration request rejected: invalid or missing {Header}.", HeaderName);
            context.Result = new UnauthorizedResult();
            return;
        }

        await next();
    }
}
