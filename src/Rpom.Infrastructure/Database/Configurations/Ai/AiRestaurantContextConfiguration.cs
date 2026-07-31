using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Rpom.Domain.Ai;

namespace Rpom.Infrastructure.Database.Configurations.Ai;

internal sealed class AiRestaurantContextConfiguration : IEntityTypeConfiguration<AiRestaurantContext>
{
    public void Configure(EntityTypeBuilder<AiRestaurantContext> builder)
    {
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Content).IsRequired().HasColumnType("text");
        builder.Property(x => x.UpdatedAt).HasDefaultValueSql("now()");
        builder.Property(x => x.IsActive).HasDefaultValue(true);

        builder.HasIndex(x => x.IsActive);

        builder.HasOne(x => x.UpdatedByStaff)
            .WithMany()
            .HasForeignKey(x => x.UpdatedByStaffId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
