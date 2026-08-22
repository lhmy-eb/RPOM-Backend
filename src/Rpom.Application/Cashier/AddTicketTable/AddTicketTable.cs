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

namespace Rpom.Application.Cashier.AddTicketTable;

public static class AddTicketTable
{
    public sealed record Command(long TicketId, int TableId) : ICommand<Response>;
    public sealed record Response(long TicketId, int TableId);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.TicketId).GreaterThan(0);
            RuleFor(x => x.TableId).GreaterThan(0);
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
            var discovered = await db.Tickets
                .AsNoTracking()
                .Where(ticket => ticket.Id == request.TicketId)
                .Select(ticket => new { ticket.TableId, ticket.Status })
                .FirstOrDefaultAsync(ct);
            if (discovered is null)
            {
                return Result.Failure<Response>(TicketErrors.NotFound);
            }

            if (discovered.Status != TicketStatus.Open)
            {
                return Result.Failure<Response>(TicketErrors.NotOpen);
            }

            if (await modeService.GetModeAsync(ct) != TicketTableMode.Restaurant)
            {
                return Result.Failure<Response>(TicketTableErrors.RestaurantModeRequired);
            }

            List<int> discoveredTableIds = await db.TicketTableAssignments
                .AsNoTracking()
                .Where(assignment => assignment.TicketId == request.TicketId)
                .Select(assignment => assignment.TableId)
                .ToListAsync(ct);
            if (discoveredTableIds.Count == 0)
            {
                discoveredTableIds.Add(discovered.TableId);
            }

            int staffId = currentStaff.StaffAccountId;
            Result held = await operationGuard.EnsureHeldAsync(discovered.TableId, staffId, ct);
            if (held.IsFailure)
            {
                return Result.Failure<Response>(held.Error);
            }

            await rowLock.LockAsync(discoveredTableIds.Append(request.TableId), ct);

            var ticket = await db.Tickets
                .AsNoTracking()
                .Where(row => row.Id == request.TicketId)
                .Select(row => new { row.Id, row.TableId, row.AreaId, row.Status })
                .FirstOrDefaultAsync(ct);
            if (ticket is null)
            {
                return Result.Failure<Response>(TicketErrors.NotFound);
            }

            if (ticket.Status != TicketStatus.Open)
            {
                return Result.Failure<Response>(TicketErrors.NotOpen);
            }
            if (!await TicketTableOwnershipLockSet.StillMatchesAsync(
                    db, ticket.Id, discovered.TableId, discoveredTableIds, ct))
            {
                return Result.Failure<Response>(TicketErrors.TableOwnershipChanged);
            }

            var target = await db.Tables
                .AsNoTracking()
                .Where(table => table.Id == request.TableId && table.IsActive)
                .Select(table => new { table.Id, table.AreaId })
                .FirstOrDefaultAsync(ct);
            if (target is null)
            {
                return Result.Failure<Response>(TableErrors.NotFound);
            }

            if (target.AreaId != ticket.AreaId)
            {
                return Result.Failure<Response>(TicketTableErrors.DifferentArea);
            }

            bool targetOccupied = await db.TicketTableAssignments
                .AsNoTracking()
                .AnyAsync(assignment => assignment.TableId == target.Id, ct);
            if (targetOccupied)
            {
                return Result.Failure<Response>(TicketTableErrors.TargetOccupied);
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
            db.TicketTableAssignments.Add(new TicketTableAssignment
            {
                TicketId = ticket.Id,
                TableId = target.Id,
                IsPrimary = false,
                AssignedAt = now
            });

            Table targetRow = await db.Tables.FirstAsync(table => table.Id == target.Id, ct);
            targetRow.Status = TableStatus.Occupied;
            targetRow.UpdatedAt = now;

            StaffAccount staff = await db.StaffAccounts.FirstAsync(row => row.Id == staffId, ct);
            db.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(Ticket),
                EntityId = ticket.Id,
                Action = "ADD_TABLE",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = $"Added secondary table {target.Id} to ticket {ticket.Id}"
            });

            await db.SaveChangesAsync(ct);
            await versionService.BumpAsync(
                VersionScopes.FloorPlan,
                $"Ticket.AddTable(id={ticket.Id},table={target.Id})",
                ct);
            return Result.Success(new Response(ticket.Id, target.Id));
        }
    }
}
