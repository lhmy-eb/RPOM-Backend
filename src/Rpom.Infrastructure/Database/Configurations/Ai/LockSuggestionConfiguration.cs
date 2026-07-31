using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Rpom.Domain.Ai;

namespace Rpom.Infrastructure.Database.Configurations.Ai;

internal sealed class LockSuggestionConfiguration : IEntityTypeConfiguration<LockSuggestion>
{
    public void Configure(EntityTypeBuilder<LockSuggestion> builder)
    {
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Status).IsRequired().HasMaxLength(20).HasDefaultValue(LockSuggestionStatus.Pending);
        builder.Property(x => x.HorizonSource).IsRequired().HasMaxLength(20).HasDefaultValue(Domain.Ai.HorizonSource.Default);
        builder.Property(x => x.HorizonBasis).IsRequired().HasMaxLength(500);
        builder.Property(x => x.OrProjectedGain).HasPrecision(18, 2);
        builder.Property(x => x.LlmVerdict).HasMaxLength(20);
        builder.Property(x => x.LlmProjectedGain).HasPrecision(18, 2);
        builder.Property(x => x.LlmReasoning).HasColumnType("text");
        builder.Property(x => x.AiModel).HasMaxLength(100);
        builder.Property(x => x.CreatedAt).HasDefaultValueSql("now()");

        builder.ToTable(t => t.HasCheckConstraint(
            "ck_lock_suggestion_status",
            "status IN ('PENDING', 'READY', 'APPROVED', 'REJECTED', 'EXPIRED', 'SUPERSEDED')"));

        builder.ToTable(t => t.HasCheckConstraint(
            "ck_lock_suggestion_horizon_source",
            "horizon_source IN ('CONTEXT', 'DEFAULT')"));

        builder.ToTable(t => t.HasCheckConstraint(
            "ck_lock_suggestion_llm_verdict",
            "llm_verdict IS NULL OR llm_verdict IN ('ACCEPT', 'MODIFY', 'REJECT')"));

        builder.HasIndex(x => x.Status);

        builder.HasOne(x => x.SupersededBy)
            .WithMany()
            .HasForeignKey(x => x.SupersededById)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.AiConversation)
            .WithMany()
            .HasForeignKey(x => x.AiConversationId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.ReviewedByStaff)
            .WithMany()
            .HasForeignKey(x => x.ReviewedByStaffId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
