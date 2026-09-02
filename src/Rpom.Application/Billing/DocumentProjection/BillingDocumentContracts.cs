namespace Rpom.Application.Billing.DocumentProjection;

public sealed record BillingDocumentSource(
    decimal TotalAmount,
    decimal VatAmount,
    decimal ServiceChargeAmount,
    decimal ServiceChargeVatPercent,
    IReadOnlyList<BillingDocumentSourceLine> Lines);

public sealed record BillingDocumentSourceLine(
    string ItemCode,
    string ItemName,
    string UomCode,
    string UomName,
    decimal Quantity,
    decimal UnitPrice,
    decimal ChoicePricePerUnit,
    decimal LineSubtotal,
    decimal DiscountAmount,
    decimal LineDiscountPercent,
    decimal TicketDiscountPercent,
    decimal VatPercent,
    decimal VatItemAmount,
    decimal ServiceChargeAmount,
    decimal ServiceChargeVatPercent,
    decimal VatScAmount,
    decimal VatAmount,
    int DisplayOrder);

public sealed record BillingDocumentLine(
    bool IsServiceCharge,
    string ItemCode,
    string ItemName,
    string UomCode,
    string UomName,
    decimal Quantity,
    decimal UnitPrice,
    decimal TotalGoods,
    decimal DiscountAmount,
    decimal LineDiscountPercent,
    decimal TicketDiscountPercent,
    decimal VatPercent,
    decimal AmountWithoutVat,
    decimal VatAmount,
    decimal TotalAmount,
    int DisplayOrder);

public sealed record BillingDocument(
    decimal AmountWithoutVat,
    decimal VatAmount,
    decimal TotalAmount,
    IReadOnlyList<BillingDocumentLine> Lines);
