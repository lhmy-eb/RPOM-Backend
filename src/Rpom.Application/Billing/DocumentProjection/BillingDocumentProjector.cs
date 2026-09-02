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

        if (!IsWhole(source.TotalAmount) || !IsWhole(source.VatAmount) ||
            source.ServiceChargeVatPercent is < 0m or > 100m)
        {
            return Failure();
        }

        foreach (BillingDocumentSourceLine line in ordered)
        {
            bool isRefund = line.Quantity < 0m;
            if (line.VatPercent is < 0m or > 100m ||
                line.ServiceChargeVatPercent is < 0m or > 100m ||
                line.Quantity == 0m ||
                (!isRefund && (line.VatItemAmount < 0m || line.ServiceChargeAmount < 0m ||
                               line.VatScAmount < 0m || line.VatAmount < 0m)) ||
                (isRefund && (line.VatItemAmount > 0m || line.ServiceChargeAmount > 0m ||
                              line.VatScAmount > 0m || line.VatAmount > 0m)) ||
                line.VatAmount != line.VatItemAmount + line.VatScAmount)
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
            if (unitPrice < 0m || !IsWhole(totalGoods) ||
                totalGoods != RoundWhole(line.LineSubtotal))
            {
                return Failure();
            }

            decimal discount = RoundWhole(line.DiscountAmount);
            bool invalidSaleDiscount =
                !isRefund && (discount < 0m || discount > totalGoods);
            bool invalidRefundDiscount =
                isRefund && (discount < totalGoods || discount > 0m);
            if (invalidSaleDiscount || invalidRefundDiscount)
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
        if (!IsWhole(delta) || Math.Abs(delta) > items.Count)
        {
            return false;
        }

        IEnumerable<WorkingLine> candidates = items
            .OrderByDescending(x => Math.Abs(x.Source.DiscountAmount - x.DiscountAmount))
            .ThenBy(x => x.Source.DisplayOrder);

        while (delta != 0m)
        {
            decimal step = delta > 0m ? 1m : -1m;
            WorkingLine? candidate = candidates.FirstOrDefault(x =>
                CanApplyDiscountAdjustment(x, step));
            if (candidate is null)
            {
                return false;
            }

            candidate.DiscountAmount -= step;
            candidate.AmountWithoutVat += step;
            delta -= step;
        }

        return true;
    }

    private static bool CanApplyDiscountAdjustment(WorkingLine line, decimal baseStep)
    {
        decimal adjustedDiscount = line.DiscountAmount - baseStep;
        decimal adjustedBase = line.AmountWithoutVat + baseStep;
        bool withinBounds = line.Source.Quantity < 0m
            ? adjustedDiscount >= line.TotalGoods && adjustedDiscount <= 0m
            : adjustedDiscount >= 0m && adjustedDiscount <= line.TotalGoods;
        return withinBounds &&
               RoundWhole(adjustedBase * line.Source.VatPercent / 100m) ==
               line.Source.VatItemAmount;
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
