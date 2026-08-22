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
using Rpom.Domain.Sales;

namespace Rpom.Application.Cashier.ReleaseTicketTable;

public static class ReleaseTicketTable
{
    public sealed record Command(long TicketId, int TableId) : ICommand<Response>;
    public sealed record Response(long TicketId, int ReleasedTableId);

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

            string? status = await db.Tickets
                .AsNoTracking()
                .Where(ticket => ticket.Id == request.TicketId)
                .Select(ticket => ticket.Status)
                .FirstOrDefaultAsync(ct);
            if (status is null)
            {
                return Result.Failure<Response>(TicketErrors.NotFound);
            }

            if (status != TicketStatus.Open)
            {
                return Result.Failure<Response>(TicketErrors.NotOpen);
            }
            if (!await TicketTableOwnershipLockSet.StillMatchesAsync(
                    db, request.TicketId, discovered.TableId, discoveredTableIds, ct))
            {
                return Result.Failure<Response>(TicketErrors.TableOwnershipChanged);
            }

            var assignment = await db.TicketTableAssignments
                .AsNoTracking()
                .Where(row => row.TicketId == request.TicketId && row.TableId == request.TableId)
                .Select(row => new { row.IsPrimary })
                .FirstOrDefaultAsync(ct);
            if (assignment is null)
            {
                return Result.Failure<Response>(TicketTableErrors.AssignmentNotFound);
            }

            if (assignment.IsPrimary)
            {
                return Result.Failure<Response>(TicketTableErrors.CannotReleasePrimary);
            }

            TicketTableAssignment trackedAssignment = await db.TicketTableAssignments.FirstAsync(row =>
                row.TicketId == request.TicketId && row.TableId == request.TableId, ct);
            db.TicketTableAssignments.Remove(trackedAssignment);

            DateTime now = clock.UtcNow;
            StaffAccount staff = await db.StaffAccounts.FirstAsync(row => row.Id == staffId, ct);
            db.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(Ticket),
                EntityId = request.TicketId,
                Action = "RELEASE_TABLE",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = $"Released secondary table {request.TableId} from ticket {request.TicketId}"
            });
            await db.SaveChangesAsync(ct);

            await TicketTableStatusSynchronizer.RefreshAsync(db, [request.TableId], now, ct);
            await versionService.BumpAsync(
                VersionScopes.FloorPlan,
                $"Ticket.ReleaseTable(id={request.TicketId},table={request.TableId})",
                ct);
            return Result.Success(new Response(request.TicketId, request.TableId));
        }
    }
}
