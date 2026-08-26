using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Rpom.Application.Abstraction.Ai;
using Rpom.Application.Abstraction.Clock;
using Rpom.Domain.Ai;
using Rpom.Infrastructure.Database;

namespace Rpom.Infrastructure.Ai.Chat;

internal sealed class AiAnalysisPromptStore(
    ApplicationDbContext db,
    IDateTimeProvider clock) : IAiAnalysisPromptStore
{
    public async Task<AiAnalysisPromptVersion> AppendAsync(
        string scopeKey,
        string scope,
        string? reportType,
        string content,
        int actorId,
        long? restoredFromId,
        CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is not null)
        {
            return await AppendWithinTransactionAsync(
                scopeKey, scope, reportType, content, actorId, restoredFromId, ct);
        }

        IExecutionStrategy strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            try
            {
                AiAnalysisPromptVersion row = await AppendWithinTransactionAsync(
                    scopeKey, scope, reportType, content, actorId, restoredFromId, ct);
                await tx.CommitAsync(ct);
                return row;
            }
            catch
            {
                await tx.RollbackAsync(ct);
                throw;
            }
        });
    }

    private async Task<AiAnalysisPromptVersion> AppendWithinTransactionAsync(
        string scopeKey,
        string scope,
        string? reportType,
        string content,
        int actorId,
        long? restoredFromId,
        CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({scopeKey}, 0))", ct);

        AiAnalysisPromptVersion? active = await db.AiAnalysisPromptVersions
            .SingleOrDefaultAsync(x => x.ScopeKey == scopeKey && x.IsActive, ct);
        if (active is not null)
        {
            active.IsActive = false;
        }

        int nextVersion = (await db.AiAnalysisPromptVersions
            .Where(x => x.ScopeKey == scopeKey)
            .MaxAsync(x => (int?)x.VersionNumber, ct) ?? 0) + 1;

        var row = new AiAnalysisPromptVersion
        {
            ScopeKey = scopeKey,
            Scope = scope,
            ReportType = reportType,
            Content = content,
            VersionNumber = nextVersion,
            IsActive = true,
            RestoredFromId = restoredFromId,
            CreatedByStaffId = actorId,
            CreatedAt = clock.UtcNow,
        };
        db.AiAnalysisPromptVersions.Add(row);
        await db.SaveChangesAsync(ct);
        return row;
    }
}
