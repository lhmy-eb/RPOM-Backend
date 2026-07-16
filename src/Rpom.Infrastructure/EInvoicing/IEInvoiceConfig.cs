namespace Rpom.Infrastructure.EInvoicing;

public interface IEInvoiceConfig
{
    Task<bool> IsEnabledAsync(CancellationToken ct);
    Task<string> BaseUrlAsync(CancellationToken ct);
    Task<string> UsernameAsync(CancellationToken ct);
    Task<string> PasswordAsync(CancellationToken ct);
    Task<string> MaDvcsAsync(CancellationToken ct);
    Task<string> SeriesAsync(CancellationToken ct);
    Task<string> PaymentMethodAsync(CancellationToken ct);
    Task<int> PublishDelayMinutesAsync(CancellationToken ct);
    Task<int> MaxRetryAsync(CancellationToken ct);
    Task<string> TaxLookupUrlAsync(CancellationToken ct);
    Task<string> TaxLookupApiKeyAsync(CancellationToken ct);
}
