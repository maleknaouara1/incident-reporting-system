using IncidentReporting.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace IncidentReporting.Infrastructure.Data.Configurations;

public class KnowledgeChunkConfiguration : IEntityTypeConfiguration<KnowledgeChunk>
{
    public void Configure(EntityTypeBuilder<KnowledgeChunk> builder)
    {
        builder.ToTable("KnowledgeChunks");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Title).HasMaxLength(200).IsRequired();
        builder.Property(x => x.Text).HasMaxLength(4000).IsRequired();
        builder.Property(x => x.Embedding).IsRequired();
        builder.Property(x => x.EmbeddingModel).HasMaxLength(100).IsRequired();
        builder.Property(x => x.ContentHash).HasMaxLength(64).IsRequired();

        builder.HasIndex(x => new { x.SourceType, x.SourceId, x.ChunkIndex }).IsUnique();
        builder.HasIndex(x => x.EmbeddingModel);
    }
}
