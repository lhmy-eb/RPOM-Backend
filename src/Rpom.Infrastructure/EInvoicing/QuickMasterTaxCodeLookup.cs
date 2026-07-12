using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Rpom.Application.Abstraction.EInvoicing;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Infrastructure.EInvoicing;

internal sealed class QuickMasterTaxCodeLookup(
    HttpClient http,
    IEInvoiceConfig config,
    ILogger<QuickMasterTaxCodeLookup> logger) : ITaxCodeLookup
{
    public async Task<Result<TaxpayerInfo>> LookupAsync(string taxCode, CancellationToken ct)
    {
        string url = await config.TaxLookupUrlAsync(ct);
        if (string.IsNullOrWhiteSpace(url))
            return Result.Failure<TaxpayerInfo>(EInvoiceErrors.LookupUnavailable);

        try
        {
            string full = $"{url}?tax={Uri.EscapeDataString(taxCode)}";
            using var req = new HttpRequestMessage(HttpMethod.Get, full);
            string key = await config.TaxLookupApiKeyAsync(ct);
            if (!string.IsNullOrWhiteSpace(key))
                req.Headers.TryAddWithoutValidation("Authorization", key);

            using var resp = await http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
                return Result.Failure<TaxpayerInfo>(EInvoiceErrors.LookupUnavailable);

            var json = await resp.Content.ReadFromJsonAsync<JsonNode>(cancellationToken: ct);
            string? name = json?["ten_cty"]?.GetValue<string>();
            string? addr = json?["dia_chi"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(name))
                return Result.Failure<TaxpayerInfo>(EInvoiceErrors.LookupFailed);

            return Result.Success(new TaxpayerInfo(taxCode, name!, addr ?? ""));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Tax lookup error tax={Tax}", taxCode);
            return Result.Failure<TaxpayerInfo>(EInvoiceErrors.LookupUnavailable);
        }
    }
}
