using Rpom.Domain.Common;

namespace Rpom.Application.Abstraction.EInvoicing;

/// <summary>Talks to the MInvoice VAN. All calls are provider-specific but expressed
/// through neutral request/result records so the rest of the app never sees MInvoice JSON.</summary>
public interface IEInvoiceGateway
{
    Task<EInvoicePublishResult> PublishAsync(EInvoicePublishRequest request, CancellationToken ct);

    /// <summary>Reconcile: query current MInvoice state for an already-submitted invoice.</summary>
    Task<EInvoicePublishResult> GetStatusAsync(string series, int number, string keyApi, CancellationToken ct);

    Task<Result> CancelAsync(string invoiceGuid, CancellationToken ct);

    Task<Result<byte[]>> GetPdfAsync(string invoiceGuid, string keyApi, CancellationToken ct);
}

/// <summary>Neutral publish request built from a ticket snapshot.</summary>
public sealed record EInvoicePublishRequest(
    string Series,
    DateOnly IssuedDate,
    string PaymentMethodName,
    string BuyerType,
    string? BuyerDisplayName,
    string? BuyerLegalName,
    string? BuyerTaxCode,
    string? BuyerAddress,
    string? BuyerEmail,
    string? BuyerPhone,
    string? BuyerCccd,
    decimal AmountWithoutVat,
    decimal VatAmount,
    decimal TotalAmount,
    decimal DiscountAmount,
    string KeyApi,
    IReadOnlyList<EInvoiceLineData> Lines);

public sealed record EInvoiceLineData(
    int Ordinal,
    string ItemCode,
    string ItemName,
    string UnitName,
    decimal Quantity,
    decimal UnitPrice,
    decimal DiscountAmount,
    decimal AmountWithoutVat,
    string TaxRateCode,
    decimal VatAmount,
    decimal TotalAmount);

/// <summary>Outcome of publish or status query, already normalized.</summary>
public sealed record EInvoicePublishResult(
    bool Ok,
    string MappedStatus,
    string? Mcqt,
    string? LookupCode,
    string? InvoiceGuid,
    int? InvoiceNumber,
    string? ErrorCode,
    string? ErrorMessage);
