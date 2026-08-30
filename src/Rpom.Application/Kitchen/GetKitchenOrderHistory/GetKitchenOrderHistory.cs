using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Common;
using Rpom.Domain.Common;
using Rpom.Domain.Operations;
using Rpom.Domain.Sales;

namespace Rpom.Application.Kitchen.GetKitchenOrderHistory;

/// <summary>
///     Lịch sử KDS của khu bếp trong 1 NGÀY — các món/đợt đã **kết thúc** (DONE/CANCELLED), tức phần bù
///     của <c>GetKitchenOrders</c> (màn live chỉ hiện PENDING/PROCESSING/READY). Không phụ thuộc ticket còn
///     OPEN. Grouped by Area → Đợt (Order) → Item, giống màn live. Truyền <c>date</c> để xem ngày khác
///     (mặc định hôm nay, theo UTC). Permission <c>kds:view</c>.
/// </summary>
public static class GetKitchenOrderHistory
{
    private static readonly string[] TerminalStatuses =
        [OrderItemStatus.Done, OrderItemStatus.Cancelled];

    public sealed record Query(DateOnly? Date) : IQuery<Response>;

    public sealed record Response(
        int KitchenStationId,
        string KitchenStationName,
        DateOnly Date,
        IReadOnlyList<AreaGroup> Areas);

    public sealed record AreaGroup(int AreaId, string AreaName, IReadOnlyList<KitchenOrder> Orders);

    public sealed record KitchenOrder(
        long OrderId,
        short OrderNumber,
        string OrderStatus,
        DateTime? SentAt,
        long TicketId,
        string TicketCode,
        int TableId,
        string TableCode,
        IReadOnlyList<KitchenItem> Items);

    public sealed record KitchenItem(
        bool IsSetComponent,
        long Id,
        long? ParentOrderItemId,
        string? ParentSetName,
        int ItemId,
        string? ItemCode,
        string ItemName,
        decimal Quantity,
        string? UomCode,
        string Status,
        DateTime SentAt,
        DateTime? StartCookAt,
        DateTime? ReadyAt,
        DateTime? DoneAt,
        string? Notes,
        bool IsReturn,
        bool? ParentIsReturn);

    private sealed record Flat(
        int AreaId, string AreaName,
        long OrderId, short OrderNo, string OrderStatus, DateTime? OrderSentAt,
        long TicketId, string TicketCode, int TableId, string TableCode,
        bool IsSetComponent, long Id, long? ParentOrderItemId, string? ParentSetName,
        int ItemId, string? ItemCode, string ItemName, decimal Quantity, string? UomCode,
        string Status, DateTime ItemSentAt, DateTime? StartCookAt, DateTime? ReadyAt, DateTime? DoneAt,
        string? Notes, bool IsReturn, bool? ParentIsReturn);

    internal sealed class Handler(IDbContext db, ICurrentStaff currentStaff, IDateTimeProvider clock)
        : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            int? stationId = currentStaff.KitchenStationId;
            if (stationId is null) return Result.Failure<Response>(KitchenStationErrors.NotSelected);

            var station = await db.KitchenStations
                .Where(s => s.Id == stationId.Value && s.IsActive)
                .Select(s => new { s.Id, s.Name })
                .FirstOrDefaultAsync(ct);
            if (station is null) return Result.Failure<Response>(KitchenStationErrors.NotFound);

            // "Hôm nay" và ranh giới ngày đều theo giờ Việt Nam: neo vào 00:00 UTC thì lịch sử
            // ca đêm (00:00–07:00) rơi nhầm sang ngày hôm trước.
            DateOnly day = request.Date ?? VietnamTime.DateOf(clock.UtcNow);
            (DateTime dayStart, DateTime dayEnd) = VietnamTime.UtcRange(day);

