using FluentAssertions;
using Rpom.Application.EInvoicing;
using Xunit;

namespace Rpom.Application.Tests.EInvoicing;

/// <summary>
///     Ngày lập hóa đơn — hai quy tắc, cả hai đều nằm ở <see cref="EInvoicePayloadBuilder.ResolveIssueDate"/>.
///     Ngày phải là ngày GIỜ VIỆT NAM của lần bán, và phải đẩy tới hôm nay khi bill đã qua đêm.
/// </summary>
public class EInvoiceIssueDateTests
{
    private static DateTime Utc(int y, int m, int d, int hh, int mm) => new(y, m, d, hh, mm, 0, DateTimeKind.Utc);

    [Fact]
    public void Sale_date_is_the_Vietnamese_calendar_date_not_the_UTC_one()
    {
        // Đóng bill 01:30 sáng 30/08 giờ VN = 18:30 UTC ngày 29/08. Đọc thẳng ngày UTC ra là ghi
        // nhầm hóa đơn sang ngày 29 — sai suốt khung 00:00–07:00 mỗi đêm, giờ nhà hàng vẫn bán.
        DateOnly issued = EInvoicePayloadBuilder.ResolveIssueDate(
            closedAtUtc: Utc(2026, 8, 29, 18, 30),
            nowUtc: Utc(2026, 8, 29, 18, 35));

        issued.Should().Be(new DateOnly(2026, 8, 30));
    }

    [Fact]
    public void Same_business_day_keeps_the_sale_date()
    {
        DateOnly issued = EInvoicePayloadBuilder.ResolveIssueDate(
            closedAtUtc: Utc(2026, 8, 29, 5, 0),   // 12:00 trưa 29/08 VN
            nowUtc: Utc(2026, 8, 29, 5, 10));

        issued.Should().Be(new DateOnly(2026, 8, 29));
    }

    [Fact]
    public void A_bill_stuck_overnight_is_issued_with_todays_date()
    {
        // Số hóa đơn trong một ký hiệu chạy theo thời gian: hóa đơn hôm nay đã cấp số thì không phát
        // hành ngược về hôm qua được nữa. Giữ ngày cũ = bill kẹt vĩnh viễn.
        DateOnly issued = EInvoicePayloadBuilder.ResolveIssueDate(
            closedAtUtc: Utc(2026, 8, 29, 12, 0),  // 19:00 ngày 29/08 VN
            nowUtc: Utc(2026, 8, 30, 3, 0));       // 10:00 ngày 30/08 VN

        issued.Should().Be(new DateOnly(2026, 8, 30));
    }

    [Fact]
    public void The_date_never_moves_backwards_before_the_sale()
    {
        // Lùi ngày chứng từ thuế không bao giờ hợp lệ. Kể cả khi đồng hồ lệch, hàm chỉ đi tới.
        DateOnly issued = EInvoicePayloadBuilder.ResolveIssueDate(
            closedAtUtc: Utc(2026, 8, 30, 3, 0),   // bán 10:00 ngày 30/08 VN
            nowUtc: Utc(2026, 8, 29, 3, 0));       // "hôm nay" lại là 29/08

        issued.Should().Be(new DateOnly(2026, 8, 30));
    }
}
