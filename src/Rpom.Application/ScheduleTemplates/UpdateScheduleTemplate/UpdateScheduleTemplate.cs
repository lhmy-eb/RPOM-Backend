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

namespace Rpom.Application.ScheduleTemplates.UpdateScheduleTemplate;

public static class UpdateScheduleTemplate
{
    public sealed record Command(
        int Id,
        string Name,
        string? Description,
        bool IsActive,
        IReadOnlyList<Line> Lines) : ICommand<Response>;

    public sealed record Line(byte DayOfWeek, int ShiftId, int RoleId, int RequiredCount);

    public sealed record Response(
        int Id, string Name, string? Description, bool IsActive,
        IReadOnlyList<LineResponse> Lines, DateTime CreatedAt, DateTime UpdatedAt);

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
            if (request.Lines.GroupBy(l => (l.DayOfWeek, l.ShiftId, l.RoleId)).Any(g => g.Count() > 1))
            {
                return Result.Failure<Response>(ScheduleTemplateErrors.DuplicateLine);
            }

            ScheduleTemplate? entity = await dbContext.ScheduleTemplates
                .Include(x => x.Lines)
                .FirstOrDefaultAsync(x => x.Id == request.Id, ct);
            if (entity is null)
            {
                return Result.Failure<Response>(ScheduleTemplateErrors.NotFound);
            }

            var shiftIds = request.Lines.Select(l => l.ShiftId).Distinct().ToList();
            if (await dbContext.Shifts.CountAsync(s => shiftIds.Contains(s.Id) && s.IsActive, ct) != shiftIds.Count)
            {
                return Result.Failure<Response>(ScheduleTemplateErrors.InvalidShift);
            }

            var roleIds = request.Lines.Select(l => l.RoleId).Distinct().ToList();
            if (await dbContext.Roles.CountAsync(r => roleIds.Contains(r.Id) && r.IsActive, ct) != roleIds.Count)
            {
                return Result.Failure<Response>(ScheduleTemplateErrors.InvalidRole);
            }

            int staffId = currentStaff.StaffAccountId;
            DateTime now = clock.UtcNow;

            entity.Name = request.Name.Trim();
            entity.Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
            entity.IsActive = request.IsActive;
            entity.UpdatedAt = now;

            // Replace the whole line set; cascade delete removes the orphaned rows.
            dbContext.ScheduleTemplateLines.RemoveRange(entity.Lines);
            entity.Lines.Clear();
            foreach (Line l in request.Lines)
            {
                entity.Lines.Add(new ScheduleTemplateLine
                {
                    ScheduleTemplateId = entity.Id,
                    DayOfWeek = l.DayOfWeek,
                    ShiftId = l.ShiftId,
                    RoleId = l.RoleId,
                    RequiredCount = l.RequiredCount
                });
            }

            StaffAccount staff = await dbContext.StaffAccounts.FirstAsync(x => x.Id == staffId, ct);
            dbContext.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(ScheduleTemplate),
                EntityId = entity.Id,
                Action = "UPDATE",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = $"Schedule template updated: {entity.Name} ({entity.Lines.Count} lines)"
            });
            await dbContext.SaveChangesAsync(ct);
            await versionService.BumpAsync(VersionScopes.Schedule, $"ScheduleTemplate.Update(id={entity.Id})", ct);

            return Result.Success(new Response(
                entity.Id, entity.Name, entity.Description, entity.IsActive,
                entity.Lines.Select(l => new LineResponse(l.Id, l.DayOfWeek, l.ShiftId, l.RoleId, l.RequiredCount)).ToList(),
                entity.CreatedAt, entity.UpdatedAt));
        }
    }
}
