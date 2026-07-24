using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Domain.Access;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;
using Rpom.Domain.Operations;

namespace Rpom.Application.Shifts.CreateShift;

public static class CreateShift
{
    public sealed record Command(
        string Code,
        string Name,
        TimeOnly BeginTime,
        TimeOnly EndTime,
        bool IsNextDay,
        string? Note,
        bool IsActive) : ICommand<Response>;

    public sealed record Response(
        int Id,
        string Code,
        string Name,
        TimeOnly BeginTime,
        TimeOnly EndTime,
        bool IsNextDay,
        string? Note,
        bool IsActive,
        DateTime CreatedAt,
        DateTime UpdatedAt);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.Code)
                .NotEmpty()
                .Must(c => !string.IsNullOrWhiteSpace(c)).WithMessage("Code must not be whitespace only.")
                .MaximumLength(20);
            RuleFor(x => x.Name).NotEmpty().MaximumLength(50);
            RuleFor(x => x.Note).MaximumLength(500);
        }
    }

    internal sealed class Handler(
        IDbContext dbContext,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock,
        IVersionService versionService) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            string code = request.Code.Trim();
            string codeLower = code.ToLower();

            // Case-insensitive duplicate check.
            bool duplicate = await dbContext.Shifts
                .AnyAsync(x => x.Code.ToLower() == codeLower, ct);
            if (duplicate)
            {
                return Result.Failure<Response>(ShiftErrors.CodeDuplicate);
            }

            // No two working shifts may cover the same time-of-day (down to the second — TimeOnly compares
            // at full precision). Wrap-around (IsNextDay) is handled by splitting into daily arcs. Compared
            // in memory since the shift table is tiny and the circular overlap is awkward in SQL.
            var existing = await dbContext.Shifts
                .Where(x => x.IsActive)
                .Select(x => new { x.BeginTime, x.EndTime, x.IsNextDay })
                .ToListAsync(ct);

            bool overlaps = existing.Any(x => ShiftsOverlap(
                request.BeginTime, request.EndTime, request.IsNextDay,
                x.BeginTime, x.EndTime, x.IsNextDay));
            if (overlaps)
            {
                return Result.Failure<Response>(ShiftErrors.TimeOverlap);
            }

            int staffId = currentStaff.StaffAccountId;
            DateTime now = clock.UtcNow;

            var entity = new Shift
            {
                Code = code,
                Name = request.Name.Trim(),
                BeginTime = request.BeginTime,
                EndTime = request.EndTime,
                IsNextDay = request.IsNextDay,
                Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim(),
                IsActive = request.IsActive,
                CreatedAt = now,
                UpdatedAt = now
            };
            dbContext.Shifts.Add(entity);

            StaffAccount staff = await dbContext.StaffAccounts.FirstAsync(x => x.Id == staffId, ct);

            try
            {
                await dbContext.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                // Race condition safety net — DB unique index caught what pre-check missed.
                return Result.Failure<Response>(ShiftErrors.CodeDuplicate);
            }

            dbContext.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(Shift),
                EntityId = entity.Id,
                Action = "CREATE",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = $"Shift created: {entity.Code} — {entity.Name}"
            });
            await dbContext.SaveChangesAsync(ct);
            await versionService.BumpAsync(VersionScopes.Config, $"Shift.Create(id={entity.Id})", ct);

            return Result.Success(new Response(
                entity.Id, entity.Code, entity.Name,
                entity.BeginTime, entity.EndTime, entity.IsNextDay, entity.Note,
                entity.IsActive, entity.CreatedAt, entity.UpdatedAt));
        }

        private static readonly TimeSpan Day = TimeSpan.FromHours(24);

        /// <summary>True if the two daily shift windows share any instant, honouring midnight wrap-around.</summary>
        private static bool ShiftsOverlap(
            TimeOnly aBegin, TimeOnly aEnd, bool aNextDay,
            TimeOnly bBegin, TimeOnly bEnd, bool bNextDay)
        {
            foreach ((TimeSpan s1, TimeSpan e1) in ToArcs(aBegin, aEnd, aNextDay))
            {
                foreach ((TimeSpan s2, TimeSpan e2) in ToArcs(bBegin, bEnd, bNextDay))
                {
                    // Half-open [start, end) overlap: touching at an endpoint is NOT an overlap.
                    if (s1 < e2 && s2 < e1)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>
        ///     Decompose a shift window into 1..2 linear arcs within a single [00:00, 24:00) day.
        ///     A window that crosses midnight (IsNextDay, or End ≤ Begin) splits into [Begin, 24:00) and [00:00, End).
        /// </summary>
        private static List<(TimeSpan Start, TimeSpan End)> ToArcs(TimeOnly begin, TimeOnly end, bool isNextDay)
        {
            TimeSpan s = begin.ToTimeSpan();
            TimeSpan e = end.ToTimeSpan();

            if (!isNextDay && e > s)
            {
                return [(s, e)];
            }

            // Crosses midnight → tail on the current day + head on the next day.
            var arcs = new List<(TimeSpan, TimeSpan)> { (s, Day) };
            if (e > TimeSpan.Zero)
            {
                arcs.Add((TimeSpan.Zero, e));
            }
            return arcs;
        }
    }
}
