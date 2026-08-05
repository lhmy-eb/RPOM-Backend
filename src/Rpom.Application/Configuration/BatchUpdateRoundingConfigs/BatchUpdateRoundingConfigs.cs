using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.Pricing;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Domain.Common;
using Rpom.Domain.Configuration;

namespace Rpom.Application.Configuration.BatchUpdateRoundingConfigs;

public static class BatchUpdateRoundingConfigs
{
    public sealed record Command(IReadOnlyList<Change> Changes) : ICommand<Response>;

    public sealed record Change(string KeyCode, short Digits);

    public sealed record Response(IReadOnlyList<Item> Updated);

    public sealed record Item(string KeyCode, short Digits, DateTime UpdatedAt);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.Changes).NotEmpty();
            RuleForEach(x => x.Changes).ChildRules(c =>
            {
                c.RuleFor(x => x.KeyCode).NotEmpty().MaximumLength(50);
                c.RuleFor(x => x.Digits).InclusiveBetween((short)0, (short)4);
            });
        }
    }

    internal sealed class Handler(
        IDbContext dbContext,
        IDateTimeProvider clock,
        IVersionService versionService,
        IRoundingCacheInvalidator cacheInvalidator) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            var keyCodes = request.Changes.Select(c => c.KeyCode).ToList();
            var rows = await dbContext.RoundingConfigs
                .Where(x => keyCodes.Contains(x.KeyCode))
                .ToListAsync(ct);

            var rowMap = rows.ToDictionary(x => x.KeyCode);
            DateTime now = clock.UtcNow;
            var updated = new List<Item>();

            foreach (var change in request.Changes)
            {
                if (!rowMap.TryGetValue(change.KeyCode, out RoundingConfig? row))
                {
                    return Result.Failure<Response>(RoundingConfigErrors.NotFound);
                }

                row.Digits = change.Digits;
                row.UpdatedAt = now;
                updated.Add(new Item(row.KeyCode, row.Digits, row.UpdatedAt));
            }

            await dbContext.SaveChangesAsync(ct);
            cacheInvalidator.Invalidate();
            await versionService.BumpAsync(
                VersionScopes.Config, "RoundingConfig.BatchUpdate", ct);

            return Result.Success(new Response(updated));
        }
    }
}
