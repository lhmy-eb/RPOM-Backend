using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.Tables;
using Rpom.Application.Cashier;
using Rpom.Application.Configuration;
using Rpom.Application.Reservation;
using Rpom.Domain.Common;
using Rpom.Domain.Reservation;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales;

namespace Rpom.Application.Cashier.GetFloorPlan;

public static class GetFloorPlan
{
    public sealed record Query(int CounterId) : IQuery<Response>;

    public sealed record Response(
        int CounterId,
        string CounterName,
        DateTime ServerTime,
        string Mode,
        FloorStats Stats,
        IReadOnlyList<AreaDto> Areas);

    public sealed record FloorStats(
        int OpenTicketCount,
        int GuestCount,
        decimal TotalAmount,
        int OccupiedTableCount);

    public sealed record AreaDto(
        int AreaId,
        string AreaName,
        short DisplayOrder,
        decimal ServiceChargePercent,
        FloorStats Stats,
        IReadOnlyList<TableDto> Tables);

    public sealed record TableDto(
        int TableId,
        string TableCode,
        int SeatCount,
        string Status, // AVAILABLE | OCCUPIED
        int OpenTicketCount,
        int? PrimaryTableId,
        string? OwnershipRole,
        TicketBrief? LatestTicket,
        ReservationBrief? UpcomingReservation,
        int? LockedByStaffId, // null when free or stale
        string? LockedByName,
        DateTime? LockedSince);

    public sealed record TicketBrief(
        long TicketId,
        string TicketCode,
        short GuestCount,
        string? WaiterName,
        DateTime OpenedAt,
        int DurationMinutes,
        decimal Subtotal,
        decimal TotalAmount,
        bool HasUnsentItems);

    public sealed record ReservationBrief(
        long ReservationId,
        string CustomerName,
        string CustomerPhone,
        short GuestCount,
        DateTime TargetTime,
        string Status);

