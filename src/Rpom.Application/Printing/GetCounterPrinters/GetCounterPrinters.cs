using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;

namespace Rpom.Application.Printing.GetCounterPrinters;

public static class GetCounterPrinters
{
    public sealed record Query(int CounterId) : IQuery<Response>;
    public sealed record Response(
        IReadOnlyList<PrinterItem> Printers,
        IReadOnlyList<PrintConfigItem> Configs);
    public sealed record PrinterItem(string PrinterName, string? IpAddress);
    public sealed record PrintConfigItem(string PrintType, string PrinterName);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            var printers = await db.Printers.AsNoTracking()
                .Where(p => p.CounterId == request.CounterId && p.IsActive && p.PrinterName != null)
                .Select(p => new PrinterItem(p.PrinterName!, p.IpAddress))
                .ToListAsync(ct);

            var configs = await db.PrintConfigs.AsNoTracking()
                .Where(c => c.CounterId == request.CounterId)
                .Select(c => new PrintConfigItem(c.PrintType, c.PrinterName))
                .ToListAsync(ct);

            return Result.Success(new Response(printers, configs));
        }
    }
}
