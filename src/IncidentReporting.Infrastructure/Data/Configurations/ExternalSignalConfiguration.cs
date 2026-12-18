using IncidentReporting.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace IncidentReporting.Infrastructure.Data.Configurations;

public class ExternalSignalConfiguration : IEntityTypeConfiguration<ExternalSignal>
{
    public void Configure(EntityTypeBuilder<ExternalSignal> builder)
    {
        builder.ToTable("ExternalSignals");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Source).HasMaxLength(100).IsRequired();
        builder.Property(x => x.ExternalKey).HasMaxLength(200).IsRequired();
        builder.Property(x => x.Title).HasMaxLength(300).IsRequired();
        builder.Property(x => x.Description).HasMaxLength(1000);
        builder.Property(x => x.Severity).HasMaxLength(50).IsRequired();
        builder.Property(x => x.Url).HasMaxLength(500);
        builder.Property(x => x.Components).HasMaxLength(1000).IsRequired();

        builder.HasIndex(x => new { x.Source, x.Kind, x.ExternalKey }).IsUnique();
        builder.HasIndex(x => new { x.Kind, x.ResolvedAtUtc });
    }
}
