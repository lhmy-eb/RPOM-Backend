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

namespace Rpom.Application.Cashier.SetTicketTables;

public static class SetTicketTables
{
    public sealed record Command(
        long TicketId,
        int PrimaryTableId,
        IReadOnlyList<int> TableIds) : ICommand<Response>;

    public sealed record TableResult(
        int TableId,
        string TableCode,
        int AreaId,
        string AreaName,
        bool IsPrimary);

    public sealed record Response(
        long TicketId,
        int PrimaryTableId,
        int AreaId,
        IReadOnlyList<TableResult> Tables,
        decimal ServiceChargePercent,
        decimal TotalAmount,
        int ClearedCartItemCount);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.TicketId).GreaterThan(0);
            RuleFor(x => x.PrimaryTableId).GreaterThan(0);
            RuleFor(x => x.TableIds).NotEmpty();
            RuleFor(x => x).Must(x => x.TableIds.Distinct().Count() == x.TableIds.Count)
                .WithErrorCode(TicketTableErrors.DuplicateTable.Code);
            RuleFor(x => x).Must(x => x.TableIds.Contains(x.PrimaryTableId))
                .WithErrorCode(TicketTableErrors.PrimaryNotInSet.Code);
        }
    }

    internal sealed class Handler(
        IDbContext db,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock,
        ITableOperationGuard operationGuard,
        ITicketTableModeService modeService,
        ITableRowLockService rowLock,
        IReservationHoldGuard reservationHoldGuard,
        IVersionService versionService,
        ITicketRecomputeService ticketRecompute,
        IConfigValueService config) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            if (request.TableIds.Count == 0)
            {
                return Result.Failure<Response>(TicketTableErrors.EmptyTableSet);
            }
            if (request.TableIds.Distinct().Count() != request.TableIds.Count)
            {
                return Result.Failure<Response>(TicketTableErrors.DuplicateTable);
            }
            if (!request.TableIds.Contains(request.PrimaryTableId))
            {
                return Result.Failure<Response>(TicketTableErrors.PrimaryNotInSet);
            }

            var discoveredTicket = await db.Tickets
                .AsNoTracking()
                .Where(ticket => ticket.Id == request.TicketId)
                .Select(ticket => new
                {
                    ticket.TableId,
                    ticket.AreaId,
                    ticket.CounterId,
                    ticket.Status,
                    ticket.SplitFromTicketId
                })
                .FirstOrDefaultAsync(ct);
            if (discoveredTicket is null)
            {
                return Result.Failure<Response>(TicketErrors.NotFound);
            }
            if (discoveredTicket.Status != TicketStatus.Open)
            {
                return Result.Failure<Response>(TicketErrors.NotOpen);
            }
            if (await modeService.GetModeAsync(ct) != TicketTableMode.Restaurant)
            {
                return Result.Failure<Response>(TicketTableErrors.RestaurantModeRequired);
            }
            // Phiếu tách không sở hữu bàn — chặn TRƯỚC fallback bên dưới, vì fallback đó quy
            // phiếu không có assignment về [Ticket.TableId] và sẽ hiểu nhầm là nó sở hữu bàn.
            if (discoveredTicket.SplitFromTicketId is not null)
            {
                return Result.Failure<Response>(TicketTableErrors.SplitTicketCannotOwnTables);
            }

            int[] discoveredTableIds = await db.TicketTableAssignments
                .AsNoTracking()
                .Where(assignment => assignment.TicketId == request.TicketId)
                .Select(assignment => assignment.TableId)
                .OrderBy(tableId => tableId)
                .ToArrayAsync(ct);
            if (discoveredTableIds.Length == 0)
            {
                discoveredTableIds = [discoveredTicket.TableId];
            }

            int[] requestedTableIds = request.TableIds.Order().ToArray();
            int[] addedIds = requestedTableIds.Except(discoveredTableIds).Order().ToArray();
            int staffId = currentStaff.StaffAccountId;
            int[] operationGuardIds = addedIds
                .Append(discoveredTicket.TableId)
                .Distinct()
                .Order()
                .ToArray();
            foreach (int tableId in operationGuardIds)
            {
                Result held = await operationGuard.EnsureHeldAsync(tableId, staffId, ct);
                if (held.IsFailure)
                {
                    return Result.Failure<Response>(held.Error);
                }
            }

            int[] lockIds = discoveredTableIds
                .Concat(requestedTableIds)
                .Distinct()
                .Order()
                .ToArray();
            await rowLock.LockAsync(lockIds, ct);

            var persistedTicket = await db.Tickets
                .AsNoTracking()
                .Where(ticket => ticket.Id == request.TicketId)
                .Select(ticket => new { ticket.TableId, ticket.Status })
                .FirstOrDefaultAsync(ct);
            if (persistedTicket is null)
            {
                return Result.Failure<Response>(TicketErrors.NotFound);
            }
            if (persistedTicket.Status != TicketStatus.Open)
            {
                return Result.Failure<Response>(TicketErrors.NotOpen);
            }
            if (!await TicketTableOwnershipLockSet.StillMatchesAsync(
                    db,
                    request.TicketId,
                    discoveredTicket.TableId,
                    discoveredTableIds,
                    ct))
            {
                return Result.Failure<Response>(TicketErrors.TableOwnershipChanged);
            }

            List<RequestedTable> requestedTables = await db.Tables
                .AsNoTracking()
                .Where(table => requestedTableIds.Contains(table.Id) && table.IsActive)
                .Select(table => new RequestedTable(
                    table.Id,
                    table.Code,
                    table.AreaId,
                    table.Area.Name,
                    table.Area.CounterId,
                    table.Area.ServiceChargePercent,
                    table.Area.ServiceChargeVatPercent))
                .ToListAsync(ct);
            if (requestedTables.Count != requestedTableIds.Length)
            {
                return Result.Failure<Response>(TableErrors.NotFound);
            }
            if (requestedTables.Select(table => table.AreaId).Distinct().Count() != 1)
            {
                return Result.Failure<Response>(TicketTableErrors.DifferentArea);
            }
            if (requestedTables.Any(table => table.CounterId != discoveredTicket.CounterId))
            {
                return Result.Failure<Response>(TicketTableErrors.CrossCounter);
            }
            bool unrelatedOwner = await db.TicketTableAssignments
                .AsNoTracking()
                .AnyAsync(assignment => requestedTableIds.Contains(assignment.TableId)
                                        && assignment.TicketId != request.TicketId,
                    ct);
            if (unrelatedOwner)
            {
                return Result.Failure<Response>(TicketTableErrors.TargetOccupied);
            }

            foreach (int tableId in addedIds)
            {
                Result holdAllowed = await reservationHoldGuard.EnsureOwnershipIncreaseAllowedAsync(
                    tableId,
                    consumingReservationId: null,
                    ct);
                if (holdAllowed.IsFailure)
                {
                    return Result.Failure<Response>(holdAllowed.Error);
                }
            }

            DateTime now = clock.UtcNow;
            int ttl = await config.GetIntAsync(
                ConfigCodes.TableLockTtlSeconds,
                ITableOperationGuard.DefaultTtlSeconds,
                ct);
            DateTime cutoff = now.AddSeconds(-ttl);
            StaffAccount staff = await db.StaffAccounts.FirstAsync(row => row.Id == staffId, ct);

            TableLock? finalPrimaryLock = await db.TableLocks.FindAsync(
                [request.PrimaryTableId], ct);
            if (IsLiveOtherStaffLock(finalPrimaryLock, staffId, cutoff))
            {
                return Result.Failure<Response>(TableLockErrors.HeldByOther(finalPrimaryLock!.StaffName));
            }

            if (request.PrimaryTableId != persistedTicket.TableId)
            {
                TableLock? oldPrimaryLock = await db.TableLocks.FindAsync(
                    [persistedTicket.TableId], ct);
                if (IsLiveOtherStaffLock(oldPrimaryLock, staffId, cutoff))
                {
                    return Result.Failure<Response>(TableLockErrors.HeldByOther(oldPrimaryLock!.StaffName));
                }
                if (oldPrimaryLock is not null)
                {
                    db.TableLocks.Remove(oldPrimaryLock);
                }
            }

            if (finalPrimaryLock is null)
            {
                finalPrimaryLock = new TableLock
                {
                    TableId = request.PrimaryTableId,
                    StaffAccountId = staffId,
                    StaffName = staff.FullName,
                    AcquiredAt = now,
                    LastHeartbeatAt = now
                };
                db.TableLocks.Add(finalPrimaryLock);
            }
            else
            {
                if (finalPrimaryLock.StaffAccountId != staffId)
                {
                    finalPrimaryLock.StaffAccountId = staffId;
                    finalPrimaryLock.StaffName = staff.FullName;
                    finalPrimaryLock.AcquiredAt = now;
                }
                finalPrimaryLock.LastHeartbeatAt = now;
            }

            foreach (int secondaryTableId in requestedTableIds
                         .Where(tableId => tableId != request.PrimaryTableId)
                         .Order())
            {
                TableLock? secondaryLock = await db.TableLocks.FindAsync([secondaryTableId], ct);
                if (IsLiveOtherStaffLock(secondaryLock, staffId, cutoff))
                {
                    return Result.Failure<Response>(TableLockErrors.HeldByOther(secondaryLock!.StaffName));
                }
                if (secondaryLock is not null)
                {
                    db.TableLocks.Remove(secondaryLock);
                }
            }

            Ticket ticket = await db.Tickets.SingleAsync(row => row.Id == request.TicketId, ct);
            int oldAreaId = ticket.AreaId;
            TicketAreaTransferResult transferEffects = await TicketAreaTransferEffects.ApplyAsync(
                db,
                ticket,
                requestedTables[0].AreaId,
                requestedTables[0].ServiceChargePercent,
                requestedTables[0].ServiceChargeVatPercent,
                config,
                ticketRecompute,
                ct);
            List<TicketTableAssignment> assignments = await db.TicketTableAssignments
                .Where(row => row.TicketId == request.TicketId)
                .OrderBy(row => row.TableId)
                .ToListAsync(ct);
            int[] removedIds = discoveredTableIds.Except(requestedTableIds).ToArray();
            TicketTableAssignment? oldPrimaryAssignment = assignments.SingleOrDefault(
                assignment => assignment.IsPrimary);
            bool promotesExistingAssignment = oldPrimaryAssignment is not null
                                              && oldPrimaryAssignment.TableId != request.PrimaryTableId
                                              && assignments.Any(assignment =>
                                                  assignment.TableId == request.PrimaryTableId);
            if (promotesExistingAssignment)
            {
                if (removedIds.Contains(oldPrimaryAssignment!.TableId))
                {
                    db.TicketTableAssignments.Remove(oldPrimaryAssignment);
                    assignments.Remove(oldPrimaryAssignment);
                }
                else
                {
                    oldPrimaryAssignment!.IsPrimary = false;
                }

                // The filtered unique index is immediate, so the old primary must be
                // persisted as non-primary before an existing assignment is promoted.
                await db.SaveChangesAsync(ct);
            }
            foreach (TicketTableAssignment assignment in assignments)
            {
                if (removedIds.Contains(assignment.TableId))
                {
                    db.TicketTableAssignments.Remove(assignment);
                }
                else
                {
                    assignment.IsPrimary = assignment.TableId == request.PrimaryTableId;
                }
            }

            foreach (int tableId in addedIds)
            {
                db.TicketTableAssignments.Add(new TicketTableAssignment
                {
                    TicketId = ticket.Id,
                    TableId = tableId,
                    IsPrimary = tableId == request.PrimaryTableId,
                    AssignedAt = now
                });
            }

            ticket.TableId = request.PrimaryTableId;
            ticket.AreaId = requestedTables[0].AreaId;
            ticket.UpdatedAt = now;
            string[] oldTableLabels = await db.Tables
                .AsNoTracking()
                .Where(table => discoveredTableIds.Contains(table.Id))
                .OrderByDescending(table => table.Id == discoveredTicket.TableId)
                .ThenBy(table => table.Code)
                .Select(table => table.Code + (table.Id == discoveredTicket.TableId ? "*" : ""))
                .ToArrayAsync(ct);
            string[] newTableLabels = requestedTables
                .OrderByDescending(table => table.Id == request.PrimaryTableId)
                .ThenBy(table => table.Code, StringComparer.Ordinal)
                .ThenBy(table => table.Id)
                .Select(table => table.Code + (table.Id == request.PrimaryTableId ? "*" : ""))
                .ToArray();
            string serviceChargeMode = oldAreaId == ticket.AreaId
                ? "unchanged"
                : transferEffects.UsedTargetServiceCharge ? "target-area" : "kept";
            db.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(Ticket),
                EntityId = ticket.Id,
                Action = "SET_TICKET_TABLES",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = $"Tables: [{string.Join(", ", oldTableLabels)}] -> "
                          + $"[{string.Join(", ", newTableLabels)}]; area={oldAreaId}->{ticket.AreaId}; "
                          + $"clearedCart={transferEffects.ClearedCartItemCount}; SC={serviceChargeMode}"
            });

            await db.SaveChangesAsync(ct);
            await TicketTableStatusSynchronizer.RefreshAsync(db, lockIds, now, ct);
            await versionService.BumpAsync(
                VersionScopes.FloorPlan,
                $"Ticket.SetTables(id={ticket.Id})",
                ct);

            IReadOnlyList<TableResult> tableResults = requestedTables
                .OrderByDescending(table => table.Id == request.PrimaryTableId)
                .ThenBy(table => table.Code, StringComparer.Ordinal)
                .ThenBy(table => table.Id)
                .Select(table => new TableResult(
                    table.Id,
                    table.Code,
                    table.AreaId,
                    table.AreaName,
                    table.Id == request.PrimaryTableId))
                .ToArray();
            return Result.Success(new Response(
                ticket.Id,
                ticket.TableId,
                ticket.AreaId,
                tableResults,
                ticket.ServiceChargePercent,
                ticket.TotalAmount,
                transferEffects.ClearedCartItemCount));
        }

        private static bool IsLiveOtherStaffLock(
            TableLock? tableLock,
            int staffId,
            DateTime cutoff) =>
            tableLock is not null
            && tableLock.StaffAccountId != staffId
            && tableLock.LastHeartbeatAt >= cutoff;
    }

    private sealed record RequestedTable(
        int Id,
        string Code,
        int AreaId,
        string AreaName,
        int CounterId,
        decimal ServiceChargePercent,
        decimal ServiceChargeVatPercent);
}
