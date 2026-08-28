using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.Tables;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Cashier;
using Rpom.Application.Configuration;
using Rpom.Domain.Access;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;
using Rpom.Domain.Reservation;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;
namespace Rpom.Application.Reservation.SeatReservation;

/// <summary>
///     UC-R3. Seats a reservation on actual tables that may differ from the planned tables.
///     QUICK_SERVICE opens one ticket per actual table. RESTAURANT opens one ticket owning all
///     actual tables and requires an explicit primary table.
/// </summary>
public static class SeatReservation
{
    public sealed record SeatTable(int TableId, short GuestCount);

    public sealed record Command(
        long ReservationId,
        int? PrimaryTableId,
        IReadOnlyList<SeatTable> Tables) : ICommand<Response>;

    public sealed record Response(IReadOnlyList<OpenedTicket> Tickets);

    public sealed record OpenedTicket(long TicketId, string Code, int TableId);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.ReservationId).GreaterThan(0L);
            RuleFor(x => x.Tables).NotEmpty();
            RuleForEach(x => x.Tables).ChildRules(t =>
            {
                t.RuleFor(y => y.TableId).GreaterThan(0);
                t.RuleFor(y => y.GuestCount).GreaterThan((short)0);
            });
        }
    }

    internal sealed class Handler(
        IDbContext db,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock,
        ITableOperationGuard guard,
        IConfigValueService config,
        IVersionService versionService,
        ITicketTableModeService modeService,
        ITableRowLockService rowLock,
        IReservationHoldGuard reservationHoldGuard) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            int staffId = currentStaff.StaffAccountId;
            var seatTables = request.Tables
                .GroupBy(t => t.TableId)
                .Select(g => new SeatTable(g.Key, g.First().GuestCount))
                .ToList();

            var discoveredReservation = await db.Reservations
                .AsNoTracking()
                .Where(r => r.Id == request.ReservationId)
                .Select(r => new { r.Id, r.Status, r.TargetTime })
                .FirstOrDefaultAsync(r => r.Id == request.ReservationId, ct);
            if (discoveredReservation is null)
            {
                return Result.Failure<Response>(ReservationErrors.NotFound);
            }
            if (discoveredReservation.Status != ReservationStatus.Booked)
            {
                return Result.Failure<Response>(ReservationErrors.NotBooked);
            }

            int grace = await config.GetIntAsync(ConfigCodes.ReservationGracePeriodMinutes, 30, ct);
            DateTime now = clock.UtcNow;
            if (now > discoveredReservation.TargetTime.AddMinutes(grace))
            {
                return Result.Failure<Response>(ReservationErrors.WindowExpired);
            }

            int[] tableIds = seatTables.Select(s => s.TableId).Order().ToArray();
            var tables = await db.Tables
                .AsNoTracking()
                .Where(t => tableIds.Contains(t.Id) && t.IsActive)
                .Select(t => new
                {
                    t.Id,
                    t.AreaId,
                    t.Area.CounterId,
                    t.Area.ServiceChargePercent,
                    t.Area.ServiceChargeVatPercent
                })
                .ToListAsync(ct);
            if (tables.Count != seatTables.Count)
            {
                return Result.Failure<Response>(TableErrors.NotFound);
            }
            if (tables.Select(t => t.AreaId).Distinct().Count() != 1)
            {
                return Result.Failure<Response>(ReservationErrors.SeatTablesCrossArea);
            }

            TicketTableMode mode = await modeService.GetModeAsync(ct);
            if (mode == TicketTableMode.Restaurant
                && (!request.PrimaryTableId.HasValue || !tableIds.Contains(request.PrimaryTableId.Value)))
            {
                return Result.Failure<Response>(ReservationErrors.PrimaryTableInvalid);
            }

            int[] operationLockIds = mode == TicketTableMode.Restaurant
                ? new[] { request.PrimaryTableId!.Value }
                : tableIds;
            foreach (int tableId in operationLockIds.Order())
            {
                Result held = await guard.EnsureHeldAsync(tableId, staffId, ct);
                if (held.IsFailure)
                {
                    return Result.Failure<Response>(held.Error);
                }
            }

            await rowLock.LockAsync(tableIds, ct);

            var reservationSnapshot = await db.Reservations
                .AsNoTracking()
                .Where(r => r.Id == request.ReservationId)
                .Select(r => new { r.Id, r.Code, r.Status, r.TargetTime, r.GuestCount })
                .FirstOrDefaultAsync(ct);
            if (reservationSnapshot is null)
            {
                return Result.Failure<Response>(ReservationErrors.NotFound);
            }
            if (reservationSnapshot.Status != ReservationStatus.Booked)
            {
                return Result.Failure<Response>(ReservationErrors.NotBooked);
            }
            if (now > reservationSnapshot.TargetTime.AddMinutes(grace))
            {
                return Result.Failure<Response>(ReservationErrors.WindowExpired);
            }

            tables = await db.Tables
                .AsNoTracking()
                .Where(t => tableIds.Contains(t.Id) && t.IsActive)
                .Select(t => new
                {
                    t.Id,
                    t.AreaId,
                    t.Area.CounterId,
                    t.Area.ServiceChargePercent,
                    t.Area.ServiceChargeVatPercent
                })
                .ToListAsync(ct);
            if (tables.Count != tableIds.Length)
            {
                return Result.Failure<Response>(TableErrors.NotFound);
            }
            if (tables.Select(t => t.AreaId).Distinct().Count() != 1)
            {
                return Result.Failure<Response>(ReservationErrors.SeatTablesCrossArea);
            }

            bool hasOwner = await db.TicketTableAssignments
                .AsNoTracking()
                .AnyAsync(x => tableIds.Contains(x.TableId), ct)
                || await SplitTicketRules.ResidentSplitTickets(db, tableIds).AnyAsync(ct);
            if (hasOwner)
            {
                return Result.Failure<Response>(ReservationErrors.SeatTableOccupied);
            }

            foreach (int tableId in tableIds)
            {
                Result holdAllowed = await reservationHoldGuard.EnsureOwnershipIncreaseAllowedAsync(
                    tableId,
                    reservationSnapshot.Id,
                    ct);
                if (holdAllowed.IsFailure)
                {
                    return Result.Failure<Response>(holdAllowed.Error);
                }
            }

            int actualCounterId = tables[0].CounterId;
            var drawer = await db.CashDrawerSessions
                .Where(d => d.CounterId == actualCounterId && d.Status == CashDrawerStatus.Open)
                .Select(d => new { d.Id, d.ShiftId })
                .FirstOrDefaultAsync(ct);
            if (drawer is null)
            {
                return Result.Failure<Response>(TicketErrors.NoOpenCashDrawer);
            }

            // Table sets can be disjoint, so physical-table locks cannot serialize two
            // check-ins for the same reservation. Atomically claim BOOKED -> ARRIVED: a
            // concurrent request waits for the winner and then affects zero rows.
            int claimed = await db.Reservations
                .Where(r => r.Id == reservationSnapshot.Id && r.Status == ReservationStatus.Booked)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(r => r.Status, ReservationStatus.Arrived)
                    .SetProperty(r => r.ArrivedAt, now)
                    .SetProperty(r => r.UpdatedAt, now), ct);
            if (claimed == 0)
            {
                return Result.Failure<Response>(ReservationErrors.NotBooked);
            }

            StaffAccount staff = await db.StaffAccounts.FirstAsync(s => s.Id == staffId, ct);
            var opened = new List<Ticket>();

            if (mode == TicketTableMode.Restaurant)
            {
                int primaryTableId = request.PrimaryTableId!.Value;
                var primary = tables.Single(t => t.Id == primaryTableId);
                var ticket = new Ticket
                {
                    Code = "TK-PENDING",
                    TableId = primary.Id,
                    AreaId = primary.AreaId,
                    CounterId = primary.CounterId,
                    CashDrawerSessionId = drawer.Id,
                    ShiftId = drawer.ShiftId,
                    GuestCount = reservationSnapshot.GuestCount,
                    WaiterStaffId = staffId,
                    Status = TicketStatus.Open,
                    OpenedAt = now,
                    ServiceChargePercent = primary.ServiceChargePercent,
                    ServiceChargeVatPercent = primary.ServiceChargeVatPercent,
                    ReservationId = reservationSnapshot.Id,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                db.Tickets.Add(ticket);
                await db.SaveChangesAsync(ct);
                ticket.Code = $"TK-{now:yyyyMMdd}-{ticket.Id}";
                opened.Add(ticket);

                foreach (int tableId in tableIds)
                {
                    db.TicketTableAssignments.Add(new TicketTableAssignment
                    {
                        TicketId = ticket.Id,
                        TableId = tableId,
                        IsPrimary = tableId == primaryTableId,
                        AssignedAt = now
                    });
                }
            }
            else
            {
                // Insert individually so every generated code uses its database ticket ID.
                foreach (SeatTable st in seatTables.OrderBy(x => x.TableId))
                {
                    var tbl = tables.Single(t => t.Id == st.TableId);
                    var ticket = new Ticket
                    {
                        Code = "TK-PENDING",
                        TableId = tbl.Id,
                        AreaId = tbl.AreaId,
                        CounterId = tbl.CounterId,
                        CashDrawerSessionId = drawer.Id,
                        ShiftId = drawer.ShiftId,
                        GuestCount = st.GuestCount,
                        WaiterStaffId = staffId,
                        Status = TicketStatus.Open,
                        OpenedAt = now,
                        ServiceChargePercent = tbl.ServiceChargePercent,
                        ServiceChargeVatPercent = tbl.ServiceChargeVatPercent,
                        ReservationId = reservationSnapshot.Id,
                        CreatedAt = now,
                        UpdatedAt = now
                    };
                    db.Tickets.Add(ticket);
                    await db.SaveChangesAsync(ct);
                    ticket.Code = $"TK-{now:yyyyMMdd}-{ticket.Id}";
                    opened.Add(ticket);
                    db.TicketTableAssignments.Add(new TicketTableAssignment
                    {
                        TicketId = ticket.Id,
                        TableId = tbl.Id,
                        IsPrimary = true,
                        AssignedAt = now
                    });
                }
            }

            List<Table> tableRows = await db.Tables.Where(t => tableIds.Contains(t.Id)).ToListAsync(ct);
            foreach (Table tableRow in tableRows)
            {
                tableRow.Status = TableStatus.Occupied;
                tableRow.UpdatedAt = now;
            }

            foreach (Ticket ticket in opened)
            {
                db.AuditLogs.Add(new AuditLog
                {
                    EntityType = nameof(Ticket),
                    EntityId = ticket.Id,
                    Action = "OPEN",
                    ActorStaffAccountId = staffId,
                    ActorFullName = staff.FullName,
                    Timestamp = now,
                    Summary = $"Ticket {ticket.Code} opened by seating reservation {reservationSnapshot.Code}"
                });
            }

            db.AuditLogs.Add(new AuditLog
            {
                EntityType = "Reservation",
                EntityId = reservationSnapshot.Id,
                Action = "SEAT",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = $"Reservation {reservationSnapshot.Code} seated on {tableIds.Length} table(s)."
            });
            await db.SaveChangesAsync(ct);
            await versionService.BumpAsync(
                VersionScopes.FloorPlan,
                $"Reservation.Seat(id={reservationSnapshot.Id})",
                ct);

            return Result.Success(new Response(
                opened.Select(t => new OpenedTicket(t.Id, t.Code, t.TableId)).ToList()));
        }
    }
}
