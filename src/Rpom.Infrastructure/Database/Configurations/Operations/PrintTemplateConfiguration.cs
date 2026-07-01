using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Rpom.Domain.Operations;

namespace Rpom.Infrastructure.Database.Configurations.Operations;

internal sealed class PrintTemplateConfiguration : IEntityTypeConfiguration<PrintTemplate>
{
    public void Configure(EntityTypeBuilder<PrintTemplate> builder)
    {
        builder.HasKey(x => x.Id);

        builder.Property(x => x.PrintType).IsRequired().HasMaxLength(20);
        builder.Property(x => x.Name).IsRequired().HasMaxLength(100);
        builder.Property(x => x.FileContent).IsRequired();
        builder.Property(x => x.UpdatedAt).HasDefaultValueSql("now()");

        builder.ToTable(t => t.HasCheckConstraint("ck_print_template_type",
            "print_type IN ('TAM_TINH', 'KET_THUC', 'BEP')"));

        // One active template per print type.
        builder.HasIndex(x => x.PrintType).IsUnique();
    }
}
