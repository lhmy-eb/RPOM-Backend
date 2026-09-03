using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;

namespace Rpom.Infrastructure.Ai.Chat.ReportTools;

internal sealed class AssistantReportFilterResolver(IDbContext dbContext)
{
    private const int CandidateQueryLimit = 11;

    public Task<AssistantFilterResolution<int>> ResolveCounterAsync(
        int? exactId,
        string? search,
        CancellationToken cancellationToken) =>
        ResolveAsync(
            exactId,
            search,
            "counterSearch",
            exactId.HasValue
                ? dbContext.Counters.AsNoTracking().Where(x => x.Id == exactId.Value)
                : Filter(dbContext.Counters.AsNoTracking(), search, x => x.Name).OrderBy(x => x.Id),
            x => new FilterCandidate<int>(x.Id, null, x.Name),
            cancellationToken);

    public Task<AssistantFilterResolution<int>> ResolveAreaAsync(
        int? exactId,
        string? search,
        CancellationToken cancellationToken) =>
        ResolveAsync(
            exactId,
            search,
            "areaSearch",
            exactId.HasValue
                ? dbContext.Areas.AsNoTracking().Where(x => x.Id == exactId.Value)
                : Filter(dbContext.Areas.AsNoTracking(), search, x => x.Name).OrderBy(x => x.Id),
            x => new FilterCandidate<int>(x.Id, null, x.Name),
            cancellationToken);

    public Task<AssistantFilterResolution<int>> ResolveShiftAsync(
        int? exactId,
        string? search,
        CancellationToken cancellationToken)
    {
        string? normalized = Normalize(search);
        return ResolveAsync(
            exactId,
            search,
            "shiftSearch",
            exactId.HasValue
                ? dbContext.Shifts.AsNoTracking().Where(x => x.Id == exactId.Value)
                : dbContext.Shifts.AsNoTracking().Where(x => normalized == null
                    || x.Code.ToLower().Contains(normalized)
                    || x.Name.ToLower().Contains(normalized))
                    .OrderByDescending(x => normalized != null && x.Code.ToLower() == normalized)
                    .ThenBy(x => x.Id),
            x => new FilterCandidate<int>(x.Id, x.Code, x.Name),
            cancellationToken);
    }

    public Task<AssistantFilterResolution<int>> ResolveCategoryAsync(
        int? exactId,
        string? search,
        CancellationToken cancellationToken)
    {
        string? normalized = Normalize(search);
        return ResolveAsync(
            exactId,
            search,
            "categorySearch",
            exactId.HasValue
                ? dbContext.Categories.AsNoTracking().Where(x => x.Id == exactId.Value)
                : dbContext.Categories.AsNoTracking().Where(x => normalized == null
                    || x.Code.ToLower().Contains(normalized)
                    || x.Name.ToLower().Contains(normalized))
                    .OrderByDescending(x => normalized != null && x.Code.ToLower() == normalized)
                    .ThenBy(x => x.Id),
            x => new FilterCandidate<int>(x.Id, x.Code, x.Name),
            cancellationToken);
    }

    public Task<AssistantFilterResolution<int>> ResolveItemAsync(
        int? exactId,
        string? search,
        CancellationToken cancellationToken)
    {
        string? normalized = Normalize(search);
        return ResolveAsync(
            exactId,
            search,
            "itemSearch",
            exactId.HasValue
                ? dbContext.Items.AsNoTracking().Where(x => x.Id == exactId.Value)
                : dbContext.Items.AsNoTracking().Where(x => normalized == null
                    || x.Code.ToLower().Contains(normalized)
                    || x.Name.ToLower().Contains(normalized))
                    .OrderByDescending(x => normalized != null && x.Code.ToLower() == normalized)
                    .ThenBy(x => x.Id),
            x => new FilterCandidate<int>(x.Id, x.Code, x.Name),
            cancellationToken);
    }

    public Task<AssistantFilterResolution<long>> ResolveTicketAsync(
        long? exactId,
        string? code,
        CancellationToken cancellationToken)
    {
        string? normalized = Normalize(code);
        return ResolveAsync(
            exactId,
            code,
            "ticketCode",
            exactId.HasValue
                ? dbContext.Tickets.AsNoTracking().Where(x => x.Id == exactId.Value)
                : dbContext.Tickets.AsNoTracking().Where(x => normalized == null
                    || x.Code.ToLower().Contains(normalized))
                    .OrderByDescending(x => normalized != null && x.Code.ToLower() == normalized)
                    .ThenBy(x => x.Id),
            x => new FilterCandidate<long>(x.Id, x.Code, x.Code),
            cancellationToken);
    }

