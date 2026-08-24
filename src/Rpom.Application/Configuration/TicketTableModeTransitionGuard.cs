using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Domain.Common;
using Rpom.Domain.Configuration;

namespace Rpom.Application.Configuration;

public sealed class TicketTableModeTransitionGuard(IDbContext dbContext)
{
    public async Task<Result> ValidateAsync(
        string code,
        string? currentValue,
        string? targetValue,
        CancellationToken ct)
    {
        if (code != ConfigCodes.TicketAllowMultipleOpenTicketsPerTable)
        {
            return Result.Success();
        }

        if (!bool.TryParse(targetValue, out bool targetAllowsMultiple))
        {
            return Result.Failure(ConfigErrors.InvalidValueForType);
        }

        bool currentAllowsMultiple = !bool.TryParse(currentValue, out bool parsedCurrent) || parsedCurrent;
        if (currentAllowsMultiple == targetAllowsMultiple)
        {
            return Result.Success();
        }

        bool hasConflict = targetAllowsMultiple
            ? await dbContext.TicketTableAssignments
                .GroupBy(x => x.TicketId)
                .AnyAsync(group => group.Count() > 1, ct)
            : await dbContext.TicketTableAssignments
                .GroupBy(x => x.TableId)
                .AnyAsync(group => group.Count() > 1, ct);

        return hasConflict
            ? Result.Failure(ConfigErrors.TicketTableModeConflict)
            : Result.Success();
    }
}
