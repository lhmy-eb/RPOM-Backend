using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Operations;

namespace Rpom.Application.Printing.GetPrintJobs;

public static class GetPrintJobs
{
    public sealed record Query(int? CounterId, int? KitchenStationId, int Take) : IQuery<Response>;

    public sealed record Response(IReadOnlyList<Job> Jobs);

    public sealed record Job(long PrintJobId, string PrintType, string EntityType, long EntityId,
        string PrinterName, DateTime CreatedAt);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            int take = request.Take is > 0 and <= 100 ? request.Take : 20;

            IQueryable<PrintJob> q = db.PrintJobs.AsNoTracking()
                .Where(j => j.Status == PrintJobStatus.Pending);

            q = request.KitchenStationId is not null
                ? q.Where(j => j.KitchenStationId == request.KitchenStationId)
                : q.Where(j => j.CounterId == request.CounterId);

            var jobs = await q.OrderBy(j => j.CreatedAt).ThenBy(j => j.Id)
                .Take(take)
                .Select(j => new Job(j.Id, j.PrintType, j.EntityType, j.EntityId, j.PrinterName, j.CreatedAt))
                .ToListAsync(ct);

            return Result.Success(new Response(jobs));
        }
    }
}
