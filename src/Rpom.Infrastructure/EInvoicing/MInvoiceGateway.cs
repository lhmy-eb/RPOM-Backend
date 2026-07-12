using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Rpom.Application.Abstraction.EInvoicing;
using Rpom.Application.EInvoicing;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Infrastructure.EInvoicing;

internal sealed class MInvoiceGateway(
    HttpClient http,
    IEInvoiceConfig config,
    ILogger<MInvoiceGateway> logger) : IEInvoiceGateway
{
    private async Task<string> LoginAsync(CancellationToken ct)
    {
        string baseUrl = await config.BaseUrlAsync(ct);
        // F2's working integration sends "madvcs" (no underscore); the wiki documents "ma_dvcs".
        // Send both keys so login carries the đơn-vị-cơ-sở regardless of which one MInvoice reads.
        string maDvcs = await config.MaDvcsAsync(ct);
        var body = new
        {
            username = await config.UsernameAsync(ct),
            password = await config.PasswordAsync(ct),
            ma_dvcs = maDvcs,
            madvcs = maDvcs,
        };
        using var resp = await http.PostAsJsonAsync($"{baseUrl}/api/Account/Login", body, ct);
        var json = await resp.Content.ReadFromJsonAsync<JsonNode>(cancellationToken: ct);
        string? token = json?["token"]?.GetValue<string>();
        if (string.IsNullOrEmpty(token))
            throw new InvalidOperationException($"MInvoice login failed: {json?["message"]}");
        return token;
    }

    public async Task<EInvoicePublishResult> PublishAsync(EInvoicePublishRequest r, CancellationToken ct)
    {
        try
        {
            string baseUrl = await config.BaseUrlAsync(ct);
            string token = await LoginAsync(ct);
            JsonObject payload = BuildSavePayload(r);
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/InvoiceApi78/SaveSign")
            { Content = new StringContent(payload.ToJsonString(), System.Text.Encoding.UTF8, "application/json") };
            req.Headers.TryAddWithoutValidation("Authorization", $"Bear {token}");
            using var resp = await http.SendAsync(req, ct);
            var json = await resp.Content.ReadFromJsonAsync<JsonNode>(cancellationToken: ct);
            string code = json?["code"]?.GetValue<string>() ?? "99";
            if (code == "88") return await GetStatusAsync(r.Series, 0, r.KeyApi, ct);
            if (code != "00") return Fail(code, json?["message"]?.GetValue<string>());
            return ParseData(json!["data"]);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "MInvoice publish error for key_api={Key}", r.KeyApi);
            return Fail("EXC", ex.Message);
        }
    }

    public async Task<EInvoicePublishResult> GetStatusAsync(string series, int number, string keyApi, CancellationToken ct)
    {
        try
        {
            string baseUrl = await config.BaseUrlAsync(ct);
            string token = await LoginAsync(ct);
            string url = number > 0
                ? $"{baseUrl}/api/InvoiceApi78/GetInfoInvoice?seri={Uri.EscapeDataString(series)}&number={number}"
                : $"{baseUrl}/api/InvoiceApi78/GetInfoInvoice?keyApi={Uri.EscapeDataString(keyApi)}";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("Authorization", $"Bear {token}");
            using var resp = await http.SendAsync(req, ct);
            var json = await resp.Content.ReadFromJsonAsync<JsonNode>(cancellationToken: ct);
            if ((json?["code"]?.GetValue<string>() ?? "99") != "00")
                return Fail(json?["code"]?.GetValue<string>(), json?["message"]?.GetValue<string>());
            return ParseData(json!["data"]);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "MInvoice GetInfo error key_api={Key}", keyApi);
            return Fail("EXC", ex.Message);
        }
    }

    public async Task<Result> CancelAsync(string invoiceGuid, CancellationToken ct)
    {
        try
        {
            string baseUrl = await config.BaseUrlAsync(ct);
            string token = await LoginAsync(ct);
            var body = new { id = invoiceGuid };
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/InvoiceApi78/HuyHoaDon")
            { Content = JsonContent.Create(body) };
            req.Headers.TryAddWithoutValidation("Authorization", $"Bear {token}");
            using var resp = await http.SendAsync(req, ct);
            var json = await resp.Content.ReadFromJsonAsync<JsonNode>(cancellationToken: ct);
            return (json?["code"]?.GetValue<string>() ?? "99") == "00"
                ? Result.Success()
                : Result.Failure(EInvoiceErrors.CancelNotAllowed);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "MInvoice cancel error guid={Guid}", invoiceGuid);
            return Result.Failure(EInvoiceErrors.PublishFailed);
        }
    }

    public async Task<Result<byte[]>> GetPdfAsync(string invoiceGuid, string keyApi, CancellationToken ct)
    {
        try
        {
            string baseUrl = await config.BaseUrlAsync(ct);
            string token = await LoginAsync(ct);
            using var req = new HttpRequestMessage(HttpMethod.Get,
                $"{baseUrl}/api/InvoiceApi78/PrintInvoice?id={Uri.EscapeDataString(invoiceGuid)}");
            req.Headers.TryAddWithoutValidation("Authorization", $"Bear {token}");
            using var resp = await http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return Result.Failure<byte[]>(EInvoiceErrors.PublishFailed);
            return Result.Success(await resp.Content.ReadAsByteArrayAsync(ct));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "MInvoice pdf error guid={Guid}", invoiceGuid);
            return Result.Failure<byte[]>(EInvoiceErrors.PublishFailed);
        }
    }

    private static JsonObject BuildSavePayload(EInvoicePublishRequest r)
    {
        var details = new JsonArray();
        foreach (var l in r.Lines)
        {
            details.Add(new JsonObject
            {
                ["tchat"] = 1,
                ["stt_rec0"] = l.Ordinal,
                ["inv_itemCode"] = l.ItemCode,
                ["inv_itemName"] = l.ItemName,
                ["inv_unitCode"] = l.UnitName,
                ["inv_quantity"] = l.Quantity,
                ["inv_unitPrice"] = l.UnitPrice,
                ["inv_discountPercentage"] = 0,
                ["inv_discountAmount"] = l.DiscountAmount,
                ["inv_TotalAmountWithoutVat"] = l.AmountWithoutVat,
                ["ma_thue"] = l.TaxRateCode,
                ["inv_vatAmount"] = l.VatAmount,
                ["inv_TotalAmount"] = l.TotalAmount,
            });
        }
        var header = new JsonObject
        {
            ["inv_invoiceSeries"] = r.Series,
            ["inv_invoiceIssuedDate"] = r.IssuedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["inv_currencyCode"] = "VND",
            ["inv_exchangeRate"] = 1,
            ["inv_paymentMethodName"] = r.PaymentMethodName,
            ["inv_buyerDisplayName"] = r.BuyerDisplayName,
            ["inv_buyerLegalName"] = r.BuyerLegalName,
            ["inv_buyerTaxCode"] = r.BuyerTaxCode,
            ["inv_buyerAddressLine"] = r.BuyerAddress,
            ["inv_buyerEmail"] = r.BuyerEmail,
            ["buyerTel"] = r.BuyerPhone,
            ["buyerIdentityCard"] = r.BuyerCccd,
            ["inv_discountAmount"] = r.DiscountAmount,
            ["inv_TotalAmountWithoutVat"] = r.AmountWithoutVat,
            ["inv_vatAmount"] = r.VatAmount,
            ["inv_TotalAmount"] = r.TotalAmount,
            ["key_api"] = r.KeyApi,
            ["details"] = new JsonArray(new JsonObject { ["data"] = details }),
        };
        return new JsonObject { ["editmode"] = 1, ["data"] = new JsonArray(header) };
    }

    private static EInvoicePublishResult ParseData(JsonNode? data)
    {
        if (data is null) return Fail("NODATA", "Empty MInvoice data");
        int trangThai = data["trang_thai"]?.GetValue<int>() ?? data["tthdon"]?.GetValue<int>() ?? 0;
        int isTthdon = ParseInt(data["is_tthdon"]) ?? data["trang_thai_hd"]?.GetValue<int>() ?? 0;
        string mapped = MInvoiceStatusMapper.Map(trangThai, isTthdon);
        return new EInvoicePublishResult(
            Ok: mapped == EInvoiceStatus.Published,
            MappedStatus: mapped,
            Mcqt: data["macqt"]?.GetValue<string>(),
            LookupCode: data["sobaomat"]?.GetValue<string>(),
            InvoiceGuid: data["hoadon68_id"]?.GetValue<string>() ?? data["id"]?.GetValue<string>(),
            InvoiceNumber: ParseInt(data["shdon"]),
            ErrorCode: null, ErrorMessage: null);
    }

    private static int? ParseInt(JsonNode? n) =>
        n is null ? null : int.TryParse(n.ToString(), out int v) ? v : null;

    private static EInvoicePublishResult Fail(string? code, string? msg) =>
        new(false, EInvoiceStatus.Failed, null, null, null, null, code, msg);
}
