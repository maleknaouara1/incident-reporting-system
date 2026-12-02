using System.ClientModel;
using IncidentReporting.Application.Common.Settings;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using OpenAI;

namespace IncidentReporting.Infrastructure.AI;

// Chat and embedding clients for the configured OpenAI-compatible endpoint, created once.
// Null when no model is configured: callers then use rules, local embeddings and extractive answers.
public sealed class AiClientFactory
{
    private readonly Lazy<IChatClient?> _chatClient;
    private readonly Lazy<IEmbeddingGenerator<string, Embedding<float>>?> _embeddingGenerator;

    public AiClientFactory(IOptions<AiSettings> options)
    {
        var settings = options.Value;
        var client = new Lazy<OpenAIClient>(() => new OpenAIClient(
            new ApiKeyCredential(settings.ApiKey),
            new OpenAIClientOptions
            {
                Endpoint = new Uri(settings.BaseUrl),
                NetworkTimeout = TimeSpan.FromSeconds(Math.Clamp(settings.TimeoutSeconds, 5, 120))
            }));

        _chatClient = new(() => settings.UseChatModel
            ? client.Value.GetChatClient(settings.Model).AsIChatClient()
            : null);

        _embeddingGenerator = new(() => settings.UseEmbeddingModel
            ? client.Value.GetEmbeddingClient(settings.EmbeddingModel).AsIEmbeddingGenerator()
            : null);
    }

    public IChatClient? ChatClient => _chatClient.Value;

    public IEmbeddingGenerator<string, Embedding<float>>? EmbeddingGenerator => _embeddingGenerator.Value;
}
