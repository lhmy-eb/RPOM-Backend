using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.Billing.DocumentProjection;

public static class BillingDocumentProjector
{
    public const string ServiceChargeItemCode = "SERVICE_CHARGE";
    public const string ServiceChargeItemName = "Phí phục vụ";
    public const string ServiceChargeUomCode = "LAN";
    public const string ServiceChargeUomName = "Lần";

    public static Result<BillingDocument> Project(BillingDocumentSource source)
    {
        List<WorkingLine> items = [];
        List<BillingDocumentSourceLine> ordered = source.Lines
            .OrderBy(x => x.DisplayOrder)
            .ToList();

        if (!IsWhole(source.TotalAmount) || !IsWhole(source.VatAmount))
        {
            return Failure();
        }

        foreach (BillingDocumentSourceLine line in ordered)
        {
            if (line.VatAmount != line.VatItemAmount + line.VatScAmount)
            {
                return Failure();
            }

            if ((line.ServiceChargeAmount != 0m || line.VatScAmount != 0m) &&
                line.ServiceChargeVatPercent != source.ServiceChargeVatPercent)
            {
                return Failure();
            }

            decimal unitPrice = RoundWhole(line.UnitPrice + line.ChoicePricePerUnit);
            decimal totalGoods = line.Quantity * unitPrice;
            if (!IsWhole(totalGoods) || totalGoods != RoundWhole(line.LineSubtotal))
            {
                return Failure();
            }

            decimal discount = RoundWhole(line.DiscountAmount);
            if (discount < 0m || discount > totalGoods)
            {
                return Failure();
            }

            items.Add(new WorkingLine(
                line,
                unitPrice,
                totalGoods,
                discount,
                totalGoods - discount));
        }

        decimal totalVatItem = ordered.Sum(x => x.VatItemAmount);
        decimal totalVatSc = ordered.Sum(x => x.VatScAmount);
        if (totalVatItem + totalVatSc != source.VatAmount ||
            ordered.Sum(x => x.ServiceChargeAmount) != source.ServiceChargeAmount)
        {
            return Failure();
        }

        decimal targetAmountWithoutVat = source.TotalAmount - source.VatAmount;
        bool hasServiceCharge = source.ServiceChargeAmount != 0m || totalVatSc != 0m;

        if (!hasServiceCharge && !BalanceDiscounts(items, targetAmountWithoutVat))
        {
            return Failure();
        }

        var resultLines = items.Select(x => new BillingDocumentLine(
            false,
            x.Source.ItemCode,
            x.Source.ItemName,
            x.Source.UomCode,
            x.Source.UomName,
            x.Source.Quantity,
            x.UnitPrice,
            x.TotalGoods,
            x.DiscountAmount,
            x.Source.LineDiscountPercent,
            x.Source.TicketDiscountPercent,
            x.Source.VatPercent,
            x.AmountWithoutVat,
            x.Source.VatItemAmount,
            x.AmountWithoutVat + x.Source.VatItemAmount,
            x.Source.DisplayOrder)).ToList();

        if (hasServiceCharge)
        {
            decimal serviceChargeBase = targetAmountWithoutVat - resultLines.Sum(x => x.AmountWithoutVat);
            if (serviceChargeBase < 0m || !IsWhole(serviceChargeBase))
            {
                return Failure();
            }

            int displayOrder = resultLines.Count == 0
                ? 1
                : resultLines.Max(x => x.DisplayOrder) + 1;
            resultLines.Add(new BillingDocumentLine(
                true,
                ServiceChargeItemCode,
                ServiceChargeItemName,
                ServiceChargeUomCode,
                ServiceChargeUomName,
                1m,
                serviceChargeBase,
                serviceChargeBase,
                0m,
                0m,
                0m,
                source.ServiceChargeVatPercent,
                serviceChargeBase,
                totalVatSc,
                serviceChargeBase + totalVatSc,
                displayOrder));
        }

        if (resultLines.Any(x =>
                x.AmountWithoutVat + x.VatAmount != x.TotalAmount ||
                RoundWhole(x.AmountWithoutVat * x.VatPercent / 100m) != x.VatAmount) ||
            resultLines.Where(x => !x.IsServiceCharge)
                .Any(x => x.Quantity * x.UnitPrice != x.TotalGoods ||
                          x.TotalGoods - x.DiscountAmount != x.AmountWithoutVat) ||
            resultLines.Sum(x => x.AmountWithoutVat) != targetAmountWithoutVat ||
            resultLines.Sum(x => x.VatAmount) != source.VatAmount ||
            resultLines.Sum(x => x.TotalAmount) != source.TotalAmount ||
            resultLines.Count(x => x.IsServiceCharge) > 1)
        {
            return Failure();
        }

        return Result.Success(new BillingDocument(
            targetAmountWithoutVat,
            source.VatAmount,
            source.TotalAmount,
            resultLines));
    }

    private static bool BalanceDiscounts(List<WorkingLine> items, decimal targetAmountWithoutVat)
    {
        decimal delta = targetAmountWithoutVat - items.Sum(x => x.AmountWithoutVat);
        if (!IsWhole(delta))
        {
            return false;
        }

        IEnumerable<WorkingLine> candidates = items
            .OrderByDescending(x => Math.Abs(x.Source.DiscountAmount - x.DiscountAmount))
            .ThenBy(x => x.Source.DisplayOrder);

        while (delta != 0m)
        {
            WorkingLine? candidate = delta > 0m
                ? candidates.FirstOrDefault(x => x.DiscountAmount > 0m)
                : candidates.FirstOrDefault(x => x.DiscountAmount < x.TotalGoods);
            if (candidate is null)
            {
                return false;
            }

            decimal step = delta > 0m ? 1m : -1m;
            candidate.DiscountAmount -= step;
            candidate.AmountWithoutVat += step;
            delta -= step;
        }

        return true;
    }

    private static decimal RoundWhole(decimal value) =>
        Math.Round(value, 0, MidpointRounding.AwayFromZero);

    private static bool IsWhole(decimal value) => value == RoundWhole(value);

    private static Result<BillingDocument> Failure() =>
        Result.Failure<BillingDocument>(BillingDocumentErrors.DataIntegrity);

    private sealed class WorkingLine(
        BillingDocumentSourceLine source,
        decimal unitPrice,
        decimal totalGoods,
        decimal discountAmount,
        decimal amountWithoutVat)
    {
        public BillingDocumentSourceLine Source { get; } = source;
        public decimal UnitPrice { get; } = unitPrice;
        public decimal TotalGoods { get; } = totalGoods;
        public decimal DiscountAmount { get; set; } = discountAmount;
        public decimal AmountWithoutVat { get; set; } = amountWithoutVat;
    }
}
