using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Domain.Access;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;

namespace Rpom.Application.Access.CreateRole;

/// <summary>
///     Owner defines a new CUSTOM role (label only — FR-OWN-10). Always non-system; permissions
///     are still assigned per account, not through the role. Code is unique and immutable once set.
/// </summary>
public static class CreateRole
{
    public sealed record Command(string Code, string Name, string? Description) : ICommand<Response>;

    public sealed record Response(int Id, string Code, string Name, string? Description, bool IsActive);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            // Case-insensitive here — the handler normalizes to UPPER before persisting. Must
            // start with a letter, then letters / digits / underscore only.
            RuleFor(x => x.Code)
                .NotEmpty().MaximumLength(50)
                .Matches("^[A-Za-z][A-Za-z0-9_]*$")
                .WithMessage("Mã vai trò bắt đầu bằng chữ, chỉ gồm chữ, số và gạch dưới (vd: SHIFT_LEAD).");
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
            string code = request.Code.Trim().ToUpperInvariant();

            bool taken = await db.Roles.AnyAsync(r => r.Code == code, ct);
            if (taken) return Result.Failure<Response>(RoleErrors.CodeTaken);

            DateTime now = clock.UtcNow;
            var role = new Role
            {
                Code = code,
                Name = request.Name.Trim(),
                Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
                IsSystemRole = false,
                IsActive = true,
                CreatedAt = now,
                UpdatedAt = now,
            };
            db.Roles.Add(role);
            await db.SaveChangesAsync(ct); // assigns role.Id

            int staffId = currentStaff.StaffAccountId;
            StaffAccount staff = await db.StaffAccounts.FirstAsync(x => x.Id == staffId, ct);
            db.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(Role),
                EntityId = role.Id,
                Action = "CREATE",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = $"Tạo vai trò {code} — {role.Name}"
            });
            await db.SaveChangesAsync(ct);

            return Result.Success(new Response(role.Id, role.Code, role.Name, role.Description, role.IsActive));
        }
    }
}
