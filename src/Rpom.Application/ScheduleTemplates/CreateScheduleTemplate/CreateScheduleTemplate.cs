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
using Rpom.Domain.Scheduling;

namespace Rpom.Application.ScheduleTemplates.CreateScheduleTemplate;

public static class CreateScheduleTemplate
{
    public sealed record Command(
        string Name,
        string? Description,
        IReadOnlyList<Line> Lines) : ICommand<Response>;

    public sealed record Line(byte DayOfWeek, int ShiftId, int RoleId, int RequiredCount);

    public sealed record Response(
        int Id,
        string Name,
        string? Description,
        bool IsActive,
        IReadOnlyList<LineResponse> Lines,
        DateTime CreatedAt,
        DateTime UpdatedAt);

    public sealed record LineResponse(int Id, byte DayOfWeek, int ShiftId, int RoleId, int RequiredCount);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
            RuleFor(x => x.Description).MaximumLength(500);
            RuleForEach(x => x.Lines).ChildRules(l =>
            {
                l.RuleFor(y => y.DayOfWeek).InclusiveBetween((byte)1, (byte)7);
                l.RuleFor(y => y.RequiredCount).GreaterThan(0);
            });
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
            // Duplicate line guard (weekday + shift + role).
            bool hasDuplicate = request.Lines
                .GroupBy(l => (l.DayOfWeek, l.ShiftId, l.RoleId))
                .Any(g => g.Count() > 1);
            if (hasDuplicate)
            {
                return Result.Failure<Response>(ScheduleTemplateErrors.DuplicateLine);
            }

            // Referential guards — shifts and roles must exist and be active.
            var shiftIds = request.Lines.Select(l => l.ShiftId).Distinct().ToList();
            int activeShifts = await dbContext.Shifts.CountAsync(s => shiftIds.Contains(s.Id) && s.IsActive, ct);
            if (activeShifts != shiftIds.Count)
            {
                return Result.Failure<Response>(ScheduleTemplateErrors.InvalidShift);
            }

            var roleIds = request.Lines.Select(l => l.RoleId).Distinct().ToList();
            int activeRoles = await dbContext.Roles.CountAsync(r => roleIds.Contains(r.Id) && r.IsActive, ct);
            if (activeRoles != roleIds.Count)
            {
                return Result.Failure<Response>(ScheduleTemplateErrors.InvalidRole);
            }

            int staffId = currentStaff.StaffAccountId;
            DateTime now = clock.UtcNow;

            var entity = new ScheduleTemplate
            {
                Name = request.Name.Trim(),
                Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
                IsActive = true,
                CreatedAt = now,
                UpdatedAt = now,
                Lines = request.Lines.Select(l => new ScheduleTemplateLine
                {
                    DayOfWeek = l.DayOfWeek,
                    ShiftId = l.ShiftId,
                    RoleId = l.RoleId,
                    RequiredCount = l.RequiredCount
                }).ToList()
            };
            dbContext.ScheduleTemplates.Add(entity);

            StaffAccount staff = await dbContext.StaffAccounts.FirstAsync(x => x.Id == staffId, ct);
            await dbContext.SaveChangesAsync(ct);

            dbContext.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(ScheduleTemplate),
                EntityId = entity.Id,
                Action = "CREATE",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = $"Schedule template created: {entity.Name} ({entity.Lines.Count} lines)"
            });
            await dbContext.SaveChangesAsync(ct);
            await versionService.BumpAsync(VersionScopes.Schedule, $"ScheduleTemplate.Create(id={entity.Id})", ct);

            return Result.Success(Map(entity));
        }

        private static Response Map(ScheduleTemplate e) => new(
            e.Id, e.Name, e.Description, e.IsActive,
            e.Lines.Select(l => new LineResponse(l.Id, l.DayOfWeek, l.ShiftId, l.RoleId, l.RequiredCount)).ToList(),
            e.CreatedAt, e.UpdatedAt);
    }
}
