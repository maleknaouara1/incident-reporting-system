namespace IncidentReporting.Application.Common.Settings;

// Any OpenAI-compatible endpoint works: OpenAI, Azure OpenAI (v1 API), Mistral, Groq,
// or a local model through Ollama (Endpoint http://localhost:11434/v1, ApiKey "ollama").
public class AiSettings
{
    public const string SectionName = "Ai";

    public string ApiKey { get; set; } = string.Empty;

    public string Model { get; set; } = "gpt-4o-mini";

    // Base URL of the API (the older full ".../chat/completions" form is still accepted)
    public string Endpoint { get; set; } = "https://api.openai.com/v1";

    // Empty = use the built-in local embeddings (no data leaves the server)
    public string EmbeddingModel { get; set; } = string.Empty;

    // true = no external model at all: rules for triage, local embeddings, extractive suggestions
    public bool IsMockEnabled { get; set; } = true;

    public int TimeoutSeconds { get; set; } = 20;

    public bool UseChatModel => !IsMockEnabled && !string.IsNullOrWhiteSpace(ApiKey);

    public bool UseEmbeddingModel => UseChatModel && !string.IsNullOrWhiteSpace(EmbeddingModel);

    public string BaseUrl
    {
        get
        {
            var url = Endpoint.Trim().TrimEnd('/');
            const string legacySuffix = "/chat/completions";
            return url.EndsWith(legacySuffix, StringComparison.OrdinalIgnoreCase) ? url[..^legacySuffix.Length] : url;
        }
    }

    // Short name written to the AI decision log
    public string ProviderName
    {
        get
        {
            var url = BaseUrl.ToLowerInvariant();
            if (url.Contains("api.openai.com")) return "openai";
            if (url.Contains(":11434")) return "ollama";
            if (url.Contains("openai.azure.com")) return "azure-openai";
            return "openai-compatible";
        }
    }
}
