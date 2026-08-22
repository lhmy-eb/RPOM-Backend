using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Rpom.Domain.Sales;

namespace Rpom.Infrastructure.Database.Configurations.Sales;

internal sealed class TicketTableAssignmentConfiguration : IEntityTypeConfiguration<TicketTableAssignment>
{
    public void Configure(EntityTypeBuilder<TicketTableAssignment> builder)
    {
        builder.HasKey(x => new { x.TicketId, x.TableId });

        builder.Property(x => x.AssignedAt).HasDefaultValueSql("now()");

        builder.HasIndex(x => x.TableId);
        builder.HasIndex(x => x.TicketId)
            .IsUnique()
            .HasFilter("is_primary = true")
            .HasDatabaseName("ux_ticket_table_assignment_primary");

        builder.HasOne(x => x.Ticket)
            .WithMany(x => x.TableAssignments)
            .HasForeignKey(x => x.TicketId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(x => x.Table)
            .WithMany()
            .HasForeignKey(x => x.TableId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
