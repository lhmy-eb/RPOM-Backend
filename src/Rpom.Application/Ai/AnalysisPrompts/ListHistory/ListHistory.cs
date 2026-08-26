using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Domain.Common;

namespace Rpom.Application.Ai.AnalysisPrompts.ListHistory;

public static class ListHistory
{
    public sealed record Query(string Scope, string? ReportType) : IQuery<IReadOnlyList<Response>>;

    public sealed record Response(
        long Id,
        string Content,
        int VersionNumber,
        long? RestoredFromId,
        string CreatedByFullName,
        DateTime CreatedAt);

    internal sealed class Handler(IDbContext db, ICurrentStaff currentStaff)
        : IQueryHandler<Query, IReadOnlyList<Response>>
    {
        public async Task<Result<IReadOnlyList<Response>>> Handle(Query request, CancellationToken ct)
        {
            Result access = await AiAnalysisPromptAccess.EnsureAsync(db, currentStaff, ct);
            if (access.IsFailure)
            {
                return Result.Failure<IReadOnlyList<Response>>(access.Error);
            }

            string scopeKey;
            try
            {
                scopeKey = AiAnalysisPromptCatalog.ScopeKey(request.Scope, request.ReportType);
            }
            catch (ArgumentException)
            {
                return Result.Failure<IReadOnlyList<Response>>(Error.BadRequest(
                    "AiAnalysisPrompt.InvalidScope",
                    "Phạm vi hoặc loại báo cáo không hợp lệ."));
            }

            List<Response> rows = await db.AiAnalysisPromptVersions
                .Where(x => x.ScopeKey == scopeKey)
                .OrderByDescending(x => x.VersionNumber)
                .Select(x => new Response(
                    x.Id,
                    x.Content,
                    x.VersionNumber,
                    x.RestoredFromId,
                    x.CreatedByStaff.FullName,
                    x.CreatedAt.ToUniversalTime()))
                .ToListAsync(ct);
            return Result.Success<IReadOnlyList<Response>>(rows);
        }
    }
}
