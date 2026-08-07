using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Rpom.Domain.Scheduling;

namespace Rpom.Infrastructure.Database.Configurations.Scheduling;

internal sealed class ShiftSwapRequestConfiguration : IEntityTypeConfiguration<ShiftSwapRequest>
{
    public void Configure(EntityTypeBuilder<ShiftSwapRequest> builder)
    {
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Status).IsRequired().HasMaxLength(20).HasDefaultValue(SwapStatus.Pending);
        builder.Property(x => x.Reason).HasMaxLength(500);
        builder.Property(x => x.ReviewNote).HasMaxLength(500);
        builder.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
        builder.Property(x => x.UpdatedAt).HasDefaultValueSql("now()");

        builder.ToTable(t => t.HasCheckConstraint(
            "ck_shift_swap_request_status",
            "status IN ('PENDING', 'APPROVED', 'REJECTED', 'CANCELLED', 'EXPIRED')"));

        builder.HasIndex(x => x.Status);
        builder.HasIndex(x => x.RequesterStaffAccountId);
        builder.HasIndex(x => new { x.Status, x.EarliestShiftStartAt }); // maintenance-job scan

        builder.HasOne<ScheduleAssignment>()
            .WithMany().HasForeignKey(x => x.RequesterAssignmentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ScheduleAssignment>()
            .WithMany().HasForeignKey(x => x.TargetAssignmentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Rpom.Domain.Access.StaffAccount>()
            .WithMany().HasForeignKey(x => x.RequesterStaffAccountId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Rpom.Domain.Access.StaffAccount>()
            .WithMany().HasForeignKey(x => x.TargetStaffAccountId).OnDelete(DeleteBehavior.Restrict);
    }
}
