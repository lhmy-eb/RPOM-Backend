using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Rpom.Domain.Operations;

namespace Rpom.Infrastructure.Database.Configurations.Operations;

internal sealed class IngredientLockConfiguration : IEntityTypeConfiguration<IngredientLock>
{
    public void Configure(EntityTypeBuilder<IngredientLock> builder)
    {
        // Presence = locked. PK = ItemId (global, no area/station).
        builder.HasKey(x => x.ItemId);

        builder.Property(x => x.Note).HasMaxLength(200);
        builder.Property(x => x.LockedAt).HasDefaultValueSql("now()");

        builder.HasOne(x => x.Item)
            .WithMany()
            .HasForeignKey(x => x.ItemId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
