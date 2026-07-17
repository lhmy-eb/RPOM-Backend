using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Configuration;

namespace Rpom.Infrastructure.EInvoicing;

internal sealed class EInvoiceConfig(IConfigValueService cfg) : IEInvoiceConfig
{
    public Task<bool> IsEnabledAsync(CancellationToken ct) => cfg.GetBoolAsync(ConfigCodes.EInvoiceEnabled, false, ct);
    public Task<string> BaseUrlAsync(CancellationToken ct) => cfg.GetStringAsync(ConfigCodes.EInvoiceMInvoiceBaseUrl, "", ct);
    public Task<string> UsernameAsync(CancellationToken ct) => cfg.GetStringAsync(ConfigCodes.EInvoiceUsername, "", ct);
    public Task<string> PasswordAsync(CancellationToken ct) => cfg.GetStringAsync(ConfigCodes.EInvoicePassword, "", ct);
    public Task<string> MaDvcsAsync(CancellationToken ct) => cfg.GetStringAsync(ConfigCodes.EInvoiceMaDvcs, "VP", ct);
    public Task<string> SeriesAsync(CancellationToken ct) => cfg.GetStringAsync(ConfigCodes.EInvoiceSeries, "", ct);
    public Task<string> PaymentMethodAsync(CancellationToken ct) => cfg.GetStringAsync(ConfigCodes.EInvoicePaymentMethodName, "TM/CK", ct);
    public Task<int> PublishDelayMinutesAsync(CancellationToken ct) => cfg.GetIntAsync(ConfigCodes.EInvoicePublishDelayMinutes, 5, ct);
    public Task<int> MaxRetryAsync(CancellationToken ct) => cfg.GetIntAsync(ConfigCodes.EInvoiceMaxRetry, 5, ct);
    public Task<string> TaxLookupUrlAsync(CancellationToken ct) => cfg.GetStringAsync(ConfigCodes.EInvoiceTaxLookupQuickMasterUrl, "", ct);
    public Task<string> TaxLookupApiKeyAsync(CancellationToken ct) => cfg.GetStringAsync(ConfigCodes.EInvoiceTaxLookupApiKey, "", ct);
}
