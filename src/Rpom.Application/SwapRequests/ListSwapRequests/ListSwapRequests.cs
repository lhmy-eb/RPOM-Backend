using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Domain.Common;
using Rpom.Domain.Scheduling;

namespace Rpom.Application.SwapRequests.ListSwapRequests;

/// <summary>
///     Manager view (all, optionally by status) or staff view (<paramref name="Mine" /> = own requests,
///     as requester or target).
/// </summary>
public static class ListSwapRequests
{
    public sealed record Query(string? Status, bool Mine) : IQuery<IReadOnlyList<Response>>;

    public sealed record Response(
        int Id,
        int RequesterStaffAccountId, string RequesterName, string RequesterRoleName,
        int TargetStaffAccountId, string TargetName,
        DateOnly RequesterWorkDate, string RequesterShiftName,
        TimeOnly RequesterBeginTime, TimeOnly RequesterEndTime,
        DateOnly TargetWorkDate, string TargetShiftName,
        TimeOnly TargetBeginTime, TimeOnly TargetEndTime,
        DateTime EarliestShiftStartAt, string Status, DateTime CreatedAt,
        string? Reason, string? ReviewNote,
        int? ReviewedByStaffAccountId, string? ReviewedByStaffAccountName);

    internal sealed class Handler(IDbContext db, ICurrentStaff currentStaff)
        : IQueryHandler<Query, IReadOnlyList<Response>>
    {
        public async Task<Result<IReadOnlyList<Response>>> Handle(Query request, CancellationToken ct)
        {
            IQueryable<ShiftSwapRequest> q = db.ShiftSwapRequests;

            if (request.Mine)
            {
                int me = currentStaff.StaffAccountId;
                q = q.Where(r => r.RequesterStaffAccountId == me || r.TargetStaffAccountId == me);
            }

            if (!string.IsNullOrWhiteSpace(request.Status))
            {
                string status = request.Status.Trim().ToUpperInvariant();
                q = q.Where(r => r.Status == status);
            }

            List<Response> rows = await (
                from r in q
                join requester in db.StaffAccounts on r.RequesterStaffAccountId equals requester.Id
                join target in db.StaffAccounts on r.TargetStaffAccountId equals target.Id
                join role in db.Roles on requester.RoleId equals role.Id
                join reqAsn in db.ScheduleAssignments on r.RequesterAssignmentId equals reqAsn.Id
                join tgtAsn in db.ScheduleAssignments on r.TargetAssignmentId equals tgtAsn.Id
                join reqShift in db.Shifts on reqAsn.ShiftId equals reqShift.Id
                join tgtShift in db.Shifts on tgtAsn.ShiftId equals tgtShift.Id
                join rvw in db.StaffAccounts on r.ReviewedByStaffAccountId equals rvw.Id into rvwJoin
                from reviewer in rvwJoin.DefaultIfEmpty()
                orderby r.CreatedAt descending
                select new Response(
                    r.Id,
                    r.RequesterStaffAccountId, requester.FullName, role.Name,
                    r.TargetStaffAccountId, target.FullName,
                    reqAsn.WorkDate, reqShift.Name, reqShift.BeginTime, reqShift.EndTime,
                    tgtAsn.WorkDate, tgtShift.Name, tgtShift.BeginTime, tgtShift.EndTime,
                    r.EarliestShiftStartAt, r.Status, r.CreatedAt,
                    r.Reason, r.ReviewNote,
                    r.ReviewedByStaffAccountId, reviewer != null ? reviewer.FullName : null))
                .ToListAsync(ct);

            return Result.Success<IReadOnlyList<Response>>(rows);
        }
    }
}
