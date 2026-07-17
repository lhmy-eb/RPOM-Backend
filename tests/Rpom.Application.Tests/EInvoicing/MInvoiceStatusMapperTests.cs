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

    [Fact]
    public void Has_tax_authority_code_is_published_even_when_only_signed()
    {
        // Verified live: SaveSign for a máy-tính-tiền invoice returns trang_thai=2 (Đã ký) WITH a
        // valid MCQT — that MCQT is the tax authority's grant, so the invoice is issued.
        MInvoiceStatusMapper.Map(trangThai: 2, isTthdon: 0, hasTaxAuthorityCode: true)
            .Should().Be(EInvoiceStatus.Published);
    }

    [Fact]
    public void Signed_without_tax_authority_code_is_still_publishing()
    {
        MInvoiceStatusMapper.Map(trangThai: 2, isTthdon: 0, hasTaxAuthorityCode: false)
            .Should().Be(EInvoiceStatus.Publishing);
    }

    [Fact]
    public void Cancelled_wins_even_with_tax_authority_code()
    {
        MInvoiceStatusMapper.Map(trangThai: 2, isTthdon: 1, hasTaxAuthorityCode: true)
            .Should().Be(EInvoiceStatus.Cancelled);
    }
}
