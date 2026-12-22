using System.Security.Claims;
using IncidentReporting.API.Mcp;
using IncidentReporting.Application.Common.Settings;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace IncidentReporting.IntegrationTests;

public class McpAuthenticationTests
{
    private sealed class Monitor : IOptionsMonitor<AuthenticationSchemeOptions>
    {
        public AuthenticationSchemeOptions CurrentValue { get; } = new();
        public AuthenticationSchemeOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<AuthenticationSchemeOptions, string?> listener) => null;
    }

    private static async Task<AuthenticateResult> AuthenticateAsync(McpSettings settings, Action<HttpRequest> setup)
    {
        var handler = new McpApiKeyAuthenticationHandler(new Monitor(), NullLoggerFactory.Instance, System.Text.Encodings.Web.UrlEncoder.Default, Options.Create(settings));
        var context = new DefaultHttpContext();
        setup(context.Request);
        await handler.InitializeAsync(new AuthenticationScheme(McpApiKeyAuthenticationHandler.SchemeName, null, typeof(McpApiKeyAuthenticationHandler)), context);
        return await handler.AuthenticateAsync();
    }

    private static readonly McpSettings Enabled = new() { Enabled = true, ApiKey = "a-long-random-mcp-key" };

    [Fact]
    public async Task TheRightKeyGivesAReadOnlyEngineerIdentity()
    {
        var bearer = await AuthenticateAsync(Enabled, r => r.Headers.Authorization = "Bearer a-long-random-mcp-key");
        var header = await AuthenticateAsync(Enabled, r => r.Headers["X-MCP-Key"] = "a-long-random-mcp-key");

        Assert.True(bearer.Succeeded);
        Assert.True(header.Succeeded);
        Assert.Equal("Engineer", bearer.Principal!.FindFirstValue(ClaimTypes.Role));
        Assert.Equal(McpApiKeyAuthenticationHandler.ClientName, bearer.Principal.Identity!.Name);
    }

    [Fact]
    public async Task AWrongKeyNoKeyOrADisabledServerIsRefused()
    {
        Assert.False((await AuthenticateAsync(Enabled, r => r.Headers.Authorization = "Bearer wrong")).Succeeded);
        Assert.False((await AuthenticateAsync(Enabled, _ => { })).Succeeded);
        Assert.False((await AuthenticateAsync(new McpSettings { Enabled = false, ApiKey = "a-long-random-mcp-key" },
            r => r.Headers.Authorization = "Bearer a-long-random-mcp-key")).Succeeded);
        Assert.False((await AuthenticateAsync(new McpSettings { Enabled = true, ApiKey = "" }, r => r.Headers.Authorization = "Bearer ")).Succeeded);
    }
}
