using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Scheduling;

namespace Rpom.Application.Schedules.ListSchedules;

/// <summary>Week-picker list for the manager. Excludes scrapped (DELETED) schedules.</summary>
public static class ListSchedules
{
    public sealed record Query(DateOnly? FromWeek, DateOnly? ToWeek) : IQuery<IReadOnlyList<Response>>;

    public sealed record Response(
        int Id, DateOnly WeekStartDate, string Status, DateTime? PublishedAt,
        string GenerationType, int? SourceTemplateId, string? SourceTemplateName);

    internal sealed class Handler(IDbContext dbContext) : IQueryHandler<Query, IReadOnlyList<Response>>
    {
        public async Task<Result<IReadOnlyList<Response>>> Handle(Query request, CancellationToken ct)
        {
            IQueryable<Schedule> q = dbContext.Schedules.Where(s => s.Status != ScheduleStatus.Deleted);
            if (request.FromWeek is DateOnly f) q = q.Where(s => s.WeekStartDate >= f);
            if (request.ToWeek is DateOnly t) q = q.Where(s => s.WeekStartDate <= t);

            List<Response> rows = await (
                from s in q
                join tpl in dbContext.ScheduleTemplates on s.SourceTemplateId equals (int?)tpl.Id into tplj
                from tpl in tplj.DefaultIfEmpty()
                orderby s.WeekStartDate descending
                select new Response(
                    s.Id, s.WeekStartDate, s.Status, s.PublishedAt,
                    s.GenerationType, s.SourceTemplateId, tpl != null ? tpl.Name : null))
                .ToListAsync(ct);

            return Result.Success<IReadOnlyList<Response>>(rows);
        }
    }
}
