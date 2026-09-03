using System.Globalization;
using Rpom.Application.Abstraction.EInvoicing;
using Rpom.Application.Billing.DocumentProjection;
using Rpom.Application.Common;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.EInvoicing;

/// <summary>Pure mapping: EInvoice + immutable TicketInvoice snapshot → neutral publish request.
/// Buyer classification: has tax code ⇒ COMPANY (legal name + tax code + address),
/// else INDIVIDUAL (display name only).</summary>
public static class EInvoicePayloadBuilder
{
    /// <param name="issueDate">
    ///     Ngày lập hóa đơn, tính sẵn bởi caller — xem <see cref="ResolveIssueDate"/>.
    /// </param>
    public static Result<EInvoicePublishRequest> Build(
        EInvoice einvoice,
        TicketInvoice snapshot,
        IReadOnlyList<TicketInvoiceLine> lines,
        string series,
        string paymentMethod,
        DateOnly issueDate)
    {
        bool isCompany = einvoice.BuyerType == EInvoiceBuyerType.Company;

        Result<BillingDocument> projected = BillingDocumentProjector.Project(
            BillingDocumentSourceFactory.FromInvoice(snapshot, lines));
        if (projected.IsFailure)
        {
            return Result.Failure<EInvoicePublishRequest>(projected.Error);
        }

        var mappedLines = projected.Value.Lines
            .Select((line, i) => new EInvoiceLineData(
                Ordinal: i + 1,
                ItemCode: line.ItemCode,
                ItemName: line.ItemName,
                UnitName: line.UomName,
                Quantity: line.Quantity,
                UnitPrice: line.UnitPrice,
                DiscountAmount: line.DiscountAmount,
                AmountWithoutVat: line.AmountWithoutVat,
                TaxRateCode: MapTaxRate(line.VatPercent),
                VatAmount: line.VatAmount,
                TotalAmount: line.TotalAmount))
            .ToList();

        return Result.Success(new EInvoicePublishRequest(
            Series: series,
            IssuedDate: issueDate,
            PaymentMethodName: paymentMethod,
            BuyerType: einvoice.BuyerType,
            BuyerDisplayName: isCompany ? null : einvoice.CustomerName,
            BuyerLegalName: isCompany ? einvoice.CustomerName : null,
            BuyerTaxCode: isCompany ? einvoice.TaxCode : null,
            BuyerAddress: isCompany ? einvoice.Address : null,
            BuyerEmail: einvoice.Email,
            BuyerPhone: einvoice.PhoneNumber,
            BuyerCccd: einvoice.Cccd,
            AmountWithoutVat: projected.Value.AmountWithoutVat,
            VatAmount: projected.Value.VatAmount,
            TotalAmount: projected.Value.TotalAmount,
            // The provider header must describe the transmitted whole-VND rows. The immutable
            // snapshot keeps the original 2-decimal discount, while projection may round/balance
            // its displayed discounts by one VND to preserve the authoritative invoice total.
            DiscountAmount: projected.Value.Lines.Sum(line => line.DiscountAmount),
            // The persisted per-request GUID, never the ticket id — see EInvoice.KeyApi.
            KeyApi: einvoice.KeyApi,
            Lines: mappedLines));
    }

    /// <summary>
    ///     Ngày lập hóa đơn: ngày bán, hoặc hôm nay nếu bill đã qua đêm mà chưa phát hành được.
    ///
    ///     <para>
    ///     Cả hai vế đều là ngày GIỜ VIỆT NAM, không phải ngày UTC. Bill đóng lúc 01:30 sáng có
    ///     <c>ClosedAt</c> rơi vào ngày UTC HÔM TRƯỚC (Việt Nam là UTC+7), nên đọc thẳng ngày UTC ra
    ///     là đóng dấu sai ngày lên chứng từ thuế suốt khung 00:00–07:00 mỗi đêm.
    ///     </para>
    ///
    ///     <para>
    ///     Đẩy lên hôm nay khi bill cũ hơn: số hóa đơn trong một ký hiệu chạy theo thời gian, nên khi
    ///     hóa đơn của hôm nay đã cấp số thì không phát hành ngược về ngày hôm qua được nữa — một bill
    ///     kẹt qua đêm (VAN lỗi, retry sang hôm sau) sẽ mắc kẹt vĩnh viễn nếu cứ giữ ngày cũ. Đẩy tới
    ///     cũng là giá trị ĐÚNG chứ không phải lách: đó là ngày lập thật, nghiệp vụ gọi là chậm lập
    ///     hóa đơn. Chiều ngược lại — lùi ngày về trước ngày bán — thì không bao giờ hợp lệ, nên hàm
    ///     này chỉ đi tới, không đi lui.
    ///     </para>
    /// </summary>
    public static DateOnly ResolveIssueDate(DateTime closedAtUtc, DateTime nowUtc)
    {
        DateOnly saleDate = VietnamTime.DateOf(closedAtUtc);
        DateOnly today = VietnamTime.DateOf(nowUtc);
        return today > saleDate ? today : saleDate;
    }

    private static string MapTaxRate(decimal vatPercent) =>
        ((int)Math.Round(vatPercent, MidpointRounding.AwayFromZero))
            .ToString(CultureInfo.InvariantCulture);
}
