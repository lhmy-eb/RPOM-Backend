using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Rpom.Domain.Operations;

namespace Rpom.Infrastructure.Database.Configurations.Operations;

internal sealed class PrintJobConfiguration : IEntityTypeConfiguration<PrintJob>
{
    public void Configure(EntityTypeBuilder<PrintJob> builder)
    {
        builder.HasKey(x => x.Id);

        builder.Property(x => x.PrintType).IsRequired().HasMaxLength(20);
        builder.Property(x => x.EntityType).IsRequired().HasMaxLength(20);
        builder.Property(x => x.PrinterName).IsRequired().HasMaxLength(100);
        builder.Property(x => x.Status).IsRequired().HasMaxLength(20)
            .HasDefaultValue(PrintJobStatus.Pending);
        builder.Property(x => x.ErrorMessage).HasMaxLength(1000);
        builder.Property(x => x.CreatedAt).HasDefaultValueSql("now()");

        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_print_job_type",
                "print_type IN ('TAM_TINH', 'KET_THUC', 'BEP', 'KIEM_MON')");
            t.HasCheckConstraint("ck_print_job_status",
                "status IN ('PENDING', 'PRINTED', 'FAILED')");
            t.HasCheckConstraint("ck_print_job_scope",
                "(counter_id IS NOT NULL) <> (kitchen_station_id IS NOT NULL)");
        });

        // Poll index — Print Service filters by scope + status, orders by CreatedAt.
        builder.HasIndex(x => new { x.Status, x.CounterId, x.CreatedAt })
            .HasDatabaseName("ix_print_job_poll_counter");
        builder.HasIndex(x => new { x.Status, x.KitchenStationId, x.CreatedAt })
            .HasDatabaseName("ix_print_job_poll_kitchen");

        builder.HasOne(x => x.Counter)
            .WithMany()
            .HasForeignKey(x => x.CounterId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.KitchenStation)
            .WithMany()
            .HasForeignKey(x => x.KitchenStationId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
