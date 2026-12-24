using IncidentReporting.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace IncidentReporting.Infrastructure.Data.Configurations;

public class RegulatoryCaseConfiguration : IEntityTypeConfiguration<RegulatoryCase>
{
    public void Configure(EntityTypeBuilder<RegulatoryCase> builder)
    {
        builder.ToTable("RegulatoryCases");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Reason).HasMaxLength(1000).IsRequired();
        builder.Property(x => x.WithdrawnReason).HasMaxLength(1000);
        builder.Property(x => x.EarlyWarningReference).HasMaxLength(200);
        builder.Property(x => x.NotificationReference).HasMaxLength(200);
        builder.Property(x => x.FinalReportReference).HasMaxLength(200);
        builder.Property(x => x.RemindersSent).HasMaxLength(300).IsRequired();

        builder.HasIndex(x => x.IncidentId).IsUnique();
        // A regulatory proof is never lost with its incident by accident
        builder.HasOne<Incident>().WithMany().HasForeignKey(x => x.IncidentId).OnDelete(DeleteBehavior.Restrict);
    }
}
