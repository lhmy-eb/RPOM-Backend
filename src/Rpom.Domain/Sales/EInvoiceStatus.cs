namespace Rpom.Domain.Sales;

/// <summary>Lifecycle of a VAT e-invoice request. Stored as varchar(20).</summary>
public static class EInvoiceStatus
{
    public const string Pending = "PENDING";        // created at close; editable
    public const string Publishing = "PUBLISHING";  // worker/manual sent to MInvoice
    public const string Published = "PUBLISHED";     // trang_thai=4, has MCQT; locked
    public const string Failed = "FAILED";           // trang_thai=5 / error; retryable
    public const string Cancelled = "CANCELLED";     // voided

    public static readonly IReadOnlyList<string> All =
        new[] { Pending, Publishing, Published, Failed, Cancelled };
}
