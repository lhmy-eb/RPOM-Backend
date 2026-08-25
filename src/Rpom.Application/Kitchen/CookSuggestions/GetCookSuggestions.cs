using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Kitchen;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Configuration;
using Rpom.Domain.Common;
using Rpom.Domain.Operations;
using Rpom.Domain.Sales;

namespace Rpom.Application.Kitchen.CookSuggestions;

/// <summary>
///     Advisory "cook next" list for the caller's station: the top-N PENDING dishes ranked by ATC.
///     Read-only and additive — the KDS board keeps its own FIFO ordering; this only suggests.
/// </summary>
public static class GetCookSuggestions
{
    public sealed record Query : IQuery<Response>;

    public sealed record Response(
        int KitchenStationId, string KitchenStationName, IReadOnlyList<Suggestion> Suggestions);

    public sealed record Suggestion(
        int Rank, bool IsSetComponent, long Id, long? ParentOrderItemId, long OrderId,
        long TicketId, string TicketCode, int TableId, string TableCode,
        int ItemId, string ItemName, decimal Quantity,
        DateTime SentAt, double EstCookMinutes, double DueInMinutes, double Score,
        bool IsRushed, bool IsLate, bool IsPinned, IReadOnlyList<string> Reasons);

    private sealed record Row(
        bool IsSetComponent, long Id, long? ParentOrderItemId, long OrderId,
        long TicketId, string TicketCode, int TableId, string TableCode,
        int ItemId, string ItemName, decimal Quantity, DateTime SentAt, int? PrepMinutes,
        bool IsRushed, bool IsLate, bool IsVipArea);

    internal sealed class Handler(
        IDbContext db, ICurrentStaff currentStaff, ICookTimeEstimator estimator,
        IDateTimeProvider clock, IConfigValueService config) : IQueryHandler<Query, Response>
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

            bool enabled = await config.GetBoolAsync(ConfigCodes.KitchenAtcEnabled, true, ct);
            if (!enabled) return Result.Success(new Response(station.Id, station.Name, []));

            // (a) Món đơn PENDING thuộc station, loại bỏ dòng trả hàng (refund) — không nấu refund.
            var lineRows = await db.OrderItems
                .Where(oi => oi.KitchenStationId == stationId.Value
                             && oi.Status == OrderItemStatus.Pending
                             && oi.OriginalOrderItemId == null
                             && (oi.Order.Status == OrderStatus.Sent || oi.Order.Status == OrderStatus.Processing)
                             && oi.Ticket.Status == TicketStatus.Open)
                .Select(oi => new Row(
                    false, oi.Id, null, oi.OrderId,
                    oi.TicketId, oi.Ticket.Code, oi.Ticket.TableId, oi.Ticket.Table.Code,
                    oi.ItemId, oi.ItemName, oi.Quantity, oi.SentAt, oi.Item.PrepMinutes,
                    oi.IsRushed, oi.IsLate, oi.Ticket.Table.Area.IsVip))
                .ToListAsync(ct);

            // (b) Thành phần set menu PENDING thuộc station. Dùng SentAt/IsRushed của OrderItem cha
            // (component không có SentAt riêng); IsLate và PrepMinutes lấy của chính component.
            var compRows = await db.OrderItemDetails
                .Where(d => d.KitchenStationId == stationId.Value
                            && d.Status == OrderItemStatus.Pending
                            && d.OrderItem.OriginalOrderItemId == null
                            && (d.OrderItem.Order.Status == OrderStatus.Sent
                                || d.OrderItem.Order.Status == OrderStatus.Processing)
                            && d.OrderItem.Ticket.Status == TicketStatus.Open)
                .Select(d => new Row(
                    true, (long)d.Id, d.OrderItemId, d.OrderItem.OrderId,
                    d.OrderItem.TicketId, d.OrderItem.Ticket.Code, d.OrderItem.Ticket.TableId, d.OrderItem.Ticket.Table.Code,
                    d.ItemId, d.ItemName, d.Quantity * d.OrderItem.Quantity, d.OrderItem.SentAt, d.Item.PrepMinutes,
                    d.OrderItem.IsRushed, d.IsLate, d.OrderItem.Ticket.Table.Area.IsVip))
                .ToListAsync(ct);