    internal sealed class Handler(
        IDbContext db,
        IDateTimeProvider clock,
        IConfigValueService config,
        ITicketTableModeService modeService) : IQueryHandler<Query, Response>
    {
        /// <summary>One ticket's presence on one table. Role is PRIMARY, SECONDARY or SPLIT.</summary>
        private sealed record PresenceRow(
            int TableId,
            string Role,
            int PrimaryTableId,
            long TicketId,
            string TicketCode,
            short GuestCount,
            DateTime OpenedAt,
            decimal Subtotal,
            decimal TotalAmount,
            string? WaiterName);

        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            var counter = await db.Counters
                .Where(c => c.Id == request.CounterId && c.IsActive)
                .Select(c => new { c.Id, c.Name })
                .FirstOrDefaultAsync(ct);
            if (counter is null)
            {
                return Result.Failure<Response>(CounterErrors.NotFound);
            }

            DateTime now = clock.UtcNow;
            int preBuffer = await config.GetIntAsync(
                ConfigCodes.ReservationPreBufferMinutes, 30, ct);
            int grace = await config.GetIntAsync(
                ConfigCodes.ReservationGracePeriodMinutes, 30, ct);
            int lockTtl = await config.GetIntAsync(
                ConfigCodes.TableLockTtlSeconds, ITableOperationGuard.DefaultTtlSeconds, ct);
            TicketTableMode mode = await modeService.GetModeAsync(ct);

            var areas = await db.Areas
                .Where(a => a.CounterId == counter.Id && a.IsActive)
                .OrderBy(a => a.DisplayOrder)
                .Select(a => new { a.Id, a.Name, a.DisplayOrder, a.ServiceChargePercent })
                .ToListAsync(ct);
            var areaIds = areas.Select(a => a.Id).ToList();

            var tables = await db.Tables
                .Where(t => areaIds.Contains(t.AreaId) && t.IsActive)
                .OrderBy(t => t.AreaId).ThenBy(t => t.Code)
                .Select(t => new { t.Id, t.AreaId, t.Code, t.SeatCount })
                .ToListAsync(ct);
            var tableIds = tables.Select(t => t.Id).ToList();

            // Ownership rows are the source of truth. A Restaurant ticket therefore appears
            // on every physical card it owns while its monetary/guest totals stay deduplicated.
            List<PresenceRow> ownedRows = await db.TicketTableAssignments
                .Where(row => tableIds.Contains(row.TableId)
                              && row.Ticket.Status == TicketStatus.Open)
                .Select(row => new PresenceRow(
                    row.TableId,
                    row.IsPrimary ? "PRIMARY" : "SECONDARY",
                    row.Ticket.TableId,
                    row.Ticket.Id,
                    row.Ticket.Code,
                    row.Ticket.GuestCount,
                    row.Ticket.OpenedAt,
                    row.Ticket.Subtotal,
                    row.Ticket.TotalAmount,
                    row.Ticket.WaiterStaff != null ? row.Ticket.WaiterStaff.FullName : null))
                .ToListAsync(ct);

            // Phiếu tách không có dòng assignment nhưng khách vẫn ngồi ở bàn — không union thì
            // card bàn sẽ rỗng sau khi phiếu chủ đóng và không ai chạm tới được để thu tiền.
            List<PresenceRow> splitRows = await SplitTicketRules
                .ResidentSplitTickets(db, tableIds)
                .Select(ticket => new PresenceRow(
                    ticket.TableId,
                    "SPLIT",
                    ticket.TableId,
                    ticket.Id,
                    ticket.Code,
                    ticket.GuestCount,
                    ticket.OpenedAt,
                    ticket.Subtotal,
                    ticket.TotalAmount,
                    ticket.WaiterStaff != null ? ticket.WaiterStaff.FullName : null))
                .ToListAsync(ct);

            List<PresenceRow> ownerships = [.. ownedRows, .. splitRows];
            ownerships = ownerships.OrderByDescending(row => row.OpenedAt).ToList();
            var openTicketIds = ownerships.Select(t => t.TicketId).Distinct().ToList();

            // HasUnsentItems flag computed in-memory: set of ticket-ids that have a DRAFT
            // order containing >= 1 CartItem. Avoids a nested .Any() inside the projection
            // which is risky for EF translation.
            List<long> ticketsWithUnsentItems = await db.Orders
                .Where(o => openTicketIds.Contains(o.TicketId)
                            && o.Status == OrderStatus.Draft
                            && db.CartItems.Any(ci => ci.OrderId == o.Id))
                .Select(o => o.TicketId)
                .Distinct()
                .ToListAsync(ct);
            var unsentTicketIds = ticketsWithUnsentItems.ToHashSet();

            // Upcoming reservations for these tables (booked tables via the junction).
            var reservations = await db.ReservationTables
                .Where(rt => tableIds.Contains(rt.TableId)
                             && rt.Reservation.Status == ReservationStatus.Booked)
                .Select(rt => new
                {
                    rt.Reservation.Id,
                    rt.TableId,
                    rt.Reservation.CustomerName,
                    rt.Reservation.CustomerPhone,
                    rt.Reservation.GuestCount,
                    rt.Reservation.TargetTime,
                    rt.Reservation.Status
                })
                .ToListAsync(ct);

            // Locks are canonical on the primary table and projected onto every secondary.
            DateTime lockCutoff = now.AddSeconds(-lockTtl);
            List<int> canonicalTableIds = ownerships.Select(x => x.PrimaryTableId)
                .Concat(tableIds)
                .Distinct()
                .ToList();
            var liveLocks = await db.TableLocks
                .Where(l => canonicalTableIds.Contains(l.TableId) && l.LastHeartbeatAt >= lockCutoff)
                .Select(l => new { l.TableId, l.StaffAccountId, l.StaffName, l.AcquiredAt })
                .ToListAsync(ct);
            var lockByTable = liveLocks.ToDictionary(l => l.TableId);

            var ticketsByTable = ownerships.GroupBy(t => t.TableId)
                .ToDictionary(g => g.Key, g => g.ToList());

            FloorStats StatsFor(IEnumerable<int> scopedTableIds)
            {
                HashSet<int> scoped = scopedTableIds.ToHashSet();
                var scopedOwnerships = ownerships.Where(x => scoped.Contains(x.TableId)).ToList();
                var uniqueTickets = scopedOwnerships.GroupBy(x => x.TicketId)
                    .Select(group => group.First())
                    .ToList();
                return new FloorStats(
                    uniqueTickets.Count,
                    uniqueTickets.Sum(x => (int)x.GuestCount),
                    uniqueTickets.Sum(x => x.TotalAmount),
                    scopedOwnerships.Select(x => x.TableId).Distinct().Count());
            }

            var areaDtos = areas.Select(a => new AreaDto(
                    a.Id, a.Name, a.DisplayOrder, a.ServiceChargePercent,
                    StatsFor(tables.Where(t => t.AreaId == a.Id).Select(t => t.Id)),
                    tables.Where(t => t.AreaId == a.Id).Select(t =>
                    {
                        var ts = ticketsByTable.GetValueOrDefault(t.Id) ?? new();
                        var latest = ts.FirstOrDefault();
                        var upcoming = reservations
                            .Where(r => r.TableId == t.Id
                                        && ReservationWindow.IsHeld(r.TargetTime, preBuffer, grace, now))
                            .OrderBy(r => r.TargetTime)
                            .FirstOrDefault();

                        int? primaryTableId = latest?.PrimaryTableId;
                        var lk = primaryTableId.HasValue
                            ? lockByTable.GetValueOrDefault(primaryTableId.Value)
                            : lockByTable.GetValueOrDefault(t.Id);

                        return new TableDto(
                            t.Id, t.Code, t.SeatCount,
                            ts.Count > 0 ? "OCCUPIED" : "AVAILABLE",
                            ts.Select(x => x.TicketId).Distinct().Count(),
                            primaryTableId,
                            latest?.Role,
                            latest is null
                                ? null
                                : new TicketBrief(
                                    latest.TicketId, latest.TicketCode, latest.GuestCount, latest.WaiterName,
                                    latest.OpenedAt, (int)(now - latest.OpenedAt).TotalMinutes,
                                    latest.Subtotal, latest.TotalAmount,
                                    unsentTicketIds.Contains(latest.TicketId)),
                            upcoming is null
                                ? null
                                : new ReservationBrief(
                                    upcoming.Id, upcoming.CustomerName, upcoming.CustomerPhone,
                                    upcoming.GuestCount, upcoming.TargetTime, upcoming.Status),
                            lk?.StaffAccountId, lk?.StaffName, lk?.AcquiredAt);
                    }).ToList()))
                .ToList();

            string serializedMode = mode == TicketTableMode.Restaurant
                ? "RESTAURANT"
                : "QUICK_SERVICE";
            return Result.Success(new Response(
                counter.Id,
                counter.Name,
                now,
                serializedMode,
                StatsFor(tableIds),
                areaDtos));
        }
    }
}
