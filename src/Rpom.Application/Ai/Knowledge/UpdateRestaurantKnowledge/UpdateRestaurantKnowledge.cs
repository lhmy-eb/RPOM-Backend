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

namespace Rpom.Application.Ai.Knowledge.UpdateRestaurantKnowledge;

public static class UpdateRestaurantKnowledge
{
    public sealed record Command(long Id, string Title, string Content, bool IsActive) : ICommand<Response>;

    public sealed record Response(long Id);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.Id).GreaterThan(0);
            RuleFor(x => x.Title).NotEmpty().MaximumLength(200);
            RuleFor(x => x.Content).NotEmpty();
        }
    }

    internal sealed class Handler(
        IDbContext db,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock,
        IRestaurantKnowledgeIndexer indexer) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            RestaurantKnowledge? entity = await db.RestaurantKnowledge
                .FirstOrDefaultAsync(x => x.Id == request.Id, ct);
            if (entity is null)
            {
                return Result.Failure<Response>(RestaurantKnowledgeErrors.NotFound);
            }

            int staffId = currentStaff.StaffAccountId;
            DateTime now = clock.UtcNow;

            entity.Title = request.Title.Trim();
            entity.Content = request.Content;
            entity.IsActive = request.IsActive;
            entity.UpdatedAt = now;

            StaffAccount staff = await db.StaffAccounts.FirstAsync(x => x.Id == staffId, ct);
            db.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(RestaurantKnowledge),
                EntityId = entity.Id,
                Action = "UPDATE",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = $"Restaurant knowledge updated: {entity.Title}",
            });
            await db.SaveChangesAsync(ct);

            // Re-embed on every save — content may have changed; IsActive=false makes the
            // indexer remove the chunks instead (article no longer searchable).
            await indexer.ReindexAsync(entity.Id, ct);

            return Result.Success(new Response(entity.Id));
        }
    }
}
