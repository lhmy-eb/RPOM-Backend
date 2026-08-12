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
using Rpom.Domain.Menu;

namespace Rpom.Application.Items.SetItemRecipe;

/// <summary>
///     Turn <c>Item.HasRecipe</c> on or off on its own, without touching the rest of the item.
///     The recipe window owns this flag, and its payload has none of the category / prep-time /
///     kitchen-station context that UpdateItem requires, so it gets a dedicated command rather
///     than a full item round-trip that could clobber fields it never displayed.
/// </summary>
public static class SetItemRecipe
{
    public sealed record Command(int ItemId, bool HasRecipe) : ICommand<Response>;

    public sealed record Response(int Id, string Code, string Name, bool HasRecipe, int BomLineCount);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.ItemId).GreaterThan(0);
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
            Item? entity = await dbContext.Items
                .FirstOrDefaultAsync(x => x.Id == request.ItemId, ct);
            if (entity is null)
            {
                return Result.Failure<Response>(ItemErrors.NotFound);
            }

            Result guard = await ItemRecipeRules.ValidateTransitionAsync(
                dbContext, entity.Id, entity.HasRecipe, request.HasRecipe, entity.IsStockable, ct);
            if (guard.IsFailure)
            {
                return Result.Failure<Response>(guard.Error);
            }

            int bomLineCount = await dbContext.BomLines
                .CountAsync(bl => bl.SellableItemId == entity.Id, ct);

            if (entity.HasRecipe == request.HasRecipe)
            {
                // No-op: report current state instead of writing an audit row for nothing.
                return Result.Success(new Response(
                    entity.Id, entity.Code, entity.Name, entity.HasRecipe, bomLineCount));
            }

            int staffId = currentStaff.StaffAccountId;
            DateTime now = clock.UtcNow;

            entity.HasRecipe = request.HasRecipe;
            entity.UpdatedAt = now;

            StaffAccount staff = await dbContext.StaffAccounts.FirstAsync(x => x.Id == staffId, ct);
            dbContext.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(Item),
                EntityId = entity.Id,
                Action = "UPDATE",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = $"Item recipe flag: {entity.Code} — hasRecipe: {!request.HasRecipe} → {request.HasRecipe}"
            });

            await dbContext.SaveChangesAsync(ct);
            await versionService.BumpAsync(VersionScopes.Menu, $"Item.SetRecipe(id={entity.Id})", ct);

            return Result.Success(new Response(
                entity.Id, entity.Code, entity.Name, entity.HasRecipe, bomLineCount));
        }
    }
}
