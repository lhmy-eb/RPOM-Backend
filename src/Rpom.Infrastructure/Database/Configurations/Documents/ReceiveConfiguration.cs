using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Rpom.Domain.Documents;

namespace Rpom.Infrastructure.Database.Configurations.Documents;

internal sealed class ReceiveConfiguration : IEntityTypeConfiguration<Receive>
{
    public void Configure(EntityTypeBuilder<Receive> builder)
    {
        builder.HasKey(x => x.DocumentId);
        builder.Property(x => x.DocumentId).ValueGeneratedNever();
        builder.Property(x => x.Amount).HasPrecision(18, 2);
        builder.Property(x => x.PayerName).HasMaxLength(200);
        builder.Property(x => x.CreatedAt).HasDefaultValueSql("now()");

        builder.HasIndex(x => x.CashDrawerSessionId);

        builder.ToTable(t => t.HasCheckConstraint("ck_receive_amount_positive", "amount > 0"));

        builder.HasOne(x => x.Document)
            .WithOne(d => d.Receive)
            .HasForeignKey<Receive>(x => x.DocumentId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(x => x.CashDrawerSession)
            .WithMany()
            .HasForeignKey(x => x.CashDrawerSessionId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
