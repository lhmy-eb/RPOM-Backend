using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Rpom.Domain.Ai;

namespace Rpom.Infrastructure.Database.Configurations.Ai;

internal sealed class LockSuggestionItemConfiguration : IEntityTypeConfiguration<LockSuggestionItem>
{
    public void Configure(EntityTypeBuilder<LockSuggestionItem> builder)
    {
        builder.HasKey(x => x.Id);

        builder.Property(x => x.ValueDensity).HasPrecision(18, 2);
        builder.Property(x => x.ProjectedConsumption).HasPrecision(18, 3);
        builder.Property(x => x.RevenueShare).HasPrecision(9, 6);
        builder.Property(x => x.AiReason).HasMaxLength(1000);
        builder.Property(x => x.SortOrder).HasDefaultValue(0);
        builder.Property(x => x.CreatedAt).HasDefaultValueSql("now()");

        builder.HasIndex(x => x.LockSuggestionId);

        builder.HasOne(x => x.LockSuggestion)
            .WithMany(x => x.Items)
            .HasForeignKey(x => x.LockSuggestionId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(x => x.Item)
            .WithMany()
            .HasForeignKey(x => x.ItemId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.PrimaryIngredient)
            .WithMany()
            .HasForeignKey(x => x.PrimaryIngredientId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
