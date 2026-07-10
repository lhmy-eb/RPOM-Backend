using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Rpom.Domain.Operations;

namespace Rpom.Infrastructure.Database.Configurations.Operations;

internal sealed class KitchenNotificationConfiguration : IEntityTypeConfiguration<KitchenNotification>
{
    public void Configure(EntityTypeBuilder<KitchenNotification> builder)
    {
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Type).IsRequired().HasMaxLength(40);
        builder.Property(x => x.Title).IsRequired().HasMaxLength(200);
        builder.Property(x => x.Body).IsRequired().HasMaxLength(1000);
        builder.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
        // Poll pattern: global feed WHERE Id > sinceId, newest first — served by the PK index.
    }
}