            var rows = lineRows.Concat(compRows).ToList();
            if (rows.Count == 0) return Result.Success(new Response(station.Id, station.Name, []));

            var pinnedOrderIds = (await db.KitchenOrderPins
                .Where(p => p.KitchenStationId == stationId.Value)
                .Select(p => p.OrderId)
                .ToListAsync(ct)).ToHashSet();

            IReadOnlyDictionary<int, double> pById = await estimator.GetMedianMinutesAsync(
                rows.Select(r => r.ItemId).Distinct().ToList(), ct);

            double k = (double)await config.GetDecimalAsync(ConfigCodes.KitchenAtcK, 2.0m, ct);
            int topN = await config.GetIntAsync(ConfigCodes.KitchenAtcTopN, 5, ct);
            int defaultPrep = await config.GetIntAsync(ConfigCodes.KitchenLateThresholdMinutes, 15, ct);
            int nearDue = await config.GetIntAsync(ConfigCodes.KitchenAtcNearDueMinutes, 5, ct);
            int quick = await config.GetIntAsync(ConfigCodes.KitchenAtcQuickMinutes, 4, ct);
            double vipBonus = (double)await config.GetDecimalAsync(ConfigCodes.KitchenAtcVipAreaWeightBonus, 1.0m, ct);

            var candidates = rows.Select(r => new CookCandidate(
                r.IsSetComponent, r.Id, r.ParentOrderItemId, r.OrderId,
                r.TicketId, r.TicketCode, r.TableId, r.TableCode,
                r.ItemId, r.ItemName, r.Quantity, r.SentAt, r.PrepMinutes,
                pById.TryGetValue(r.ItemId, out double p) ? p : Math.Max(1, defaultPrep),
                r.IsRushed, pinnedOrderIds.Contains(r.OrderId), r.IsLate,
                r.IsVipArea)).ToList();

            var ranked = CookSuggestionScorer.Rank(candidates, clock.UtcNow, k, defaultPrep, topN, vipBonus);

            var suggestions = ranked.Select((s, i) => new Suggestion(
                i + 1, s.Candidate.IsSetComponent, s.Candidate.Id, s.Candidate.ParentOrderItemId, s.Candidate.OrderId,
                s.Candidate.TicketId, s.Candidate.TicketCode, s.Candidate.TableId, s.Candidate.TableCode,
                s.Candidate.ItemId, s.Candidate.ItemName, s.Candidate.Quantity,
                s.Candidate.SentAt, s.Candidate.P, s.DueInMinutes, s.Score,
                s.Candidate.IsRushed, s.Candidate.IsLate, s.Candidate.IsPinned,
                Reasons(s, nearDue, quick, vipBonus > 0))).ToList();

            return Result.Success(new Response(station.Id, station.Name, suggestions));
        }

        // Display-only labels for the UI badges; they never affect ranking.
        private static IReadOnlyList<string> Reasons(ScoredCandidate s, int nearDue, int quick, bool vipActive)
        {
            var r = new List<string>();
            if (s.Candidate.IsRushed) r.Add("RUSHED");
            if (s.Candidate.IsPinned) r.Add("PINNED");
            // Only badge VIP when the weight bonus is on — otherwise it did not affect ranking.
            if (vipActive && s.Candidate.IsVipArea) r.Add("VIP");
            if (s.Candidate.IsLate || s.DueInMinutes < 0) r.Add("LATE");
            else if (s.Slack <= nearDue) r.Add("NEAR_DUE");
            if (s.Candidate.P <= quick) r.Add("QUICK");
            return r;
        }
    }
}
