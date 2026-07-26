using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Rpom.Domain.Scheduling;

namespace Rpom.Infrastructure.Database.Configurations.Scheduling;

internal sealed class ScheduleTemplateLineConfiguration : IEntityTypeConfiguration<ScheduleTemplateLine>
{
    public void Configure(EntityTypeBuilder<ScheduleTemplateLine> builder)
    {
        builder.HasKey(x => x.Id);

        builder.Property(x => x.DayOfWeek).IsRequired();
        builder.Property(x => x.RequiredCount).IsRequired();

        // One requirement cell per (template, weekday, shift, role).
        builder.HasIndex(x => new { x.ScheduleTemplateId, x.DayOfWeek, x.ShiftId, x.RoleId }).IsUnique();

        builder.HasOne<Rpom.Domain.Operations.Shift>()
            .WithMany().HasForeignKey(x => x.ShiftId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Rpom.Domain.Access.Role>()
            .WithMany().HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Restrict);
    }
}
