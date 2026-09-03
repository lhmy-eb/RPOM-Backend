namespace Rpom.Application.Abstraction.Pricing;

public readonly record struct ServiceChargeVatAllocationLine(
    long StableId,
    LinePricingResult Pricing);

public sealed record ServiceChargeVatAllocationResult(
    decimal TotalVatScAmount,
    IReadOnlyList<LinePricingResult> Lines);

/// <summary>
///     Aligns provisionally rounded line VAT with the single whole-VND service-charge VAT amount
///     represented on customer and electronic-invoice documents.
/// </summary>
public static class ServiceChargeVatAllocator
{
    public static bool CanAllocate(
        IReadOnlyList<ServiceChargeVatAllocationLine> lines,
        decimal serviceChargeVatPercent)
    {
        decimal delta = CalculateTarget(lines, serviceChargeVatPercent)
                        - lines.Sum(x => x.Pricing.VatScAmount);
        if (delta == 0m)
        {
            return true;
        }

        IEnumerable<LinePricingResult> carriers = lines
            .Where(x => x.Pricing.ServiceChargeAmount > 0m)
            .Select(x => x.Pricing);
        return delta > 0m
            ? carriers.Any()
            : carriers.Sum(x => Math.Max(0m, x.VatScAmount)) >= Math.Abs(delta);
    }

    public static ServiceChargeVatAllocationResult Allocate(
        IReadOnlyList<ServiceChargeVatAllocationLine> lines,
        decimal serviceChargeVatPercent)
    {
        decimal target = CalculateTarget(lines, serviceChargeVatPercent);

        LinePricingResult[] adjusted = lines.Select(x => x.Pricing).ToArray();
        decimal delta = target - adjusted.Sum(x => x.VatScAmount);

        while (delta != 0m)
        {
            decimal direction = delta > 0m ? 1m : -1m;
            int[] candidates = Enumerable.Range(0, lines.Count)
                .Where(i => lines[i].Pricing.ServiceChargeAmount > 0m)
                .Where(i => direction > 0m || adjusted[i].VatScAmount > 0m)
                .OrderByDescending(i => direction * (
                    lines[i].Pricing.ServiceChargeAmount * serviceChargeVatPercent / 100m
                    - adjusted[i].VatScAmount))
                .ThenBy(i => lines[i].StableId)
                .ToArray();

            if (candidates.Length == 0)
            {
                throw new InvalidOperationException(
                    "Service-charge VAT delta has no positive line available for allocation.");
            }

            int index = candidates[0];
            decimal magnitude = Math.Min(1m, Math.Abs(delta));
            if (direction < 0m)
            {
                magnitude = Math.Min(magnitude, adjusted[index].VatScAmount);
            }

            decimal step = direction * magnitude;
            adjusted[index] = adjusted[index] with
            {
                VatScAmount = adjusted[index].VatScAmount + step,
                VatAmount = adjusted[index].VatAmount + step,
                LineTotal = adjusted[index].LineTotal + step
            };
            delta -= step;
        }

        return new ServiceChargeVatAllocationResult(target, adjusted);
    }

    private static decimal CalculateTarget(
        IReadOnlyList<ServiceChargeVatAllocationLine> lines,
        decimal serviceChargeVatPercent) =>
        Math.Round(
            lines.Sum(x => x.Pricing.ServiceChargeAmount) * serviceChargeVatPercent / 100m,
            0,
            MidpointRounding.AwayFromZero);
}
