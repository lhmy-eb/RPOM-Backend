using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Scheduling;

namespace Rpom.Application.Schedules.GetSchedule;

/// <summary>Manager view: schedule header + flat assignment rows (grid = shift × Mon–Sun).</summary>
public static class GetSchedule
{
    public sealed record Query(int Id) : IQuery<Response>;

    public sealed record Response(
        int Id, DateOnly WeekStartDate, string Status, DateTime? PublishedAt,
        string GenerationType, int? SourceTemplateId, string? SourceTemplateName,
        IReadOnlyList<Assignment> Assignments);

    public sealed record Assignment(
        int Id, DateOnly WorkDate, int ShiftId, string ShiftName, int RoleId, string RoleName,
        int? StaffAccountId, string? StaffFullName, int Version);

    internal sealed class Handler(IDbContext dbContext) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            Schedule? s = await dbContext.Schedules
                .FirstOrDefaultAsync(x => x.Id == request.Id, ct);
            if (s is null)
            {
                return Result.Failure<Response>(ScheduleErrors.NotFound);
            }

            string? sourceTemplateName = s.SourceTemplateId is int tplId
                ? await dbContext.ScheduleTemplates.Where(t => t.Id == tplId).Select(t => t.Name).FirstOrDefaultAsync(ct)
                : null;

            List<Assignment> rows = await (
                from a in dbContext.ScheduleAssignments
                join sh in dbContext.Shifts on a.ShiftId equals sh.Id
                join r in dbContext.Roles on a.RoleId equals r.Id
                join st in dbContext.StaffAccounts on a.StaffAccountId equals (int?)st.Id into stj
                from st in stj.DefaultIfEmpty()
                where a.ScheduleId == s.Id
                orderby a.WorkDate, sh.BeginTime, r.Name
                select new Assignment(
                    a.Id, a.WorkDate, a.ShiftId, sh.Name, a.RoleId, r.Name,
                    a.StaffAccountId, st != null ? st.FullName : null, a.Version))
                .ToListAsync(ct);

            return Result.Success(new Response(
                s.Id, s.WeekStartDate, s.Status, s.PublishedAt,
                s.GenerationType, s.SourceTemplateId, sourceTemplateName, rows));
        }
    }
}
