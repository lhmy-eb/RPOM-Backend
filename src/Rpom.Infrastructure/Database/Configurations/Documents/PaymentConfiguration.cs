using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Rpom.Domain.Documents;

namespace Rpom.Infrastructure.Database.Configurations.Documents;

internal sealed class PaymentConfiguration : IEntityTypeConfiguration<Payment>
{
    public void Configure(EntityTypeBuilder<Payment> builder)
    {
        builder.HasKey(x => x.DocumentId);
        builder.Property(x => x.DocumentId).ValueGeneratedNever();
        builder.Property(x => x.Amount).HasPrecision(18, 2);
        builder.Property(x => x.PayeeName).HasMaxLength(200);
        builder.Property(x => x.CreatedAt).HasDefaultValueSql("now()");

        builder.HasIndex(x => x.CashDrawerSessionId);

        builder.ToTable(t => t.HasCheckConstraint("ck_payment_amount_positive", "amount > 0"));

        builder.HasOne(x => x.Document)
            .WithOne(d => d.Payment)
            .HasForeignKey<Payment>(x => x.DocumentId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(x => x.CashDrawerSession)
            .WithMany()
            .HasForeignKey(x => x.CashDrawerSessionId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
