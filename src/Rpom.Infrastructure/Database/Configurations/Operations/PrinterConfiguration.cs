using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Rpom.Domain.Operations;

namespace Rpom.Infrastructure.Database.Configurations.Operations;

internal sealed class PrinterConfiguration : IEntityTypeConfiguration<Printer>
{
    public void Configure(EntityTypeBuilder<Printer> builder)
    {
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Code).IsRequired().HasMaxLength(20);
        builder.Property(x => x.Name).IsRequired().HasMaxLength(100);
        builder.Property(x => x.Type).IsRequired().HasMaxLength(20);
        builder.Property(x => x.IpAddress).HasMaxLength(45);
        builder.Property(x => x.PrinterName).HasMaxLength(100);
        builder.Property(x => x.PrintCopy).HasDefaultValue((short)1);
        builder.Property(x => x.IsActive).HasDefaultValue(true);
        builder.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
        builder.Property(x => x.UpdatedAt).HasDefaultValueSql("now()");

        builder.ToTable(t => t.HasCheckConstraint(
            "ck_printer_type",
            "type IN ('KITCHEN', 'CASHIER')"));

        // Identity is (scope, printer name), not Code. Code is derived by truncating the Windows
        // printer name to 20 chars, so a global unique on it rejected two legitimate rows: the
        // same printer name seen by both a counter and a kitchen PC, and two different printers
        // whose names share a 20-char prefix. RegisterPrinters saves a whole scope in one call,
        // so either collision failed the entire registration and left the station with no
        // printers at all. Scoped uniqueness is what the domain actually requires.
        // Filtered because a printer belongs to exactly one scope and NULLs compare distinct in
        // Postgres, which would otherwise let duplicates through on the unused side.
        builder.HasIndex(x => new { x.CounterId, x.PrinterName })
            .IsUnique()
            .HasFilter("counter_id IS NOT NULL AND printer_name IS NOT NULL")
            .HasDatabaseName("ux_printer_counter_name");

        builder.HasIndex(x => new { x.KitchenStationId, x.PrinterName })
            .IsUnique()
            .HasFilter("kitchen_station_id IS NOT NULL AND printer_name IS NOT NULL")
            .HasDatabaseName("ux_printer_station_name");

        builder.HasIndex(x => x.Type);
        builder.HasIndex(x => x.KitchenStationId).HasDatabaseName("ix_printer_kitchen_station");
        builder.HasIndex(x => x.CounterId).HasDatabaseName("ix_printer_counter");

        builder.HasOne(x => x.KitchenStation)
            .WithMany(x => x.Printers)
            .HasForeignKey(x => x.KitchenStationId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.Counter)
            .WithMany()
            .HasForeignKey(x => x.CounterId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
