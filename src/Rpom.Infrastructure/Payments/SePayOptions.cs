namespace Rpom.Infrastructure.Payments;

/// <summary>
///     WebhookSecret, AccountNumber and AccountName are supplied per environment via
///     <c>SePay__*</c> env vars and stay empty in appsettings.json — the secret is the only
///     thing stopping a stranger from POSTing a forged "paid" webhook to the public
///     <c>api/webhooks/sepay</c>, and the account is a real person's bank details.
///     The remaining fields are the same everywhere and are committed.
/// </summary>
public sealed class SePayOptions
{
    public const string SectionName = "SePay";

    /// <summary>
    ///     Shared HMAC key — must match the value configured in the SePay dashboard, so it
    ///     cannot just be regenerated on this side. Empty means every webhook is rejected
    ///     (see <c>SePayQrPaymentGateway.VerifyWebhookSignature</c>): fails closed, not open.
    /// </summary>
    public string WebhookSecret { get; set; } = string.Empty;

    public string AccountNumber { get; set; } = string.Empty;

    public string BankCode { get; set; } = string.Empty;

    public string AccountName { get; set; } = string.Empty;

    //Prefix for the payment reference code embedded in the memo
    public string ReferencePrefix { get; set; } = "RPOM";

    public string QrImageBaseUrl { get; set; } = "https://qr.sepay.vn/img";
}
