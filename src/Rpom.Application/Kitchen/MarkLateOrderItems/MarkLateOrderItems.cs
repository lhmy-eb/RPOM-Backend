using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Configuration;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.Kitchen.MarkLateOrderItems;

/// <summary>
///     Background scan (invoked by MarkLateOrderItemsJob). Stamps IsLate=true on PENDING,
///     kitchen-routed OrderItems / OrderItemDetails whose elapsed time since send exceeds the
///     item's PrepMinutes (fallback: kitchen.late_threshold_minutes). Sticky + idempotent
///     (only false→true). Components clock from their parent's SentAt. No permission — system job.
/// </summary>
public static class MarkLateOrderItems
{
    public sealed record Command : ICommand<Response>;

    public sealed record Response(int LineCount, int ComponentCount);

    internal sealed class Handler(
        IDbContext db,
        IDateTimeProvider clock,
        IConfigValueService config,
        IVersionService versionService) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            DateTime now = clock.UtcNow;
            int fallback = await config.GetIntAsync(ConfigCodes.KitchenLateThresholdMinutes, 15, ct);

            var lines = await db.OrderItems
                .Include(oi => oi.Item)
                .Where(oi => oi.Status == OrderItemStatus.Pending
                             && !oi.IsLate
                             && oi.KitchenStationId != null)
                .ToListAsync(ct);

            var lateLines = lines
                .Where(oi => (now - oi.SentAt).TotalMinutes > (oi.Item.PrepMinutes ?? fallback))
                .ToList();
            foreach (var oi in lateLines)
            {
                oi.IsLate = true;
                oi.UpdatedAt = now;
            }

            var comps = await db.OrderItemDetails
                .Include(d => d.Item)
                .Include(d => d.OrderItem)
                .Where(d => d.Status == OrderItemStatus.Pending
                            && !d.IsLate
                            && d.KitchenStationId != null)
                .ToListAsync(ct);

            var lateComps = comps
                .Where(d => (now - d.OrderItem.SentAt).TotalMinutes > (d.Item.PrepMinutes ?? fallback))
                .ToList();
            foreach (var d in lateComps)
            {
                d.IsLate = true;
                d.UpdatedAt = now;
            }

            await db.SaveChangesAsync(ct);

            // Only bump when something actually flipped to late — avoids version churn on the 30s idle scan.
            if (lateLines.Count + lateComps.Count > 0)
                await versionService.BumpAsync(VersionScopes.Kitchen, "MarkLateOrderItems", ct);

            return Result.Success(new Response(lateLines.Count, lateComps.Count));
        }
    }
}
