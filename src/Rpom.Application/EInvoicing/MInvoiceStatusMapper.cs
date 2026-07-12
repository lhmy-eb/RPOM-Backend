using Rpom.Domain.Sales;

namespace Rpom.Application.EInvoicing;

/// <summary>Maps MInvoice response codes to EInvoiceStatus.
/// trang_thai: 0 chờ duyệt·1 chờ ký·2 đã ký·3 đã gửi·4 thành công·5 lỗi·6 đang ký.
/// is_tthdon: 0 gốc·1 hủy·2 điều chỉnh·3 thay thế.</summary>
public static class MInvoiceStatusMapper
{
    public static string Map(int trangThai, int isTthdon)
    {
        if (isTthdon == 1) return EInvoiceStatus.Cancelled;
        return trangThai switch
        {
            4 => EInvoiceStatus.Published,
            5 => EInvoiceStatus.Failed,
            _ => EInvoiceStatus.Publishing,
        };
    }
}
