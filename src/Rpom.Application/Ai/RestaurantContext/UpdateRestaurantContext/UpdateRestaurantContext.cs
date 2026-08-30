using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Domain.Access;
using Rpom.Domain.Ai;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;

namespace Rpom.Application.Ai.RestaurantContext.UpdateRestaurantContext;

/// <summary>
///     Owner/Manager writes the free-text operating context the lock-suggestion LLM reads.
///     Single logical row: if an active <see cref="AiRestaurantContext"/> exists it is updated
///     in place, otherwise one is inserted — there is deliberately no history of past contexts,
///     only "what the AI currently knows".
/// </summary>
public static class UpdateRestaurantContext
{
    public sealed record Command(string Content) : ICommand<Response>;

    public sealed record Response(int Id, DateTime UpdatedAt);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.Content).NotNull().MaximumLength(8000);
        }
    }

    internal sealed class Handler(
        IDbContext db,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command cmd, CancellationToken ct)
        {
            int staffId = currentStaff.StaffAccountId;
            DateTime now = clock.UtcNow;

            var entity = await db.AiRestaurantContexts.Where(c => c.IsActive)
                .OrderByDescending(c => c.UpdatedAt).ThenByDescending(c => c.Id)
                .FirstOrDefaultAsync(ct);

            StaffAccount staff = await db.StaffAccounts.FirstAsync(x => x.Id == staffId, ct);

            if (entity is null)
            {
                // Insert path: Id is DB-generated, so it is only known after the first
                // SaveChangesAsync — the AuditLog write has to follow in a second call.
                entity = new AiRestaurantContext
                {
                    Content = cmd.Content,
                    UpdatedByStaffId = staffId,
                    UpdatedAt = now,
                    IsActive = true,
                };
                db.AiRestaurantContexts.Add(entity);
                await db.SaveChangesAsync(ct);

                db.AuditLogs.Add(new AuditLog
                {
                    EntityType = nameof(AiRestaurantContext),
                    EntityId = entity.Id,
                    Action = "CREATE",
                    ActorStaffAccountId = staffId,
                    ActorFullName = staff.FullName,
                    Timestamp = now,
                    Summary = "Tạo bối cảnh vận hành cho AI",
                });
                await db.SaveChangesAsync(ct);
            }
            else
            {
                entity.Content = cmd.Content;
                entity.UpdatedByStaffId = staffId;
                entity.UpdatedAt = now;

                db.AuditLogs.Add(new AuditLog
                {
                    EntityType = nameof(AiRestaurantContext),
                    EntityId = entity.Id,
                    Action = "UPDATE",
                    ActorStaffAccountId = staffId,
                    ActorFullName = staff.FullName,
                    Timestamp = now,
                    Summary = "Cập nhật bối cảnh vận hành cho AI",
                });
                await db.SaveChangesAsync(ct);
            }

            return Result.Success(new Response(entity.Id, entity.UpdatedAt));
        }
    }
}
