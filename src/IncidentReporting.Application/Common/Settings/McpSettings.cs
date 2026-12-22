namespace IncidentReporting.Application.Common.Settings;

// Model Context Protocol server: lets an AI assistant (Claude Desktop / Code...) read incidents
public class McpSettings
{
    public const string SectionName = "Mcp";

    public bool Enabled { get; set; }

    // Sent as "Authorization: Bearer <key>" or "X-MCP-Key: <key>"; openssl rand -hex 32
    public string ApiKey { get; set; } = string.Empty;
}
