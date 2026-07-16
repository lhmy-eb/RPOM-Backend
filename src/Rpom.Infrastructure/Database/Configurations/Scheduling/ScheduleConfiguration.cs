using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Rpom.Domain.Scheduling;

namespace Rpom.Infrastructure.Database.Configurations.Scheduling;

internal sealed class ScheduleConfiguration : IEntityTypeConfiguration<Schedule>
{
    public void Configure(EntityTypeBuilder<Schedule> builder)
    {
        builder.HasKey(x => x.Id);

        builder.Property(x => x.WeekStartDate).IsRequired();
        builder.Property(x => x.Status).IsRequired().HasMaxLength(20).HasDefaultValue(ScheduleStatus.Draft);
        builder.Property(x => x.GenerationType).IsRequired().HasMaxLength(10);
        builder.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
        builder.Property(x => x.UpdatedAt).HasDefaultValueSql("now()");

        builder.ToTable(t => t.HasCheckConstraint(
            "ck_schedule_status", "status IN ('DRAFT', 'PUBLISHED', 'DELETED')"));

        // One live schedule per week (draft or published); deleted rows kept for history.
        builder.HasIndex(x => x.WeekStartDate)
            .IsUnique()
            .HasFilter("status <> 'DELETED'")
            .HasDatabaseName("ux_schedule_week_live");

        builder.HasMany(x => x.Assignments)
            .WithOne()
            .HasForeignKey(a => a.ScheduleId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
