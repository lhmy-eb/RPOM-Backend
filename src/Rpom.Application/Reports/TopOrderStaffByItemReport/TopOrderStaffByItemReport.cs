using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.Reports.TopOrderStaffByItemReport;

public static class TopOrderStaffByItemReport
{
    public sealed record Query(
        ReportFilter Filter,
        int? ItemId = null,
        string? Search = null) : IQuery<IReadOnlyList<Response>>;

    public sealed record Response(
        int ItemId,
        string ItemCode,
        string ItemName,
        string UomCode,
        decimal TotalQuantity,
        IReadOnlyList<StaffRank> TopStaff);

    public sealed record StaffRank(
        int Rank,
        int StaffAccountId,
        string StaffName,
        decimal Quantity,
        decimal PercentageOfItemQuantity);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, IReadOnlyList<Response>>
    {
        public async Task<Result<IReadOnlyList<Response>>> Handle(Query query, CancellationToken ct)
        {
            var now = DateTime.UtcNow;
            var from = query.Filter.ResolveFrom(now);
            var to = query.Filter.ResolveTo(now);

            var lines = db.OrderItems.Where(x =>
                x.Ticket.Status == TicketStatus.Closed &&
                x.Ticket.ClosedAt >= from &&
                x.Ticket.ClosedAt <= to &&
                x.Quantity != 0 &&
                x.Status != OrderItemStatus.Cancelled &&
                x.Order.CreatedByStaffId != null);

            if (query.Filter.CounterId.HasValue)
            {
                lines = lines.Where(x => x.Ticket.CounterId == query.Filter.CounterId.Value);
            }

            if (query.Filter.AreaId.HasValue)
            {
                lines = lines.Where(x => x.Ticket.AreaId == query.Filter.AreaId.Value);
            }

            if (query.ItemId.HasValue)
            {
                lines = lines.Where(x => x.ItemId == query.ItemId.Value);
            }

            if (!string.IsNullOrWhiteSpace(query.Search))
            {
                var search = query.Search.Trim().ToLower();
                lines = lines.Where(x => x.ItemCode.ToLower().Contains(search) || x.ItemName.ToLower().Contains(search));
            }

            var raw = await lines
                .Select(x => new
                {
                    x.ItemId,
                    x.ItemCode,
                    x.ItemName,
                    x.UomCode,
                    x.Quantity,
                    StaffAccountId = x.Order.CreatedByStaffId!.Value,
                    StaffName = x.Order.CreatedByStaff!.FullName
                })
                .ToListAsync(ct);

            var reports = raw
                .GroupBy(x => new { x.ItemId, x.ItemCode, x.ItemName, x.UomCode })
                .Select(group =>
                {
                    var total = group.Sum(x => x.Quantity);
                    var topStaff = group
                        .GroupBy(x => new { x.StaffAccountId, x.StaffName })
                        .Select(staff => new { staff.Key.StaffAccountId, staff.Key.StaffName, Quantity = staff.Sum(x => x.Quantity) })
                        .OrderByDescending(x => x.Quantity)
                        .ThenBy(x => x.StaffAccountId)
                        .Take(3)
                        .Select((staff, index) => new StaffRank(
                            index + 1,
                            staff.StaffAccountId,
                            staff.StaffName,
                            staff.Quantity,
                            total == 0m ? 0m : Math.Round(staff.Quantity / total * 100m, 2, MidpointRounding.AwayFromZero)))
                        .ToList();

                    return new Response(group.Key.ItemId, group.Key.ItemCode, group.Key.ItemName, group.Key.UomCode, total, topStaff);
                })
                .OrderByDescending(x => x.TotalQuantity)
                .ThenBy(x => x.ItemId)
                .ThenBy(x => x.ItemCode, StringComparer.Ordinal)
                .ThenBy(x => x.ItemName, StringComparer.Ordinal)
                .ThenBy(x => x.UomCode, StringComparer.Ordinal)
                .ToList();

            return Result.Success<IReadOnlyList<Response>>(reports);
        }
    }
}
