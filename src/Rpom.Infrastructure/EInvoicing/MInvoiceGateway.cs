using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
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
        JsonElement root = await ReadAsync(resp, ct);
        string? token = GetStr(root, "token");
        if (string.IsNullOrEmpty(token))
            throw new InvalidOperationException($"MInvoice login failed: {GetStr(root, "message")}");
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
            JsonElement root = await ReadAsync(resp, ct);
            string code = GetStr(root, "code") ?? "99";
            if (code == "88") return await GetStatusAsync(r.Series, 0, r.KeyApi, ct); // duplicate key_api → reconcile
            if (code != "00") return Fail(code, GetStr(root, "message"));
            return ParseData(GetData(root));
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
            JsonElement root = await ReadAsync(resp, ct);
            if ((GetStr(root, "code") ?? "99") != "00")
                return Fail(GetStr(root, "code"), GetStr(root, "message"));
            return ParseData(GetData(root));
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
            JsonElement root = await ReadAsync(resp, ct);
            return (GetStr(root, "code") ?? "99") == "00"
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

    /// <summary>Reads the HTTP body via JsonDocument, which — unlike JsonNode/JsonObject — TOLERATES
    /// duplicate property names (MInvoice responses contain e.g. "ngayDi" twice). Returns a cloned
    /// root element so it stays valid after the JsonDocument is disposed.</summary>
    private static async Task<JsonElement> ReadAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        string body = await resp.Content.ReadAsStringAsync(ct);
        if (string.IsNullOrWhiteSpace(body)) return default;
        using JsonDocument doc = JsonDocument.Parse(body);
        return doc.RootElement.Clone();
    }

    /// <summary>MInvoice wraps the invoice payload as `data` (object). SaveSign/GetInfo return it there.</summary>
    private static JsonElement GetData(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var d) ? d : default;

    private static EInvoicePublishResult ParseData(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object) return Fail("NODATA", "Empty MInvoice data");
        int trangThai = GetInt(data, "trang_thai") ?? GetInt(data, "tthdon") ?? 0;
        int isTthdon = GetInt(data, "is_tthdon") ?? GetInt(data, "trang_thai_hd") ?? 0;
        string? macqt = GetStr(data, "macqt");
        string mapped = MInvoiceStatusMapper.Map(trangThai, isTthdon, !string.IsNullOrWhiteSpace(macqt));
        return new EInvoicePublishResult(
            Ok: mapped == EInvoiceStatus.Published,
            MappedStatus: mapped,
            Mcqt: macqt,
            LookupCode: GetStr(data, "sobaomat"),
            InvoiceGuid: GetStr(data, "hoadon68_id") ?? GetStr(data, "id"),
            InvoiceNumber: GetInt(data, "shdon"),
            ErrorCode: null, ErrorMessage: null);
    }

    private static string? GetStr(JsonElement e, string prop)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(prop, out var v)) return null;
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number => v.ToString(),
            _ => null,
        };
    }

    private static int? GetInt(JsonElement e, string prop)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(prop, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n)) return n;
        if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out int s)) return s;
        return null;
    }

    private static EInvoicePublishResult Fail(string? code, string? msg) =>
        new(false, EInvoiceStatus.Failed, null, null, null, null, code, msg);
}
