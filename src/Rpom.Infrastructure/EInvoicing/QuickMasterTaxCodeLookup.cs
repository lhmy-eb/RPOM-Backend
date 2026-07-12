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
            // QuickMasterAPI: GET {url}?TaxCode={mst}&langId=1  (endpoint v1/Utility/TaxCode_Search,
            // AllowAnonymous — no auth). Param name is "TaxCode" (not "tax").
            string full = $"{url}?TaxCode={Uri.EscapeDataString(taxCode)}&langId=1";
            using var req = new HttpRequestMessage(HttpMethod.Get, full);
            string key = await config.TaxLookupApiKeyAsync(ct);
            if (!string.IsNullOrWhiteSpace(key))
                req.Headers.TryAddWithoutValidation("Authorization", key);

            using var resp = await http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
                return Result.Failure<TaxpayerInfo>(EInvoiceErrors.LookupUnavailable);

            JsonNode? json = await resp.Content.ReadFromJsonAsync<JsonNode>(cancellationToken: ct);

            // QuickMasterAPI wraps the upstream response as result.Data.{ten_cty,dia_chi}.
            // Fall back to top-level in case the URL points straight at the upstream service.
            JsonNode? data = json?["result"]?["Data"] ?? json;
            string? name = data?["ten_cty"]?.GetValue<string>();
            string? addr = data?["dia_chi"]?.GetValue<string>();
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
