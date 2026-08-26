using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Common;
using Rpom.Application.Configuration;
using Rpom.Domain.Access;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;
using Rpom.Domain.Reservation;
using Rpom.Domain.Restaurant;
using ReservationEntity = Rpom.Domain.Reservation.Reservation;

namespace Rpom.Application.Reservation.UpdateReservation;

/// <summary>
///     Edits a still-PENDING BOOKED reservation: customer info, target time, and/or the booked
///     table set. Reuses CreateReservation's table/overlap/min-advance rules (excluding this
///     reservation from its own overlap check) and SeatReservation's "same area only" table rule —
///     there is no fixed CounterId to check tables against, so the counter is whatever the chosen
///     tables' area belongs to, and switching counters is just picking tables in a different one.
///     <para>
///         Only reachable while the reservation is still PENDING (hasn't entered its own hold
///         window yet) — editing something already HOLDING risks yanking a table out from under a
///         customer who could be arriving any minute.
///     </para>
/// </summary>
public static class UpdateReservation
{
    public sealed record Command(
        long ReservationId,
        int Version,
        DateTime TargetTime,
        string CustomerName,
        string CustomerPhone,
        short GuestCount,
        string? Note,
        IReadOnlyList<int> TableIds) : ICommand<Response>;

    public sealed record Response(long ReservationId, string Code, int Version);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.ReservationId).GreaterThan(0L);
            RuleFor(x => x.Version).GreaterThanOrEqualTo(0);
            RuleFor(x => x.CustomerName).NotEmpty().MaximumLength(200);
            RuleFor(x => x.CustomerPhone).NotEmpty().MaximumLength(20).PhoneFormat();
            RuleFor(x => x.GuestCount).GreaterThan((short)0);
            RuleFor(x => x.TableIds).NotEmpty();
        }
    }

    internal sealed class Handler(
        IDbContext db,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock,
        IConfigValueService config,
        IVersionService versionService) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            ReservationEntity? reservation = await db.Reservations
                .Include(r => r.ReservationTables)
                .FirstOrDefaultAsync(r => r.Id == request.ReservationId, ct);
            if (reservation is null)
            {
                return Result.Failure<Response>(ReservationErrors.NotFound);
            }
            if (reservation.Status != ReservationStatus.Booked)
            {
                return Result.Failure<Response>(ReservationErrors.NotBooked);
            }
            if (reservation.Version != request.Version)
            {
                return Result.Failure<Response>(ReservationErrors.ConcurrencyConflict);
            }

            int pre = await config.GetIntAsync(ConfigCodes.ReservationPreBufferMinutes, 30, ct);
            int grace = await config.GetIntAsync(ConfigCodes.ReservationGracePeriodMinutes, 30, ct);
            DateTime now = clock.UtcNow;

            // Only a still-PENDING reservation can be edited — once HOLDING, its tables may
            // already be relied on by a cashier walking a guest to them.
            string currentPhase = ReservationWindow.Phase(reservation.TargetTime, pre, grace, now);
            if (currentPhase != "PENDING")
            {
                return Result.Failure<Response>(ReservationErrors.NotPending);
            }

            bool timeChanged = request.TargetTime != reservation.TargetTime;
            if (timeChanged)
            {
                int minAdvance = await config.GetIntAsync(ConfigCodes.ReservationMinAdvanceMinutes, 120, ct);
                if (minAdvance > 0 && request.TargetTime < now.AddMinutes(minAdvance))
                {
                    return Result.Failure<Response>(ReservationErrors.TooSoon);
                }
            }

            var tableIds = request.TableIds.Distinct().ToList();
            if (tableIds.Count == 0)
            {
                return Result.Failure<Response>(ReservationErrors.NoTables);
            }

            var tables = await db.Tables
                .Where(t => tableIds.Contains(t.Id) && t.IsActive)
                .Select(t => new { t.Id, t.AreaId, t.Area.CounterId })
                .ToListAsync(ct);
            if (tables.Count != tableIds.Count)
            {
                return Result.Failure<Response>(TableErrors.NotFound);
            }
            // No cross-counter check against a fixed CounterId (there isn't one) — same-area is
            // the whole rule, exactly like SeatReservation, and an Area always belongs to exactly
            // one Counter, so this alone still guarantees every table shares one counter.
            if (tables.Select(t => t.AreaId).Distinct().Count() != 1)
            {
                return Result.Failure<Response>(ReservationErrors.TablesCrossArea);
            }

            int actualCounterId = tables[0].CounterId;

            var existing = await db.ReservationTables
                .Where(rt => tableIds.Contains(rt.TableId)
                             && rt.Reservation.Status == ReservationStatus.Booked
                             && rt.ReservationId != request.ReservationId)
                .Select(rt => rt.Reservation.TargetTime)
                .ToListAsync(ct);
            if (existing.Any(t => ReservationWindow.Overlaps(t, request.TargetTime, pre, grace)))
            {
                return Result.Failure<Response>(ReservationErrors.TableOverlap);
            }

            // Diff the booked-table set instead of clear-and-reinsert, so a table that stays
            // booked keeps its original ReservationTable row (and CreatedAt).
            var currentTableIds = reservation.ReservationTables.Select(rt => rt.TableId).ToHashSet();
            var nextTableIds = tableIds.ToHashSet();

            List<ReservationTable> toRemove = reservation.ReservationTables
                .Where(rt => !nextTableIds.Contains(rt.TableId))
                .ToList();
            if (toRemove.Count > 0)
            {
                db.ReservationTables.RemoveRange(toRemove);
            }

            List<ReservationTable> toAdd = nextTableIds
                .Where(id => !currentTableIds.Contains(id))
                .Select(id => new ReservationTable
                {
                    ReservationId = reservation.Id,
                    TableId = id,
                    CreatedAt = now
                })
                .ToList();
            if (toAdd.Count > 0)
            {
                db.ReservationTables.AddRange(toAdd);
            }

            string oldSummary = $"{reservation.TargetTime:u} on {currentTableIds.Count} table(s)";

            reservation.CustomerName = request.CustomerName.Trim();
            reservation.CustomerPhone = request.CustomerPhone.Trim();
            reservation.GuestCount = request.GuestCount;
            reservation.Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
            reservation.TargetTime = request.TargetTime;
            reservation.CounterId = actualCounterId;
            reservation.Version += 1;
            reservation.UpdatedAt = now;

            StaffAccount staff = await db.StaffAccounts.FirstAsync(s => s.Id == currentStaff.StaffAccountId, ct);
            db.AuditLogs.Add(new AuditLog
            {
                EntityType = "Reservation",
                EntityId = reservation.Id,
                Action = "UPDATE",
                ActorStaffAccountId = staff.Id,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary =
                    $"Reservation {reservation.Code} updated: was {oldSummary} -> now {request.TargetTime:u} on {nextTableIds.Count} table(s)."
            });

            await db.SaveChangesAsync(ct);
            await versionService.BumpAsync(VersionScopes.FloorPlan, $"Reservation.Update(id={reservation.Id})", ct);

            return Result.Success(new Response(reservation.Id, reservation.Code, reservation.Version));
        }
    }
}
