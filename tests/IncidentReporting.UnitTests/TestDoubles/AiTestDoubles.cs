using System.Runtime.CompilerServices;
using IncidentReporting.Application.AI.Quality;
using IncidentReporting.Application.Common.Interfaces;
using IncidentReporting.Application.Common.Interfaces.Repositories;
using IncidentReporting.Application.Incidents.Dtos;
using IncidentReporting.Application.Knowledge;
using IncidentReporting.Domain.Entities;
using IncidentReporting.Domain.Enums;
using Microsoft.Extensions.AI;

namespace IncidentReporting.UnitTests.TestDoubles;

// A chat model that answers with a fixed text (or throws) and records what it was sent
public sealed class ScriptedChatClient : IChatClient
{
    private readonly Func<string> _answer;

    public ScriptedChatClient(string answer) : this(() => answer) { }

    public ScriptedChatClient(Func<string> answer) => _answer = answer;

    public List<List<ChatMessage>> Calls { get; } = new();

    public string LastUserMessage => Calls[^1].Last(m => m.Role == ChatRole.User).Text;

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        Calls.Add(messages.ToList());
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, _answer())));
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask;
        yield break;
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose() { }
}

public sealed class FixedCurrentUser : ICurrentUserService
{
    public FixedCurrentUser(Guid userId, UserRole role)
    {
        UserId = userId;
        Role = role;
    }

    public Guid UserId { get; set; }
    public string Email => "user@example.test";
    public UserRole Role { get; set; }
    public bool IsAuthenticated => true;
}

public sealed class InMemoryDecisionLogs : IAiDecisionLogRepository
{
    public List<AiDecisionLog> Logs { get; } = new();

    public Task AddAsync(AiDecisionLog log, CancellationToken cancellationToken = default)
    {
        Logs.Add(log);
        return Task.CompletedTask;
    }

    public Task<AiDecisionLog?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        Task.FromResult(Logs.FirstOrDefault(l => l.Id == id));

    public Task<AiDecisionLog?> GetLatestAsync(Guid incidentId, AiDecisionKind kind, CancellationToken cancellationToken = default) =>
        Task.FromResult(Logs.Where(l => l.IncidentId == incidentId && l.Kind == kind).OrderByDescending(l => l.CreatedAtUtc).FirstOrDefault());

    public Task UpdateAsync(AiDecisionLog log, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<AiQualityReportDto> GetQualityReportAsync(DateTime sinceUtc, CancellationToken cancellationToken = default) =>
        Task.FromResult(new AiQualityReportDto());
}

public sealed class SimpleIncidentRepository : IIncidentRepository
{
    public List<Incident> Items { get; } = new();

    public Task<Incident> AddAsync(Incident incident, CancellationToken cancellationToken = default)
    {
        Items.Add(incident);
        return Task.FromResult(incident);
    }

    public Task<Incident?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        Task.FromResult(Items.FirstOrDefault(i => i.Id == id));

    public Task<List<Incident>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult(Items.ToList());

    public Task<(List<Incident> Items, int TotalCount)> GetPagedAsync(GetIncidentsRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult((Items.ToList(), Items.Count));

    public Task<Incident> UpdateAsync(Incident incident, CancellationToken cancellationToken = default) => Task.FromResult(incident);

    public Task<List<IncidentHistory>> GetHistoryByIncidentIdAsync(Guid incidentId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Items.First(i => i.Id == incidentId).Histories.ToList());

    public Task<Incident?> GetBySourceMessageIdAsync(string sourceMessageId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Items.FirstOrDefault(i => i.SourceMessageId == sourceMessageId));

    public Task<List<Incident>> GetOpenAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Items.Where(i => i.Status is not (IncidentStatus.Resolved or IncidentStatus.Closed)).ToList());

    public Task<List<Incident>> GetCreatedBetweenAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default) =>
        Task.FromResult(Items.Where(i => i.CreatedAtUtc >= fromUtc && i.CreatedAtUtc < toUtc).ToList());

