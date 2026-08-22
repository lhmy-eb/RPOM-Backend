using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Rpom.Domain.Sales;

namespace Rpom.Infrastructure.Database.Configurations.Sales;

internal sealed class TicketInvoiceTableConfiguration : IEntityTypeConfiguration<TicketInvoiceTable>
{
    public void Configure(EntityTypeBuilder<TicketInvoiceTable> builder)
    {
        builder.HasKey(x => new { x.TicketInvoiceId, x.TableId });

        builder.Property(x => x.TableCode).IsRequired().HasMaxLength(20);

        builder.HasOne(x => x.TicketInvoice)
            .WithMany(x => x.Tables)
            .HasForeignKey(x => x.TicketInvoiceId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
