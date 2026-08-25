using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Common;
using Rpom.Domain.Access;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;

namespace Rpom.Application.Access.UpdateStaffAccount;

public static class UpdateStaffAccount
{
    public sealed record Command(
        int Id,
        string FullName,
        string? Phone,
        string? Email,
        int RoleId,
        bool IsActive,
        bool IsLocked) : ICommand<Response>;

    public sealed record Response(
        int Id, string Username, string FullName, string? Phone, string? Email,
        int RoleId, string RoleCode, string RoleName, bool IsActive, bool IsLocked,
        DateTime? LastLoginAt, DateTime CreatedAt, DateTime UpdatedAt);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.Id).GreaterThan(0);
            RuleFor(x => x.FullName).NotEmpty().MaximumLength(200);
            RuleFor(x => x.Phone).MaximumLength(20).PhoneFormat();
            RuleFor(x => x.Email).MaximumLength(200).EmailFormat();
            RuleFor(x => x.RoleId).GreaterThan(0);
        }
    }

    internal sealed class Handler(
        IDbContext db,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock,
        IVersionService versionService) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            StaffAccount? entity = await db.StaffAccounts
                .Include(x => x.Role)
                .FirstOrDefaultAsync(x => x.Id == request.Id, ct);
            if (entity is null)
            {
                return Result.Failure<Response>(AccessErrors.StaffNotFound);
            }

            StaffAccount actor = await db.StaffAccounts
                .Include(x => x.Role)
                .FirstAsync(x => x.Id == currentStaff.StaffAccountId, ct);

            if (entity.RoleId != request.RoleId)
            {
                Role? newRole = await db.Roles.FirstOrDefaultAsync(r => r.Id == request.RoleId, ct);
                if (newRole is null)
                {
                    return Result.Failure<Response>(AccessErrors.RoleNotFound);
                }

                // Ai sửa được nhân sự cũng gọi được API này, nên nếu không chặn thì họ tự nâng
                // mình lên OWNER. Chỉ chủ nhà hàng mới phát được vai trò quyền cao; giữ nguyên
                // vai trò cũ (RoleId không đổi) thì không bị chặn.
                if (Roles.Elevated.Contains(newRole.Code) && actor.Role.Code != Roles.Owner)
                {
                    return Result.Failure<Response>(AccessErrors.RoleNotAssignable);
                }
            }

            // Vô hiệu hoá/khoá tài khoản cuối cùng còn quyền phân quyền = khoá cứng hệ thống.
            if ((!request.IsActive || request.IsLocked)
                && await AccessGuards.IsLastPermissionAdminAsync(db, entity.Id, ct))
            {
                return Result.Failure<Response>(AccessErrors.LastPermissionAdmin);
            }

            DateTime now = clock.UtcNow;
            entity.FullName = request.FullName.Trim();
            entity.Phone = string.IsNullOrWhiteSpace(request.Phone) ? null : request.Phone.Trim();
            entity.Email = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim();
            entity.RoleId = request.RoleId;
            entity.IsActive = request.IsActive;
            entity.IsLocked = request.IsLocked;
            entity.UpdatedAt = now;

            db.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(StaffAccount),
                EntityId = entity.Id,
                Action = "UPDATE",
                ActorStaffAccountId = actor.Id,
                ActorFullName = actor.FullName,
                Timestamp = now,
                Summary = $"Staff account updated: {entity.Username}"
            });

            await db.SaveChangesAsync(ct);
            await versionService.BumpAsync(VersionScopes.Access, $"StaffAccount.Update(id={entity.Id})", ct);

            Role role = await db.Roles.FirstAsync(r => r.Id == entity.RoleId, ct);
            return Result.Success(new Response(
                entity.Id, entity.Username, entity.FullName, entity.Phone, entity.Email,
                entity.RoleId, role.Code, role.Name, entity.IsActive, entity.IsLocked,
                entity.LastLoginAt, entity.CreatedAt, entity.UpdatedAt));
        }
    }
}
