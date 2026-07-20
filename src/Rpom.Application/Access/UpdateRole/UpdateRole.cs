using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Domain.Access;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;

namespace Rpom.Application.Access.UpdateRole;

/// <summary>
///     Rename / re-describe a CUSTOM role. System roles are immutable (FR-OWN-10 constraint) and the
///     Code is never changed here (role defaults are keyed by Code).
/// </summary>
public static class UpdateRole
{
    public sealed record Command(int Id, string Name, string? Description) : ICommand<Response>;

    public sealed record Response(int Id, string Code, string Name, string? Description, bool IsActive);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.Id).GreaterThan(0);
            RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
            RuleFor(x => x.Description).MaximumLength(500);
        }
    }

    internal sealed class Handler(
        IDbContext db,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            Role? role = await db.Roles.FirstOrDefaultAsync(r => r.Id == request.Id, ct);
            if (role is null) return Result.Failure<Response>(RoleErrors.NotFound);
            if (role.IsSystemRole) return Result.Failure<Response>(RoleErrors.SystemRoleImmutable);

            DateTime now = clock.UtcNow;
            string newName = request.Name.Trim();
            string? newDesc = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();

            var diffs = new List<string>();
            if (role.Name != newName) diffs.Add($"name: '{role.Name}' → '{newName}'");
            if ((role.Description ?? "") != (newDesc ?? "")) diffs.Add("description changed");

            role.Name = newName;
            role.Description = newDesc;
            role.UpdatedAt = now;

            int staffId = currentStaff.StaffAccountId;
            StaffAccount staff = await db.StaffAccounts.FirstAsync(x => x.Id == staffId, ct);
            db.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(Role),
                EntityId = role.Id,
                Action = "UPDATE",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = diffs.Count == 0 ? "Role updated (no changes)" : string.Join("; ", diffs)
            });
            await db.SaveChangesAsync(ct);

            return Result.Success(new Response(role.Id, role.Code, role.Name, role.Description, role.IsActive));
        }
    }
}
