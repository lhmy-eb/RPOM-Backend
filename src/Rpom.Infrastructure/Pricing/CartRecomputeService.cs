using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Pricing;
using Rpom.Domain.Sales;

namespace Rpom.Infrastructure.Pricing;

internal sealed class CartRecomputeService(
    IDbContext dbContext,
    IRoundingConfig rc,
    IDateTimeProvider clock)
    : ICartRecomputeService
{
    public async Task RecomputeAsync(long orderId, CancellationToken ct)
    {
        List<CartItem> cartItems = await dbContext.CartItems
            .Where(c => c.OrderId == orderId)
            .OrderBy(c => c.Id)
            .ToListAsync(ct);

        decimal serviceChargeVatPercent = await dbContext.Orders
            .Where(o => o.Id == orderId)
            .Select(o => o.Ticket.ServiceChargeVatPercent)
            .SingleAsync(ct);

        DateTime now = clock.UtcNow;
        var provisional = new List<ServiceChargeVatAllocationLine>(cartItems.Count);
        foreach (CartItem c in cartItems)
        {
            // Cart is DRAFT — no discount applied (pricing spec §3.5).
            c.ServiceChargeVatPercent = serviceChargeVatPercent;
            var input = new LinePricingInput(
                c.Quantity, c.UnitPrice, c.ChoicePricePerUnit,
                c.VatPercent, c.ServiceChargePercent, c.ServiceChargeVatPercent,
                0m, 0m);

            LinePricingResult r = PricingCalculator.ComputeLine(input, rc);

            provisional.Add(new ServiceChargeVatAllocationLine(c.Id, r));
        }

        // A refund draft contains only signed negative lines; the positive source lines live on
        // the ticket and are not part of this cart. Keep its provisional per-line VAT here. Once
        // sent, TicketRecomputeService sees originals and refunds together and establishes the
        // authoritative aggregate service-charge VAT on the complete ticket.
        ServiceChargeVatAllocationResult allocation = provisional.Any(
            x => x.Pricing.ServiceChargeAmount > 0m)
            ? ServiceChargeVatAllocator.Allocate(provisional, serviceChargeVatPercent)
            : new ServiceChargeVatAllocationResult(
                provisional.Sum(x => x.Pricing.VatScAmount),
                provisional.Select(x => x.Pricing).ToArray());

        for (int i = 0; i < cartItems.Count; i++)
        {
            CartItem c = cartItems[i];
            LinePricingResult r = allocation.Lines[i];

            c.LineSubtotal = r.LineSubtotal;
            c.ServiceChargeAmount = r.ServiceChargeAmount;
            c.VatItemAmount = r.VatItemAmount;
            c.VatScAmount = r.VatScAmount;
            c.VatAmount = r.VatAmount;
            c.LineTotal = r.LineTotal;
            c.UpdatedAt = now;
        }
    }
}
