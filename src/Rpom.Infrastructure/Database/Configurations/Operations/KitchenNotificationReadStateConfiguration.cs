using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Rpom.Domain.Operations;

namespace Rpom.Infrastructure.Database.Configurations.Operations;

internal sealed class KitchenNotificationReadStateConfiguration
    : IEntityTypeConfiguration<KitchenNotificationReadState>
{
    public void Configure(EntityTypeBuilder<KitchenNotificationReadState> builder)
    {
        builder.HasKey(x => x.StaffAccountId);

        builder.Property(x => x.UpdatedAt).HasDefaultValueSql("now()");

        builder.HasOne(x => x.StaffAccount)
            .WithMany()
            .HasForeignKey(x => x.StaffAccountId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
