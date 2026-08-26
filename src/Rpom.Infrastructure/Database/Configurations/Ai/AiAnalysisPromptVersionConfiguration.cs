using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Rpom.Domain.Ai;

namespace Rpom.Infrastructure.Database.Configurations.Ai;

internal sealed class AiAnalysisPromptVersionConfiguration : IEntityTypeConfiguration<AiAnalysisPromptVersion>
{
    public void Configure(EntityTypeBuilder<AiAnalysisPromptVersion> builder)
    {
        builder.HasKey(x => x.Id);

        builder.Property(x => x.ScopeKey).HasMaxLength(80).IsRequired();
        builder.Property(x => x.Scope).HasMaxLength(10).IsRequired();
        builder.Property(x => x.ReportType).HasMaxLength(60);
        builder.Property(x => x.Content).HasMaxLength(4000).IsRequired();
        builder.Property(x => x.CreatedAt).HasDefaultValueSql("now()");

        builder.HasIndex(x => new { x.ScopeKey, x.VersionNumber }).IsUnique();
        builder.HasIndex(x => x.ScopeKey).IsUnique().HasFilter("is_active = true");

        builder.ToTable(t => t.HasCheckConstraint(
            "ck_ai_analysis_prompt_scope",
            "scope IN ('GLOBAL','REPORT')"));
        builder.ToTable(t => t.HasCheckConstraint(
            "ck_ai_analysis_prompt_scope_shape",
            "(scope = 'GLOBAL' AND scope_key = 'GLOBAL' AND report_type IS NULL) "
            + "OR (scope = 'REPORT' AND report_type IS NOT NULL "
            + "AND scope_key = 'REPORT:' || report_type)"));
        builder.ToTable(t => t.HasCheckConstraint(
            "ck_ai_analysis_prompt_version_positive",
            "version_number > 0"));

        builder.HasOne(x => x.RestoredFrom)
            .WithMany()
            .HasForeignKey(x => x.RestoredFromId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.CreatedByStaff)
            .WithMany()
            .HasForeignKey(x => x.CreatedByStaffId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
