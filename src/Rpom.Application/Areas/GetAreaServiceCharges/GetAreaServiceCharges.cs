using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Restaurant;

namespace Rpom.Application.Areas.GetAreaServiceCharges;

/// <summary>
///     Read model for the dedicated "service charge per area" ERP window. Returns every area
///     with its counter and its two configurable service-charge percentages, ordered so the FE
///     can group by counter. Deliberately separate from ListAreas so the SC window stays decoupled.
/// </summary>
public static class GetAreaServiceCharges
{
    public sealed record Query : IQuery<IReadOnlyList<Response>>;

    public sealed record Response(
        int AreaId,
        string AreaName,
        int CounterId,
        string CounterName,
        short DisplayOrder,
        bool IsActive,
        decimal ServiceChargePercent,
        decimal ServiceChargeVatPercent);

    internal sealed class Handler(IDbContext dbContext) : IQueryHandler<Query, IReadOnlyList<Response>>
    {
        public async Task<Result<IReadOnlyList<Response>>> Handle(Query request, CancellationToken ct)
        {
            List<Response> rows = await dbContext.Areas
                .OrderBy(a => a.Counter.Name).ThenBy(a => a.DisplayOrder).ThenBy(a => a.Name)
                .Select(a => new Response(
                    a.Id, a.Name, a.CounterId, a.Counter.Name, a.DisplayOrder, a.IsActive,
                    a.ServiceChargePercent, a.ServiceChargeVatPercent))
                .ToListAsync(ct);

            return Result.Success<IReadOnlyList<Response>>(rows);
        }
    }
}
