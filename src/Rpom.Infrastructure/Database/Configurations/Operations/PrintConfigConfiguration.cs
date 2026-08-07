using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Rpom.Domain.Operations;

namespace Rpom.Infrastructure.Database.Configurations.Operations;

internal sealed class PrintConfigConfiguration : IEntityTypeConfiguration<PrintConfig>
{
    public void Configure(EntityTypeBuilder<PrintConfig> builder)
    {
        builder.HasKey(x => x.Id);

        builder.Property(x => x.PrintType).IsRequired().HasMaxLength(20);
        builder.Property(x => x.PrinterName).IsRequired().HasMaxLength(100);
        builder.Property(x => x.UpdatedAt).HasDefaultValueSql("now()");

        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_print_config_type",
                "print_type IN ('TAM_TINH', 'KET_THUC', 'BEP', 'KIEM_MON')");
            t.HasCheckConstraint("ck_print_config_scope",
                "(counter_id IS NOT NULL) <> (kitchen_station_id IS NOT NULL)");
        });

        // One printer per (scope, print type).
        builder.HasIndex(x => new { x.CounterId, x.PrintType })
            .IsUnique()
            .HasDatabaseName("ux_print_config_counter_type")
            .HasFilter("counter_id IS NOT NULL");
        builder.HasIndex(x => new { x.KitchenStationId, x.PrintType })
            .IsUnique()
            .HasDatabaseName("ux_print_config_kitchen_type")
            .HasFilter("kitchen_station_id IS NOT NULL");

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
