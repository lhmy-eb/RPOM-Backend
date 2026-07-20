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
        int RequesterStaffAccountId, string RequesterName,
        int TargetStaffAccountId, string TargetName,
        DateTime EarliestShiftStartAt, string Status, DateTime CreatedAt);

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
                orderby r.CreatedAt descending
                select new Response(
                    r.Id,
                    r.RequesterStaffAccountId, requester.FullName,
                    r.TargetStaffAccountId, target.FullName,
                    r.EarliestShiftStartAt, r.Status, r.CreatedAt))
                .ToListAsync(ct);

            return Result.Success<IReadOnlyList<Response>>(rows);
        }
    }
}
