using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Rpom.Domain.Ai;

namespace Rpom.Infrastructure.Database.Configurations.Ai;

internal sealed class LockSuggestionIngredientConfiguration : IEntityTypeConfiguration<LockSuggestionIngredient>
{
    public void Configure(EntityTypeBuilder<LockSuggestionIngredient> builder)
    {
        builder.HasKey(x => x.Id);

        builder.Property(x => x.UsableQty).HasPrecision(18, 3);
        builder.Property(x => x.RequiredQty).HasPrecision(18, 3);
        builder.Property(x => x.ShortfallQty).HasPrecision(18, 3);
        builder.Property(x => x.CreatedAt).HasDefaultValueSql("now()");

        builder.HasIndex(x => new { x.LockSuggestionId, x.IngredientId }).IsUnique()
            .HasDatabaseName("ux_lock_suggestion_ingredient");

        builder.HasOne(x => x.LockSuggestion)
            .WithMany(x => x.Ingredients)
            .HasForeignKey(x => x.LockSuggestionId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(x => x.Ingredient)
            .WithMany()
            .HasForeignKey(x => x.IngredientId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
