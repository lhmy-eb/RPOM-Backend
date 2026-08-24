using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Pricing;
using Rpom.Application.Configuration;
using Rpom.Domain.Sales;

namespace Rpom.Application.Cashier;

internal sealed record TicketAreaTransferResult(
    int ClearedCartItemCount,
    bool UsedTargetServiceCharge);

internal static class TicketAreaTransferEffects
{
    public static async Task<TicketAreaTransferResult> ApplyAsync(
        IDbContext db,
        Ticket ticket,
        int targetAreaId,
        decimal targetServiceChargePercent,
        decimal targetServiceChargeVatPercent,
        IConfigValueService config,
        ITicketRecomputeService recompute,
        CancellationToken ct)
    {
        if (targetAreaId == ticket.AreaId)
        {
            return new TicketAreaTransferResult(0, false);
        }

        List<long> draftOrderIds = await db.Orders
            .Where(order => order.TicketId == ticket.Id && order.Status == OrderStatus.Draft)
            .Select(order => order.Id)
            .ToListAsync(ct);
        List<CartItem> cartItems = draftOrderIds.Count == 0
            ? []
            : await db.CartItems
                .Where(item => draftOrderIds.Contains(item.OrderId))
                .ToListAsync(ct);
        db.CartItems.RemoveRange(cartItems);

        bool useTargetServiceCharge = await config.GetBoolAsync(
            ConfigCodes.TransferUseTargetAreaServiceCharge,
            true,
            ct);
        ticket.AreaId = targetAreaId;
        if (useTargetServiceCharge)
        {
            ticket.ServiceChargePercent = targetServiceChargePercent;
            ticket.ServiceChargeVatPercent = targetServiceChargeVatPercent;
            await recompute.RecomputeAsync(ticket.Id, ct);
        }

        return new TicketAreaTransferResult(cartItems.Count, useTargetServiceCharge);
    }
}
