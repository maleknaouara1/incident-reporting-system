using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using IncidentReporting.Application.Common.Settings;
using IncidentReporting.Domain.Enums;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace IncidentReporting.API.Mcp;

// Authenticates MCP clients by API key. The client acts as a read-only Engineer: the MCP server
// only exposes read tools, so the role gives visibility, never the power to change anything.
public class McpApiKeyAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public const string SchemeName = "McpKey";
    public const string ClientName = "mcp-client";

    private readonly McpSettings _mcp;

    public McpApiKeyAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        IOptions<McpSettings> mcp)
        : base(options, logger, encoder)
    {
        _mcp = mcp.Value;
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!_mcp.Enabled || string.IsNullOrWhiteSpace(_mcp.ApiKey))
            return Task.FromResult(AuthenticateResult.Fail("MCP is disabled."));

        var header = Request.Headers.Authorization.ToString();
        var provided = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            ? header["Bearer ".Length..].Trim()
            : Request.Headers["X-MCP-Key"].ToString();

        var a = Encoding.UTF8.GetBytes(provided);
        var b = Encoding.UTF8.GetBytes(_mcp.ApiKey);
        if (a.Length != b.Length || !CryptographicOperations.FixedTimeEquals(a, b))
            return Task.FromResult(AuthenticateResult.Fail("Invalid MCP key."));

        var identity = new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, Guid.Empty.ToString()),
            new Claim(ClaimTypes.Name, ClientName),
            new Claim(ClaimTypes.Role, UserRole.Engineer.ToString())
        }, SchemeName);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }
}
