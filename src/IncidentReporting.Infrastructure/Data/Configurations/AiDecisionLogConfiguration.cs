using IncidentReporting.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace IncidentReporting.Infrastructure.Data.Configurations;

public class AiDecisionLogConfiguration : IEntityTypeConfiguration<AiDecisionLog>
{
    public void Configure(EntityTypeBuilder<AiDecisionLog> builder)
    {
        builder.ToTable("AiDecisionLogs");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Provider).HasMaxLength(50).IsRequired();
        builder.Property(x => x.Model).HasMaxLength(100).IsRequired();
        builder.Property(x => x.PromptVersion).HasMaxLength(50).IsRequired();

        // Kept when the incident is deleted: the quality history stays complete
        builder.HasIndex(x => new { x.IncidentId, x.Kind });
        builder.HasIndex(x => x.CreatedAtUtc);
    }
}
