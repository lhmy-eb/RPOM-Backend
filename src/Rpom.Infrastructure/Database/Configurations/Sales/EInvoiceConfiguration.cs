using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Rpom.Domain.Sales;

namespace Rpom.Infrastructure.Database.Configurations.Sales;

internal sealed class EInvoiceConfiguration : IEntityTypeConfiguration<EInvoice>
{
    public void Configure(EntityTypeBuilder<EInvoice> builder)
    {
        // 1:1 specialization: PK = FK = TicketId
        builder.HasKey(x => x.TicketId);

        builder.Property(x => x.TicketId).ValueGeneratedNever();
        // 32 hex chars — Guid "N". Unique so the DB refuses to hold two requests that would
        // dedup into one invoice on the MInvoice side.
        builder.Property(x => x.KeyApi).IsRequired().HasMaxLength(32);
        builder.HasIndex(x => x.KeyApi).IsUnique();
        builder.Property(x => x.CustomerName).IsRequired().HasMaxLength(200);
        builder.Property(x => x.TaxCode).HasMaxLength(20);
        builder.Property(x => x.Address).HasMaxLength(500);
        builder.Property(x => x.Email).HasMaxLength(200);
        builder.Property(x => x.ExternalInvoiceNumber).HasMaxLength(50);
        builder.Property(x => x.Notes).HasMaxLength(500);
        builder.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
        builder.Property(x => x.UpdatedAt).HasDefaultValueSql("now()");

        builder.HasOne(x => x.Ticket)
            .WithOne(x => x.EInvoice)
            .HasForeignKey<EInvoice>(x => x.TicketId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Property(x => x.Status).IsRequired().HasMaxLength(20);
        builder.Property(x => x.BuyerType).IsRequired().HasMaxLength(20);
        builder.Property(x => x.PhoneNumber).HasMaxLength(20);
        builder.Property(x => x.Cccd).HasMaxLength(20);
        builder.Property(x => x.Mcqt).HasMaxLength(30);
        builder.Property(x => x.LookupCode).HasMaxLength(20);
        builder.Property(x => x.InvoiceGuid).HasMaxLength(40);
        builder.Property(x => x.InvoiceSeries).HasMaxLength(10);
        builder.Property(x => x.LastError).HasMaxLength(500);
        builder.Property(x => x.Version).IsConcurrencyToken();

        builder.HasIndex(x => new { x.Status, x.ScheduledPublishAt });
    }
}
