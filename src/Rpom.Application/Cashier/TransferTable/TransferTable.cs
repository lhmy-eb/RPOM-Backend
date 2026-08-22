using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.Pricing;
using Rpom.Application.Abstraction.Tables;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Configuration;
using Rpom.Domain.Access;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales;

namespace Rpom.Application.Cashier.TransferTable;

/// <summary>
///     Move an OPEN ticket to another table at the SAME counter. SENT order items keep their
///     snapshot prices. When the target table is in a different area: the DRAFT cart is cleared
///     (menu/price differ) and — per config <see cref="ConfigCodes.TransferUseTargetAreaServiceCharge" />
///     — the service-charge percents are re-snapshotted from the target area and the ticket is
///     recomputed. Requires the caller to hold the source table's operation lock.
/// </summary>
public static class TransferTable
{
    public sealed record Command(long TicketId, int TargetTableId) : ICommand<Response>;

    public sealed record Response(
        long TicketId,
        int TableId,
        int AreaId,
        decimal ServiceChargePercent,
        decimal TotalAmount,
        int ClearedCartItemCount);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.TicketId).GreaterThan(0);
            RuleFor(x => x.TargetTableId).GreaterThan(0);
        }
    }

    internal sealed class Handler(
        IDbContext db,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock,
        ITableOperationGuard guard,
        ITicketRecomputeService ticketRecompute,
        IConfigValueService config,
        IVersionService versionService,
        ITicketTableModeService modeService,
        ITableRowLockService rowLock,
        IReservationHoldGuard reservationHoldGuard) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            var discovered = await db.Tickets
                .AsNoTracking()
                .Where(t => t.Id == request.TicketId)
                .Select(t => new { t.TableId, t.Status })
                .FirstOrDefaultAsync(ct);
            if (discovered is null)
            {
                return Result.Failure<Response>(TicketErrors.NotFound);
            }

            if (discovered.Status != TicketStatus.Open)
            {
                return Result.Failure<Response>(TicketErrors.NotOpen);
            }

            bool targetExists = await db.Tables.AsNoTracking()
                .AnyAsync(t => t.Id == request.TargetTableId && t.IsActive, ct);
            if (!targetExists)
            {
                return Result.Failure<Response>(TableErrors.NotFound);
            }

            List<int> assignedTableIds = await db.TicketTableAssignments
                .AsNoTracking()
                .Where(x => x.TicketId == request.TicketId)
                .Select(x => x.TableId)
                .ToListAsync(ct);
            int staffId = currentStaff.StaffAccountId;
            foreach (int tableId in new[] { discovered.TableId, request.TargetTableId }.Distinct().Order())
            {
                Result held = await guard.EnsureHeldAsync(tableId, staffId, ct);
                if (held.IsFailure)
                {
                    return Result.Failure<Response>(held.Error);
                }
            }

            await rowLock.LockAsync(assignedTableIds.Append(request.TargetTableId), ct);

            Ticket? ticket = await db.Tickets.FirstOrDefaultAsync(t => t.Id == request.TicketId, ct);
            if (ticket is null)
            {
                return Result.Failure<Response>(TicketErrors.NotFound);
            }
            if (ticket.Status != TicketStatus.Open)
            {
                return Result.Failure<Response>(TicketErrors.NotOpen);
            }
            if (!await TicketTableOwnershipLockSet.StillMatchesAsync(
                    db, ticket.Id, discovered.TableId, assignedTableIds, ct))
            {
                return Result.Failure<Response>(TicketErrors.TableOwnershipChanged);
            }

            var target = await db.Tables
                .AsNoTracking()
                .Where(t => t.Id == request.TargetTableId && t.IsActive)
                .Select(t => new
                {
                    t.Id,
                    t.AreaId,
                    t.Area.CounterId,
                    t.Area.ServiceChargePercent,
                    t.Area.ServiceChargeVatPercent
                })
                .FirstOrDefaultAsync(ct);
            if (target is null)
            {
                return Result.Failure<Response>(TableErrors.NotFound);
            }

            if (target.Id == ticket.TableId)
            {
                return Result.Failure<Response>(TicketErrors.TransferSameTable);
            }

            if (target.CounterId != ticket.CounterId)
            {
                return Result.Failure<Response>(TicketErrors.TransferCrossCounter);
            }

            TicketTableMode mode = await modeService.GetModeAsync(ct);
            if (mode == TicketTableMode.Restaurant)
            {
                bool hasTargetOwner = await db.TicketTableAssignments
                    .AsNoTracking()
                    .AnyAsync(x => x.TableId == target.Id, ct);
                if (hasTargetOwner)
                {
                    return Result.Failure<Response>(TicketTableErrors.TargetOccupied);
                }

                List<int> retainedSecondaryAreas = await db.TicketTableAssignments
                    .AsNoTracking()
                    .Where(x => x.TicketId == ticket.Id && !x.IsPrimary)
                    .Select(x => x.Table.AreaId)
                    .Distinct()
                    .ToListAsync(ct);
                if (retainedSecondaryAreas.Any(areaId => areaId != target.AreaId))
                {
                    return Result.Failure<Response>(TicketErrors.TransferWouldCrossArea);
                }
            }

            Result holdAllowed = await reservationHoldGuard.EnsureOwnershipIncreaseAllowedAsync(
                target.Id,
                consumingReservationId: null,
                ct);
            if (holdAllowed.IsFailure)
            {
                return Result.Failure<Response>(holdAllowed.Error);
            }

            DateTime now = clock.UtcNow;
            int oldTableId = ticket.TableId;
            int oldAreaId = ticket.AreaId;
            bool areaChanged = target.AreaId != oldAreaId;

            ticket.TableId = target.Id;
            ticket.AreaId = target.AreaId;

            int clearedCartItemCount = 0;
            bool useTargetSc = true;

            if (areaChanged)
            {
                // Drop the DRAFT cart — the target area's menu/prices differ.
                List<long> draftOrderIds = await db.Orders
                    .Where(o => o.TicketId == ticket.Id && o.Status == OrderStatus.Draft)
                    .Select(o => o.Id)
                    .ToListAsync(ct);
                if (draftOrderIds.Count > 0)
                {
                    List<CartItem> cartItems = await db.CartItems
                        .Where(c => draftOrderIds.Contains(c.OrderId))
                        .ToListAsync(ct);
                    clearedCartItemCount = cartItems.Count;
                    db.CartItems.RemoveRange(cartItems); // CartItemDetail cascades
                }

                useTargetSc = await config.GetBoolAsync(
                    ConfigCodes.TransferUseTargetAreaServiceCharge, true, ct);
                if (useTargetSc)
                {
                    ticket.ServiceChargePercent = target.ServiceChargePercent;
                    ticket.ServiceChargeVatPercent = target.ServiceChargeVatPercent;
                    await ticketRecompute.RecomputeAsync(ticket.Id, ct);
                }
            }

            TicketTableAssignment? oldPrimary = await db.TicketTableAssignments.FirstOrDefaultAsync(x =>
                x.TicketId == ticket.Id && x.IsPrimary, ct);
            if (oldPrimary is null)
            {
                return Result.Failure<Response>(TicketTableErrors.AssignmentNotFound);
            }
            db.TicketTableAssignments.Remove(oldPrimary);
            db.TicketTableAssignments.Add(new TicketTableAssignment
            {
                TicketId = ticket.Id,
                TableId = target.Id,
                IsPrimary = true,
                AssignedAt = now
            });

            TableLock? oldPrimaryLock = await db.TableLocks.FirstOrDefaultAsync(x =>
                x.TableId == oldTableId && x.StaffAccountId == staffId, ct);
            if (oldPrimaryLock is not null)
            {
                db.TableLocks.Remove(oldPrimaryLock);
            }

            ticket.UpdatedAt = now;

            StaffAccount staff = await db.StaffAccounts.FirstAsync(s => s.Id == staffId, ct);
            string scMode = areaChanged ? (useTargetSc ? "target-area" : "kept") : "unchanged";
            db.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(Ticket),
                EntityId = ticket.Id,
                Action = "TRANSFER",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = $"Transfer table {oldTableId} → {target.Id}; SC={scMode}; clearedCart={clearedCartItemCount}"
            });

            await db.SaveChangesAsync(ct);
            await TicketTableStatusSynchronizer.RefreshAsync(db, [oldTableId, target.Id], now, ct);
            await versionService.BumpAsync(VersionScopes.FloorPlan, $"Ticket.Transfer(id={ticket.Id})", ct);

            return Result.Success(new Response(
                ticket.Id, ticket.TableId, ticket.AreaId,
                ticket.ServiceChargePercent, ticket.TotalAmount, clearedCartItemCount));
        }
    }
}