    public Task<AssistantFilterResolution<int>> ResolveDocumentTypeAsync(
        int? exactId,
        string? search,
        CancellationToken cancellationToken)
    {
        string? normalized = Normalize(search);
        return ResolveAsync(
            exactId,
            search,
            "documentTypeSearch",
            exactId.HasValue
                ? dbContext.DocumentTypes.AsNoTracking().Where(x => x.Id == exactId.Value)
                : dbContext.DocumentTypes.AsNoTracking().Where(x => normalized == null
                    || x.Code.ToLower().Contains(normalized)
                    || x.Name.ToLower().Contains(normalized))
                    .OrderByDescending(x => normalized != null && x.Code.ToLower() == normalized)
                    .ThenBy(x => x.Id),
            x => new FilterCandidate<int>(x.Id, x.Code, x.Name),
            cancellationToken);
    }

    internal static AssistantFilterResolution<TId> ResolveUnique<TId>(
        TId? exactId,
        string? search,
        IReadOnlyList<FilterCandidate<TId>> candidates,
        string field)
        where TId : struct
    {
        string? normalized = string.IsNullOrWhiteSpace(search) ? null : search.Trim();

        if (exactId.HasValue)
        {
            FilterCandidate<TId>? exact = candidates.FirstOrDefault(candidate =>
                EqualityComparer<TId>.Default.Equals(candidate.Id, exactId.Value));
            if (exact is null)
            {
                return AssistantFilterResolution<TId>.NoMatch();
            }

            if (normalized is null || Matches(exact, normalized))
            {
                return AssistantFilterResolution<TId>.Resolved(exact.Id);
            }

            return AssistantFilterResolution<TId>.NoMatch();
        }

        if (normalized is null)
        {
            return AssistantFilterResolution<TId>.Unfiltered();
        }

        FilterCandidate<TId>[] exactCodes = candidates
            .Where(candidate => candidate.Code is not null
                && candidate.Code.Equals(normalized, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (exactCodes.Length == 1)
        {
            return AssistantFilterResolution<TId>.Resolved(exactCodes[0].Id);
        }

        if (exactCodes.Length > 1)
        {
            return Ambiguous(exactCodes, field);
        }

        FilterCandidate<TId>[] matches = candidates.Where(candidate => Matches(candidate, normalized)).ToArray();
        return matches.Length switch
        {
            0 => AssistantFilterResolution<TId>.NoMatch(),
            1 => AssistantFilterResolution<TId>.Resolved(matches[0].Id),
            _ => Ambiguous(matches, field),
        };
    }

    private static async Task<AssistantFilterResolution<TId>> ResolveAsync<TEntity, TId>(
        TId? exactId,
        string? search,
        string field,
        IQueryable<TEntity> query,
        Func<TEntity, FilterCandidate<TId>> map,
        CancellationToken cancellationToken)
        where TEntity : class
        where TId : struct
    {
        if (!exactId.HasValue && string.IsNullOrWhiteSpace(search))
        {
            return AssistantFilterResolution<TId>.Unfiltered();
        }

        TEntity[] entities = await query.Take(CandidateQueryLimit).ToArrayAsync(cancellationToken);
        return ResolveUnique(exactId, search, entities.Select(map).ToArray(), field);
    }

    private static IQueryable<TEntity> Filter<TEntity>(
        IQueryable<TEntity> query,
        string? search,
        System.Linq.Expressions.Expression<Func<TEntity, string>> name)
        where TEntity : class
    {
        string? normalized = Normalize(search);
        if (normalized is null)
        {
            return query;
        }

        System.Linq.Expressions.MethodCallExpression lower =
            System.Linq.Expressions.Expression.Call(name.Body, nameof(string.ToLower), Type.EmptyTypes);
        System.Linq.Expressions.MethodCallExpression contains =
            System.Linq.Expressions.Expression.Call(
                lower,
                nameof(string.Contains),
                Type.EmptyTypes,
                System.Linq.Expressions.Expression.Constant(normalized));
        var predicate = System.Linq.Expressions.Expression.Lambda<Func<TEntity, bool>>(contains, name.Parameters);
        return query.Where(predicate);
    }

    private static bool Matches<TId>(FilterCandidate<TId> candidate, string search)
        where TId : struct =>
        (candidate.Code?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)
        || candidate.Name.Contains(search, StringComparison.OrdinalIgnoreCase);

    private static AssistantFilterResolution<TId> Ambiguous<TId>(
        IReadOnlyList<FilterCandidate<TId>> candidates,
        string field)
        where TId : struct
    {
        var safeCandidates = candidates.Take(10).Select(candidate => new
        {
            candidate.Id,
            candidate.Code,
            candidate.Name,
        }).ToArray();
        return new AssistantFilterResolution<TId>(
            null,
            false,
            AssistantReportToolPayload.AmbiguousFilter(field, safeCandidates).Error);
    }

    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();
}

internal sealed record FilterCandidate<TId>(TId Id, string? Code, string Name)
    where TId : struct;

internal sealed record AssistantFilterResolution<TId>(
    TId? Value,
    bool IsNoMatch,
    AssistantReportToolPayloadError? Error)
    where TId : struct
{
    public static AssistantFilterResolution<TId> Resolved(TId value) => new(value, false, null);
    public static AssistantFilterResolution<TId> Unfiltered() => new(null, false, null);
    public static AssistantFilterResolution<TId> NoMatch() => new(null, true, null);
}
