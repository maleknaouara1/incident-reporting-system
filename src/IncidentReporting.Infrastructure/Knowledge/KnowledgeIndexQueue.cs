using System.Threading.Channels;
using IncidentReporting.Application.Knowledge;
using IncidentReporting.Domain.Enums;

namespace IncidentReporting.Infrastructure.Knowledge;

public sealed class KnowledgeIndexQueue : IKnowledgeIndexQueue
{
    private readonly Channel<(KnowledgeSourceType SourceType, Guid SourceId)> _channel =
        Channel.CreateBounded<(KnowledgeSourceType, Guid)>(new BoundedChannelOptions(10_000)
        {
            // When flooded, the periodic backfill catches up on what was dropped
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true
        });

    public void EnqueueIncident(Guid incidentId) => _channel.Writer.TryWrite((KnowledgeSourceType.Incident, incidentId));

    public void EnqueueArticle(Guid articleId) => _channel.Writer.TryWrite((KnowledgeSourceType.Article, articleId));

    public ChannelReader<(KnowledgeSourceType SourceType, Guid SourceId)> Reader => _channel.Reader;
}
