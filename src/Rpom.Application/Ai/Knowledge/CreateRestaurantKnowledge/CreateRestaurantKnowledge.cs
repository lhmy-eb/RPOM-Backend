using FluentValidation;
using Rpom.Application.Abstraction.Ai;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Domain.Access;
using Rpom.Domain.Ai;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace Rpom.Application.Ai.Knowledge.CreateRestaurantKnowledge;

public static class CreateRestaurantKnowledge
{
    public sealed record Command(string Title, string Content, bool IsActive) : ICommand<Response>;

    public sealed record Response(long Id);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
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
            int staffId = currentStaff.StaffAccountId;
            DateTime now = clock.UtcNow;

            var entity = new RestaurantKnowledge
            {
                Title = request.Title.Trim(),
                Content = request.Content,
                IsActive = request.IsActive,
                CreatedAt = now,
                UpdatedAt = now,
            };
            db.RestaurantKnowledge.Add(entity);
            await db.SaveChangesAsync(ct);

            StaffAccount staff = await db.StaffAccounts.FirstAsync(x => x.Id == staffId, ct);
            db.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(RestaurantKnowledge),
                EntityId = entity.Id,
                Action = "CREATE",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = $"Restaurant knowledge created: {entity.Title}",
            });
            await db.SaveChangesAsync(ct);

            await indexer.ReindexAsync(entity.Id, ct);

            return Result.Success(new Response(entity.Id));
        }
    }
}
