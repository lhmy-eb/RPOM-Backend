using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Domain.Common;
using Rpom.Domain.Scheduling;

namespace Rpom.Application.SwapRequests.ListMySwapRequests;

/// <summary>
///     Staff view of own swap requests, split into two lists: <see cref="Response.Created" /> (requests the
///     current user raised, as requester) and <see cref="Response.Incoming" /> (requests where the current
///     user is the target and must respond). Optional status filter applies to both.
/// </summary>
public static class ListMySwapRequests
{
    public sealed record Query(string? Status) : IQuery<Response>;

    public sealed record Response(
        IReadOnlyList<Item> Created,
        IReadOnlyList<Item> Incoming);

    public sealed record Item(
        int Id,
        int RequesterStaffAccountId, string RequesterName,
        int TargetStaffAccountId, string TargetName,
        DateTime EarliestShiftStartAt, string Status, DateTime CreatedAt,
        string? Reason,
        int? ReviewedByStaffAccountId, string? ReviewedByStaffAccountName);

    internal sealed class Handler(IDbContext db, ICurrentStaff currentStaff)
        : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            int me = currentStaff.StaffAccountId;

            IQueryable<ShiftSwapRequest> q =
                db.ShiftSwapRequests.Where(r => r.RequesterStaffAccountId == me || r.TargetStaffAccountId == me);

            if (!string.IsNullOrWhiteSpace(request.Status))
            {
                string status = request.Status.Trim().ToUpperInvariant();
                q = q.Where(r => r.Status == status);
            }

            List<Item> rows = await (
                from r in q
                join requester in db.StaffAccounts on r.RequesterStaffAccountId equals requester.Id
                join target in db.StaffAccounts on r.TargetStaffAccountId equals target.Id
                join rvw in db.StaffAccounts on r.ReviewedByStaffAccountId equals rvw.Id into rvwJoin
                from reviewer in rvwJoin.DefaultIfEmpty()
                orderby r.CreatedAt descending
                select new Item(
                    r.Id,
                    r.RequesterStaffAccountId, requester.FullName,
                    r.TargetStaffAccountId, target.FullName,
                    r.EarliestShiftStartAt, r.Status, r.CreatedAt,
                    r.Reason,
                    r.ReviewedByStaffAccountId, reviewer != null ? reviewer.FullName : null))
                .ToListAsync(ct);

            List<Item> created = rows.Where(x => x.RequesterStaffAccountId == me).ToList();
            List<Item> incoming = rows.Where(x => x.TargetStaffAccountId == me).ToList();

            return Result.Success(new Response(created, incoming));
        }
    }
}
