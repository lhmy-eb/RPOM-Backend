using Rpom.Domain.Sales;

namespace Rpom.Application.EInvoicing;

/// <summary>Maps MInvoice response codes to EInvoiceStatus.
/// trang_thai: 0 chờ duyệt·1 chờ ký·2 đã ký·3 đã gửi·4 thành công·5 lỗi·6 đang ký.
/// is_tthdon: 0 gốc·1 hủy·2 điều chỉnh·3 thay thế.</summary>
public static class MInvoiceStatusMapper
{
    /// <param name="hasTaxAuthorityCode">Whether the response carries a MCQT (mã cơ quan thuế).
    /// For a máy-tính-tiền invoice the MCQT is the tax authority's grant, so once it is present the
    /// invoice is legally issued even if trang_thai has not yet advanced to 4 (Thành công) — verified
    /// live: SaveSign returns trang_thai=2 (Đã ký) WITH a valid MCQT.</param>
    public static string Map(int trangThai, int isTthdon, bool hasTaxAuthorityCode = false)
    {
        if (isTthdon == 1) return EInvoiceStatus.Cancelled;
        if (trangThai == 5) return EInvoiceStatus.Failed;
        if (trangThai == 4 || hasTaxAuthorityCode) return EInvoiceStatus.Published;
        return EInvoiceStatus.Publishing; // 0,1,2,3,6 with no MCQT yet
    }
}
