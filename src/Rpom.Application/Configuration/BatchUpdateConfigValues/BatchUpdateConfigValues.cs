using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Domain.Access;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;
using Rpom.Domain.Configuration;

namespace Rpom.Application.Configuration.BatchUpdateConfigValues;

public static class BatchUpdateConfigValues
{
    public sealed record Command(IReadOnlyList<Change> Changes) : ICommand<Response>;

    public sealed record Change(string Code, string? Value);

    public sealed record Response(IReadOnlyList<Item> Updated);

    public sealed record Item(string Code, string? Value, DateTime UpdatedAt);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.Changes).NotEmpty();
            RuleForEach(x => x.Changes).ChildRules(c =>
            {
                c.RuleFor(x => x.Code).NotEmpty().MaximumLength(100);
            });
        }
    }

    internal sealed class Handler(
        IDbContext dbContext,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock,
        TicketTableModeTransitionGuard modeTransitionGuard) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            var codes = request.Changes.Select(c => c.Code).ToList();
            var rows = await dbContext.ConfigValues
                .Where(x => codes.Contains(x.Code))
                .ToListAsync(ct);

            var rowMap = rows.ToDictionary(x => x.Code);

            foreach (var change in request.Changes)
            {
                if (!rowMap.TryGetValue(change.Code, out ConfigValue? row))
                {
                    return Result.Failure<Response>(ConfigErrors.NotFound);
                }

                if (!ConfigValueType.IsValidValue(row.ValueType, change.Value))
                {
                    return Result.Failure<Response>(ConfigErrors.InvalidValueForType);
                }

                Result transition = await modeTransitionGuard.ValidateAsync(
                    row.Code,
                    row.Value,
                    change.Value,
                    ct);
                if (transition.IsFailure)
                {
                    return Result.Failure<Response>(transition.Error);
                }
            }

            int staffId = currentStaff.StaffAccountId;
            DateTime now = clock.UtcNow;
            var updated = new List<Item>();
            StaffAccount staff = await dbContext.StaffAccounts.FirstAsync(x => x.Id == staffId, ct);

            foreach (var change in request.Changes)
            {
                ConfigValue row = rowMap[change.Code];

                string? oldValue = row.Value;
                row.Value = change.Value;
                row.UpdatedAt = now;
                row.UpdatedByStaffAccountId = staffId;
                updated.Add(new Item(row.Code, row.Value, row.UpdatedAt));

                dbContext.AuditLogs.Add(new AuditLog
                {
                    EntityType = nameof(ConfigValue),
                    EntityId = 0,
                    Action = "UPDATE",
                    ActorStaffAccountId = staffId,
                    ActorFullName = staff.FullName,
                    Timestamp = now,
                    Summary = $"Config '{change.Code}': '{oldValue}' → '{change.Value}'"
                });
            }

            await dbContext.SaveChangesAsync(ct);
            return Result.Success(new Response(updated));
        }
    }
}