            // (a) Món đơn thuộc station, đã terminal, gửi bếp trong ngày.
            var lineRows = await db.OrderItems
                .Where(oi => oi.KitchenStationId == stationId.Value
                             && TerminalStatuses.Contains(oi.Status)
                             && oi.SentAt >= dayStart && oi.SentAt < dayEnd)
                .Select(oi => new Flat(
                    oi.Ticket.AreaId, oi.Ticket.Area.Name,
                    oi.OrderId, oi.Order.OrderNumber, oi.Order.Status, oi.Order.SentAt,
                    oi.TicketId, oi.Ticket.Code, oi.Ticket.TableId, oi.Ticket.Table.Code,
                    false, oi.Id, null, null,
                    oi.ItemId, oi.ItemCode, oi.ItemName, oi.Quantity, oi.UomCode,
                    oi.Status, oi.SentAt, oi.StartCookAt, oi.ReadyAt, oi.DoneAt, oi.Notes,
                    oi.OriginalOrderItemId != null, null))
                .ToListAsync(ct);

            // (b) Thành phần set menu thuộc station, đã terminal, gửi bếp trong ngày.
            var compRows = await db.OrderItemDetails
                .Where(d => d.KitchenStationId == stationId.Value
                            && TerminalStatuses.Contains(d.Status)
                            && d.OrderItem.SentAt >= dayStart && d.OrderItem.SentAt < dayEnd)
                .Select(d => new Flat(
                    d.OrderItem.Ticket.AreaId, d.OrderItem.Ticket.Area.Name,
                    d.OrderItem.OrderId, d.OrderItem.Order.OrderNumber, d.OrderItem.Order.Status, d.OrderItem.Order.SentAt,
                    d.OrderItem.TicketId, d.OrderItem.Ticket.Code, d.OrderItem.Ticket.TableId, d.OrderItem.Ticket.Table.Code,
                    true, (long)d.Id, d.OrderItemId, d.OrderItem.ItemName,
                    d.ItemId, null, d.ItemName, d.Quantity * d.OrderItem.Quantity, null,
                    d.Status, d.OrderItem.SentAt, d.StartCookAt, d.ReadyAt, d.DoneAt, d.OrderItem.Notes,
                    d.OrderItem.OriginalOrderItemId != null, d.OrderItem.OriginalOrderItemId != null))
                .ToListAsync(ct);

            var all = lineRows.Concat(compRows).ToList();

            var areas = all
                .GroupBy(r => new { r.AreaId, r.AreaName })
                .OrderBy(ga => ga.Key.AreaName)
                .Select(ga => new AreaGroup(
                    ga.Key.AreaId, ga.Key.AreaName,
                    ga.GroupBy(r => new
                    {
                        r.OrderId, r.OrderNo, r.OrderStatus, r.OrderSentAt,
                        r.TicketId, r.TicketCode, r.TableId, r.TableCode
                    })
                        // Lịch sử: mới nhất lên đầu.
                        .OrderByDescending(go => go.Key.OrderSentAt).ThenByDescending(go => go.Key.OrderId)
                        .Select(go => new KitchenOrder(
                            go.Key.OrderId, go.Key.OrderNo, go.Key.OrderStatus, go.Key.OrderSentAt,
                            go.Key.TicketId, go.Key.TicketCode, go.Key.TableId, go.Key.TableCode,
                            go.OrderBy(x => x.ItemSentAt).ThenBy(x => x.IsSetComponent).ThenBy(x => x.Id)
                                .Select(x => new KitchenItem(
                                    x.IsSetComponent, x.Id, x.ParentOrderItemId, x.ParentSetName,
                                    x.ItemId, x.ItemCode, x.ItemName, x.Quantity, x.UomCode,
                                    x.Status, x.ItemSentAt, x.StartCookAt, x.ReadyAt, x.DoneAt, x.Notes,
                                    x.IsReturn, x.ParentIsReturn))
                                .ToList()))
                        .ToList()))
                .ToList();

            return Result.Success(new Response(station.Id, station.Name, day, areas));
        }
    }
}
