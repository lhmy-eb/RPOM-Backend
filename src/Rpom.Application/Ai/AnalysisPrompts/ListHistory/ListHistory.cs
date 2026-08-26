using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Domain.Common;

namespace Rpom.Application.Ai.AnalysisPrompts.ListHistory;

public static class ListHistory
{
    public const int DefaultPageSize = 20;
    public const int MaximumPageSize = 50;

    public sealed record Query(
        string Scope,
        string? ReportType,
        int PageSize = DefaultPageSize,
        int? BeforeVersionNumber = null) : IQuery<Page>;

    public sealed record Response(
        long Id,
        string Content,
        int VersionNumber,
        long? RestoredFromId,
        string CreatedByFullName,
        DateTime CreatedAt);

    public sealed record Page(
        IReadOnlyList<Response> Items,
        int? NextBeforeVersionNumber);

    internal sealed class Handler(IDbContext db, ICurrentStaff currentStaff)
        : IQueryHandler<Query, Page>
    {
        public async Task<Result<Page>> Handle(Query request, CancellationToken ct)
        {
            Result access = await AiAnalysisPromptAccess.EnsureAsync(db, currentStaff, ct);
            if (access.IsFailure)
            {
                return Result.Failure<Page>(access.Error);
            }

            if (request.PageSize is < 1 or > MaximumPageSize
                || request.BeforeVersionNumber is <= 0)
            {
                return Result.Failure<Page>(Error.BadRequest(
                    "AiAnalysisPrompt.InvalidHistoryPage",
                    $"Page size must be between 1 and {MaximumPageSize}, and the history cursor must be positive."));
            }

            string scopeKey;
            try
            {
                scopeKey = AiAnalysisPromptCatalog.ScopeKey(request.Scope, request.ReportType);
            }
            catch (ArgumentException)
            {
                return Result.Failure<Page>(Error.BadRequest(
                    "AiAnalysisPrompt.InvalidScope",
                    "Phạm vi hoặc loại báo cáo không hợp lệ."));
            }

            IQueryable<Rpom.Domain.Ai.AiAnalysisPromptVersion> versions =
                db.AiAnalysisPromptVersions
                    .AsNoTracking()
                    .Where(version => version.ScopeKey == scopeKey);
            if (request.BeforeVersionNumber is int beforeVersionNumber)
            {
                versions = versions.Where(version => version.VersionNumber < beforeVersionNumber);
            }

            List<Response> rows = await versions
                .OrderByDescending(x => x.VersionNumber)
                .Select(x => new Response(
                    x.Id,
                    x.Content,
                    x.VersionNumber,
                    x.RestoredFromId,
                    x.CreatedByStaff.FullName,
                    x.CreatedAt.ToUniversalTime()))
                .Take(request.PageSize + 1)
                .ToListAsync(ct);
            bool hasNextPage = rows.Count > request.PageSize;
            IReadOnlyList<Response> items = rows.Take(request.PageSize).ToList();
            int? nextBeforeVersionNumber = hasNextPage
                ? items[^1].VersionNumber
                : null;
            return Result.Success(new Page(items, nextBeforeVersionNumber));
        }
    }
}
