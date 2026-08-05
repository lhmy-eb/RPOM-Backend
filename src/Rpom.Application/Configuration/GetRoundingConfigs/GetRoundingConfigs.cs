using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;

namespace Rpom.Application.Configuration.GetRoundingConfigs;

public static class GetRoundingConfigs
{
    public sealed record Query : IQuery<IReadOnlyList<RoundingConfigItem>>;

    public sealed record RoundingConfigItem(
        string KeyCode,
        short Digits,
        string? Description);

    internal sealed class Handler(IDbContext dbContext)
        : IQueryHandler<Query, IReadOnlyList<RoundingConfigItem>>
    {
        public async Task<Result<IReadOnlyList<RoundingConfigItem>>> Handle(
            Query request, CancellationToken ct)
        {
            var rows = await dbContext.RoundingConfigs
                .OrderBy(x => x.KeyCode)
                .Select(x => new RoundingConfigItem(x.KeyCode, x.Digits, x.Description))
                .ToListAsync(ct);
            return Result.Success<IReadOnlyList<RoundingConfigItem>>(rows);
        }
    }
}
