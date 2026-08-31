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

namespace Rpom.Application.ChoiceCategories.UpdateChoiceCategory;

public static class UpdateChoiceCategory
{
    public sealed record Command(
        int Id,
        string Name,
        string? Note,
        short MinChoice,
        short? MaxChoice,
        long DisplayOrder,
        bool IsActive) : ICommand<Response>;

    public sealed record Response(
        int Id,
        string Name,
        string? Note,
        short MinChoice,
        short? MaxChoice,
        long DisplayOrder,
        bool IsActive,
        DateTime CreatedAt,
        DateTime UpdatedAt);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.Id).GreaterThan(0);
            RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
            RuleFor(x => x.Note).MaximumLength(200);
            RuleFor(x => x.MinChoice).GreaterThanOrEqualTo((short)0);
            RuleFor(x => x.MaxChoice)
                .GreaterThanOrEqualTo((short)1)
                .When(x => x.MaxChoice.HasValue)
                .WithMessage("Max của Nhóm lựa chọn phải từ 1 trở lên — đặt Max = 0 thì khách không chọn được gì.");
            RuleFor(x => x.MaxChoice)
                .GreaterThanOrEqualTo(x => x.MinChoice)
                .When(x => x.MaxChoice.HasValue);
            RuleFor(x => x.DisplayOrder).GreaterThanOrEqualTo(0L);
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
            ChoiceCategory? entity = await db.ChoiceCategories.FirstOrDefaultAsync(c => c.Id == request.Id, ct);
            if (entity is null)
            {
                return Result.Failure<Response>(ChoiceCategoryErrors.NotFound);
            }

            string name = request.Name.Trim();
            string nameLower = name.ToLower();
            bool duplicate = await db.ChoiceCategories
                .AnyAsync(c => c.Id != request.Id && c.Name.ToLower() == nameLower, ct);
            if (duplicate)
            {
                return Result.Failure<Response>(ChoiceCategoryErrors.NameDuplicate);
            }

            // Moving the group limits re-opens every rule SetModifiers enforces from the other
            // side: dropping MaxChoice below some modifier's MaxPerModifier, or raising MinChoice
            // past what the group can add up to, breaks the same invariants.
            if (entity.MinChoice != request.MinChoice || entity.MaxChoice != request.MaxChoice)
            {
                List<ChoiceCategoryLimitRules.Row> rows = await db.Modifiers
                    .Where(m => m.ChoiceCategoryId == request.Id)
                    .Select(m => new ChoiceCategoryLimitRules.Row(
                        m.ItemId, m.Item.Name, m.MinPerModifier, m.MaxPerModifier, m.IsActive))
                    .ToListAsync(ct);

                Error? limitError = ChoiceCategoryLimitRules.Validate(
                    request.MinChoice, request.MaxChoice, rows);
                if (limitError is not null)
                {
                    return Result.Failure<Response>(limitError);
                }
            }

            int staffId = currentStaff.StaffAccountId;
            DateTime now = clock.UtcNow;

            entity.Name = name;
            entity.Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
            entity.MinChoice = request.MinChoice;
            entity.MaxChoice = request.MaxChoice;
            entity.DisplayOrder = request.DisplayOrder;
            entity.IsActive = request.IsActive;
            entity.UpdatedAt = now;

            StaffAccount staff = await db.StaffAccounts.FirstAsync(x => x.Id == staffId, ct);
            db.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(ChoiceCategory),
                EntityId = entity.Id,
                Action = "UPDATE",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = $"ChoiceCategory updated: {entity.Name}"
            });

            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                return Result.Failure<Response>(ChoiceCategoryErrors.NameDuplicate);
            }

            await versionService.BumpAsync(VersionScopes.Menu, $"ChoiceCategory.Update(id={entity.Id})", ct);

            return Result.Success(new Response(
                entity.Id, entity.Name, entity.Note, entity.MinChoice, entity.MaxChoice,
                entity.DisplayOrder, entity.IsActive, entity.CreatedAt, entity.UpdatedAt));
        }
    }
}