    public Task<List<Incident>> GetResolvedBetweenAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default) =>
        Task.FromResult(Items.Where(i => i.ResolvedAtUtc >= fromUtc && i.ResolvedAtUtc < toUtc).ToList());

    public Task<List<Incident>> GetChildrenAsync(Guid parentIncidentId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Items.Where(i => i.ParentIncidentId == parentIncidentId).ToList());

    public Task<int> CountCreatedSinceAsync(DateTime sinceUtc, CancellationToken cancellationToken = default) =>
        Task.FromResult(Items.Count(i => i.CreatedAtUtc >= sinceUtc));

    public Task<int> CountResolvedSinceAsync(DateTime sinceUtc, CancellationToken cancellationToken = default) =>
        Task.FromResult(Items.Count(i => i.ResolvedAtUtc >= sinceUtc));

    public Task<Dictionary<Guid, int>> GetOpenAssignmentCountsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new Dictionary<Guid, int>());
}

public sealed class InMemoryArticles : IKnowledgeArticleRepository
{
    public List<KnowledgeArticle> Items { get; } = new();

    public Task<KnowledgeArticle?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        Task.FromResult(Items.FirstOrDefault(a => a.Id == id));

    public Task<List<KnowledgeArticle>> GetAllAsync(bool includeInternal, CancellationToken cancellationToken = default) =>
        Task.FromResult(Items.Where(a => includeInternal || a.Visibility == KnowledgeVisibility.Public).ToList());

    public Task AddAsync(KnowledgeArticle article, CancellationToken cancellationToken = default)
    {
        Items.Add(article);
        return Task.CompletedTask;
    }

    public Task UpdateAsync(KnowledgeArticle article, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task DeleteAsync(KnowledgeArticle article, CancellationToken cancellationToken = default)
    {
        Items.Remove(article);
        return Task.CompletedTask;
    }
}

public sealed class InMemoryChunks : IKnowledgeChunkRepository
{
    public List<KnowledgeChunk> Items { get; } = new();
    public int Writes { get; private set; }

    public Task<List<KnowledgeChunk>> GetBySourceAsync(KnowledgeSourceType sourceType, Guid sourceId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Items.Where(c => c.SourceType == sourceType && c.SourceId == sourceId).OrderBy(c => c.ChunkIndex).ToList());

    public Task ReplaceSourceAsync(KnowledgeSourceType sourceType, Guid sourceId, IReadOnlyList<KnowledgeChunk> chunks, CancellationToken cancellationToken = default)
    {
        Writes++;
        Items.RemoveAll(c => c.SourceType == sourceType && c.SourceId == sourceId);
        Items.AddRange(chunks);
        return Task.CompletedTask;
    }

    public Task<List<KnowledgeChunk>> GetAllForModelAsync(string embeddingModel, CancellationToken cancellationToken = default) =>
        Task.FromResult(Items.Where(c => c.EmbeddingModel == embeddingModel).ToList());

    public Task<List<(KnowledgeSourceType SourceType, Guid SourceId)>> GetUnindexedSourcesAsync(string embeddingModel, CancellationToken cancellationToken = default) =>
        Task.FromResult(new List<(KnowledgeSourceType, Guid)>());
}

// Brute-force store, same contract as the real in-memory one
public sealed class ListVectorStore : IKnowledgeVectorStore
{
    private readonly Dictionary<(KnowledgeSourceType, Guid), List<(KnowledgeChunkInfo Info, float[] Vector)>> _sources = new();

    public Task<IReadOnlyList<KnowledgeHit>> SearchAsync(float[] query, Func<KnowledgeChunkInfo, bool> filter, int maxResults, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<KnowledgeHit>>(_sources.Values.SelectMany(x => x)
            .Where(c => filter(c.Info))
            .Select(c => new KnowledgeHit(c.Info, query.Zip(c.Vector, (a, b) => (double)a * b).Sum()))
            .OrderByDescending(h => h.Score)
            .Take(maxResults)
            .ToList());

    public Task<float[]?> GetVectorAsync(KnowledgeSourceType sourceType, Guid sourceId, CancellationToken cancellationToken = default) =>
        Task.FromResult(_sources.TryGetValue((sourceType, sourceId), out var chunks) && chunks.Count > 0 ? chunks[0].Vector : null);

    public void ReplaceSource(KnowledgeSourceType sourceType, Guid sourceId, IReadOnlyList<(KnowledgeChunkInfo Info, float[] Vector)> chunks) =>
        _sources[(sourceType, sourceId)] = chunks.ToList();

    public void RemoveSource(KnowledgeSourceType sourceType, Guid sourceId) => _sources.Remove((sourceType, sourceId));
}
