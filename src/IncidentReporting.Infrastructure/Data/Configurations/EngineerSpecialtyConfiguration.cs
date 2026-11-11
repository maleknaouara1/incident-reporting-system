using IncidentReporting.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace IncidentReporting.Infrastructure.Data.Configurations;

public class EngineerSpecialtyConfiguration : IEntityTypeConfiguration<EngineerSpecialty>
{
    public void Configure(EntityTypeBuilder<EngineerSpecialty> builder)
    {
        builder.ToTable("EngineerSpecialties");

        // One row per (user, category)
        builder.HasKey(x => new { x.UserId, x.Category });

        // Auto-assignment looks up specialists by category
        builder.HasIndex(x => x.Category);
    }
}
