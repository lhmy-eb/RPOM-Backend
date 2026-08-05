using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Ai;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Domain.Access;
using Rpom.Domain.Ai;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;

namespace Rpom.Application.Ai.Knowledge.DeleteRestaurantKnowledge;

public static class DeleteRestaurantKnowledge
{
    public sealed record Command(long Id) : ICommand;

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.Id).GreaterThan(0);
        }
    }

    internal sealed class Handler(
        IDbContext db,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock,
        IRestaurantKnowledgeIndexer indexer) : ICommandHandler<Command>
    {
        public async Task<Result> Handle(Command request, CancellationToken ct)
        {
            RestaurantKnowledge? entity = await db.RestaurantKnowledge
                .FirstOrDefaultAsync(x => x.Id == request.Id, ct);
            if (entity is null)
            {
                return Result.Failure(RestaurantKnowledgeErrors.NotFound);
            }

            int staffId = currentStaff.StaffAccountId;
            DateTime now = clock.UtcNow;
            string snapshotTitle = entity.Title;

            // Remove indexed chunks first — the source row still exists at this point,
            // so ReindexAsync-style lookups mid-flight can't race with a half-deleted article.
            await indexer.RemoveAsync(entity.Id, ct);

            db.RestaurantKnowledge.Remove(entity);

            StaffAccount staff = await db.StaffAccounts.FirstAsync(x => x.Id == staffId, ct);
            db.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(RestaurantKnowledge),
                EntityId = request.Id,
                Action = "DELETE",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = $"Restaurant knowledge deleted: {snapshotTitle}",
            });

            await db.SaveChangesAsync(ct);

            return Result.Success();
        }
    }
}
