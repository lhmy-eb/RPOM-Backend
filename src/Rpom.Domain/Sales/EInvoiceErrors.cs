using Rpom.Domain.Common;

namespace Rpom.Domain.Sales;

public static class EInvoiceErrors
{
    public static readonly Error NotFound = Error.NotFound(
        "EInvoice.NotFound",
        "Không tìm thấy yêu cầu hoá đơn điện tử cho phiếu này.");

    public static readonly Error NotConfigured = Error.Failure(
        "EInvoice.NotConfigured",
        "Tích hợp hoá đơn điện tử chưa được cấu hình hoặc đang tắt.");

    public static readonly Error AlreadyPublished = Error.Conflict(
        "EInvoice.AlreadyPublished",
        "Hoá đơn đã được phát hành — không thể thay đổi thông tin người mua.");

    public static readonly Error BuyerNotEditable = Error.Conflict(
        "EInvoice.BuyerNotEditable",
        "Chỉ có thể sửa thông tin người mua khi trạng thái đang PENDING hoặc FAILED.");

    public static readonly Error PublishFailed = Error.Failure(
        "EInvoice.PublishFailed",
        "MInvoice từ chối phát hành hoá đơn.");

    public static readonly Error CancelNotAllowed = Error.Conflict(
        "EInvoice.CancelNotAllowed",
        "Chỉ có thể huỷ hoá đơn đang ở trạng thái PENDING hoặc PUBLISHED.");

    public static readonly Error LookupUnavailable = Error.Failure(
        "EInvoice.LookupUnavailable",
        "Dịch vụ tra cứu mã số thuế hiện không khả dụng.");

    public static readonly Error LookupFailed = Error.NotFound(
        "EInvoice.LookupFailed",
        "Không tìm thấy thông tin người nộp thuế với mã số thuế này.");

    public static readonly Error NotPublished = Error.Conflict(
        "EInvoice.NotPublished",
        "Hóa đơn chưa được phát hành — chưa có bản PDF để xem.");
}
