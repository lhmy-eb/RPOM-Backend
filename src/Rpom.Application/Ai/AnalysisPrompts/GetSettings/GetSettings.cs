using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Domain.Common;

namespace Rpom.Application.Ai.AnalysisPrompts.GetSettings;

public static class GetSettings
{
    public sealed record Query : IQuery<Response>;

    public sealed record Response(PromptVersion? Global, IReadOnlyList<ReportType> ReportTypes);

    public sealed record ReportType(string Code, string Label, PromptVersion? Active);

    public sealed record PromptVersion(
        long Id,
        string Content,
        int VersionNumber,
        long? RestoredFromId,
        string CreatedByFullName,
        DateTime CreatedAt);

    internal sealed class Handler(IDbContext db, ICurrentStaff currentStaff) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            Result access = await AiAnalysisPromptAccess.EnsureAsync(db, currentStaff, ct);
            if (access.IsFailure)
            {
                return Result.Failure<Response>(access.Error);
            }

            PromptVersion? globalActive = await db.AiAnalysisPromptVersions
                .Where(x => x.IsActive && x.ScopeKey == AiAnalysisPromptCatalog.GlobalScope)
                .Select(x => new PromptVersion(
                    x.Id, x.Content, x.VersionNumber, x.RestoredFromId,
                    x.CreatedByStaff.FullName, x.CreatedAt.ToUniversalTime()))
                .SingleOrDefaultAsync(ct);

            var reportActive = await db.AiAnalysisPromptVersions
                .Where(x => x.IsActive && x.Scope == AiAnalysisPromptCatalog.ReportScope)
                .Select(x => new
                {
                    x.ReportType,
                    Version = new PromptVersion(
                        x.Id, x.Content, x.VersionNumber, x.RestoredFromId,
                        x.CreatedByStaff.FullName, x.CreatedAt.ToUniversalTime())
                })
                .ToDictionaryAsync(x => x.ReportType!, x => x.Version, ct);

            var reportTypes = AiAnalysisPromptCatalog.ReportTypes
                .Select(x => new ReportType(
                    x.Code,
                    x.Label,
                    reportActive.GetValueOrDefault(x.Code)))
                .ToList();

            return Result.Success(new Response(globalActive, reportTypes));
        }
    }
}
