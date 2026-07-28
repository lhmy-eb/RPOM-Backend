using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Domain.Access;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;

namespace Rpom.Application.Access.DeleteRole;

/// <summary>
///     Delete a CUSTOM role. System roles cannot be deleted (FR-OWN-10 constraint); a role still
///     assigned to any StaffAccount is blocked — reassign those accounts first.
/// </summary>
public static class DeleteRole
{
    public sealed record Command(int Id) : ICommand;

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator() => RuleFor(x => x.Id).GreaterThan(0);
    }

    internal sealed class Handler(
        IDbContext db,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock) : ICommandHandler<Command>
    {
        public async Task<Result> Handle(Command request, CancellationToken ct)
        {
            Role? role = await db.Roles.FirstOrDefaultAsync(r => r.Id == request.Id, ct);
            if (role is null) return Result.Failure(RoleErrors.NotFound);
            if (role.IsSystemRole) return Result.Failure(RoleErrors.SystemRoleImmutable);

            bool inUse = await db.StaffAccounts.AnyAsync(s => s.RoleId == role.Id, ct);
            if (inUse) return Result.Failure(RoleErrors.InUse);

            DateTime now = clock.UtcNow;
            int staffId = currentStaff.StaffAccountId;
            StaffAccount staff = await db.StaffAccounts.FirstAsync(x => x.Id == staffId, ct);

            db.Roles.Remove(role);
            db.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(Role),
                EntityId = role.Id,
                Action = "DELETE",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = $"Xoá vai trò {role.Code} — {role.Name}"
            });
            await db.SaveChangesAsync(ct);

            return Result.Success();
        }
    }
}
