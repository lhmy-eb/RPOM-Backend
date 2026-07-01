using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Printing;
using Rpom.Domain.Operations;
using Rpom.Domain.Sales;

namespace Rpom.Application.Printing;

internal sealed class PrintJobEnqueuer(IDbContext db, IDateTimeProvider clock) : IPrintJobEnqueuer
{
    public async Task EnqueueKitchenJobsAsync(IReadOnlyCollection<long> orderItemIds, CancellationToken ct)
    {
        if (orderItemIds.Count == 0) return;
        DateTime now = clock.UtcNow;

        var items = await db.OrderItems
            .Where(oi => orderItemIds.Contains(oi.Id))
            .Select(oi => new { oi.Id, oi.KitchenStationId })
            .ToListAsync(ct);

        // Printer per station (BEP).
        var configs = await db.PrintConfigs
            .Where(c => c.PrintType == PrintType.Bep && c.KitchenStationId != null)
            .Select(c => new { c.KitchenStationId, c.PrinterName })
            .ToListAsync(ct);
        var printerByStation = configs
            .GroupBy(c => c.KitchenStationId!.Value)
            .ToDictionary(g => g.Key, g => g.First().PrinterName);

        // Regular items (have a station).
        foreach (var oi in items.Where(i => i.KitchenStationId != null))
        {
            if (!printerByStation.TryGetValue(oi.KitchenStationId!.Value, out string? printer)) continue;
            db.PrintJobs.Add(new PrintJob
            {
                PrintType = PrintType.Bep,
                EntityType = PrintEntityType.OrderItem,
                EntityId = oi.Id,
                PrinterName = printer,
                KitchenStationId = oi.KitchenStationId,
                Status = PrintJobStatus.Pending,
                CreatedAt = now
            });
        }

        // Set-menu containers (no station) -> route by each detail's Item station.
        var containerIds = items.Where(i => i.KitchenStationId == null).Select(i => i.Id).ToList();
        if (containerIds.Count > 0)
        {
            var details = await db.OrderItemDetails
                .Where(d => containerIds.Contains(d.OrderItemId))
                .Join(db.Items, d => d.ItemId, it => it.Id,
                    (d, it) => new { d.Id, it.KitchenStationId })
                .Where(x => x.KitchenStationId != null)
                .ToListAsync(ct);

            foreach (var d in details)
            {
                if (!printerByStation.TryGetValue(d.KitchenStationId!.Value, out string? printer)) continue;
                db.PrintJobs.Add(new PrintJob
                {
                    PrintType = PrintType.Bep,
                    EntityType = PrintEntityType.OrderItemDetail,
                    EntityId = d.Id,
                    PrinterName = printer,
                    KitchenStationId = d.KitchenStationId,
                    Status = PrintJobStatus.Pending,
                    CreatedAt = now
                });
            }
        }
    }

    public async Task EnqueueFinalBillAsync(long ticketId, int counterId, CancellationToken ct)
    {
        DateTime now = clock.UtcNow;
        string? printer = await db.PrintConfigs
            .Where(c => c.CounterId == counterId && c.PrintType == PrintType.KetThuc)
            .Select(c => c.PrinterName)
            .FirstOrDefaultAsync(ct);
        if (printer is null) return; // no config -> skip auto print

        db.PrintJobs.Add(new PrintJob
        {
            PrintType = PrintType.KetThuc,
            EntityType = PrintEntityType.Ticket,
            EntityId = ticketId,
            PrinterName = printer,
            CounterId = counterId,
            Status = PrintJobStatus.Pending,
            CreatedAt = now
        });
    }
}
