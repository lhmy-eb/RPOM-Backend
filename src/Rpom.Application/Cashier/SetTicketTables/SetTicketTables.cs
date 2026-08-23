using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.Tables;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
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
        IVersionService versionService) : ICommandHandler<Command, Response>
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
                    ticket.Status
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
                    table.Area.CounterId))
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
            if (requestedTables[0].AreaId != discoveredTicket.AreaId)
            {
                return Result.Failure<Response>(TicketTableErrors.DifferentArea);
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

            Ticket ticket = await db.Tickets.SingleAsync(row => row.Id == request.TicketId, ct);
            List<TicketTableAssignment> assignments = await db.TicketTableAssignments
                .Where(row => row.TicketId == request.TicketId)
                .ToListAsync(ct);
            int[] removedIds = discoveredTableIds.Except(requestedTableIds).ToArray();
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

            DateTime now = clock.UtcNow;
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
            ticket.UpdatedAt = now;
            StaffAccount staff = await db.StaffAccounts.FirstAsync(row => row.Id == staffId, ct);
            db.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(Ticket),
                EntityId = ticket.Id,
                Action = "SET_TICKET_TABLES",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = $"Set ticket tables to [{string.Join(',', requestedTableIds)}]; primary={request.PrimaryTableId}"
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
                0));
        }
    }

    private sealed record RequestedTable(
        int Id,
        string Code,
        int AreaId,
        string AreaName,
        int CounterId);
}
