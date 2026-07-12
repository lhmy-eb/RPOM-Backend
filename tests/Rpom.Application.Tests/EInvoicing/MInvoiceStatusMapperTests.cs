using FluentAssertions;
using Rpom.Application.EInvoicing;
using Rpom.Domain.Sales;
using Xunit;

namespace Rpom.Application.Tests.EInvoicing;

public class MInvoiceStatusMapperTests
{
    [Theory]
    [InlineData(4, 0, EInvoiceStatus.Published)]
    [InlineData(5, 0, EInvoiceStatus.Failed)]
    [InlineData(0, 0, EInvoiceStatus.Publishing)]
    [InlineData(1, 0, EInvoiceStatus.Publishing)]
    [InlineData(2, 0, EInvoiceStatus.Publishing)]
    [InlineData(3, 0, EInvoiceStatus.Publishing)]
    [InlineData(6, 0, EInvoiceStatus.Publishing)]
    public void Maps_trang_thai_to_status(int trangThai, int isTthdon, string expected)
    {
        MInvoiceStatusMapper.Map(trangThai, isTthdon).Should().Be(expected);
    }

    [Fact]
    public void Cancelled_invoice_type_wins()
    {
        MInvoiceStatusMapper.Map(trangThai: 4, isTthdon: 1).Should().Be(EInvoiceStatus.Cancelled);
    }
}
