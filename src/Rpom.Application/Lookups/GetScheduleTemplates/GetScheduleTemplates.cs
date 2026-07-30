using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;

namespace Rpom.Application.Lookups.GetScheduleTemplates;

/// <summary>
///     Lookup: ALL schedule templates regardless of <c>IsActive</c> (active + inactive) — for management
///     screens that need to see/toggle inactive ones. Contrast with
///     <see cref="ListScheduleTemplates.ListScheduleTemplates" /> which returns active-only.
/// </summary>
public static class GetScheduleTemplates
{
    public sealed record Query : IQuery<IReadOnlyList<TemplateItem>>;

    public sealed record TemplateItem(int Id, string Name, string? Description, bool IsActive, int LineCount);

    internal sealed class Handler(IDbContext dbContext) : IQueryHandler<Query, IReadOnlyList<TemplateItem>>
    {
        public async Task<Result<IReadOnlyList<TemplateItem>>> Handle(Query request, CancellationToken ct)
        {
            List<TemplateItem> rows = await dbContext.ScheduleTemplates
                .OrderByDescending(x => x.IsActive).ThenBy(x => x.Name)
                .Select(x => new TemplateItem(x.Id, x.Name, x.Description, x.IsActive, x.Lines.Count))
                .ToListAsync(ct);

            return Result.Success<IReadOnlyList<TemplateItem>>(rows);
        }
    }
}
