using Rpom.Domain.Common;

namespace Rpom.Domain.Sales;

public static class OrderItemErrors
{
    public static readonly Error NotFound = Error.NotFound(
        "OrderItem.NotFound",
        "Món trong lượt gửi bếp không tồn tại.");

    public static readonly Error NotPending = Error.Conflict(
        "OrderItem.NotPending",
        "Chỉ được thao tác với món đang ở trạng thái PENDING.");

    public static readonly Error NotProcessing = Error.Conflict(
        "OrderItem.NotProcessing",
        "Chỉ được thao tác với món đang ở trạng thái PROCESSING.");

    public static readonly Error NotReady = Error.Conflict(
        "OrderItem.NotReady",
        "Chỉ được thao tác với món đang ở trạng thái READY.");

    public static readonly Error WrongTicket = Error.BadRequest(
        "OrderItem.WrongTicket",
        "Một hoặc nhiều món không thuộc phiếu này.");

    public static readonly Error InvalidCancellationReason = Error.BadRequest(
        "OrderItem.InvalidCancellationReason",
        "Lý do huỷ món không hợp lệ hoặc đã ngừng sử dụng.");

    public static readonly Error NotActive = Error.Conflict(
        "OrderItem.NotActive",
        "Chỉ được thao tác với món đang chạy (PENDING/PROCESSING/READY).");

    public static readonly Error NotRushable = Error.Conflict(
        "OrderItem.NotRushable",
        "Chỉ hối được món chưa nấu xong (PENDING/PROCESSING).");

    public static readonly Error NotLate = Error.Conflict(
        "OrderItem.NotLate",
        "Chỉ được hối những món đang trễ.");

    public static readonly Error WrongStation = Error.Conflict(
        "OrderItem.WrongStation",
        "Một hoặc nhiều món không thuộc khu bếp của bạn.");

    public static readonly Error NotRefundable = Error.Conflict(
        "OrderItem.NotRefundable",
        "Chỉ có thể trả món đã hoàn thành (DONE). Món chưa xong hãy dùng Huỷ hoặc chờ bếp hoàn tất.");

    public static readonly Error CannotRefundRefund = Error.Conflict(
        "OrderItem.CannotRefundRefund",
        "Không thể trả một dòng trả hàng.");

    public static readonly Error RefundQuantityExceeded = Error.Conflict(
        "OrderItem.RefundQuantityExceeded",
        "Số lượng trả vượt quá số lượng còn lại của món.");

    public static readonly Error NotReturnLine = Error.Conflict(
        "OrderItem.NotReturnLine",
        "Đây không phải dòng trả hàng (refund) — không thể xử lý trả hàng tại bếp.");

    public static readonly Error ReturnNotActionable = Error.Conflict(
        "OrderItem.ReturnNotActionable",
        "Dòng trả hàng đã được xử lý hoặc không ở trạng thái có thể xử lý.");

    public static readonly Error SetUseComponent = Error.Conflict(
        "OrderItem.SetUseComponent",
        "Đây là set menu — hãy thao tác theo từng thành phần (component) thay vì cả set.");

    public static readonly Error ReturnIngredientInvalid = Error.BadRequest(
        "OrderItem.ReturnIngredientInvalid",
        "Nguyên liệu/hàng hoàn không hợp lệ cho món này.");

    public static readonly Error ReturnQuantityExceedsBom = Error.Conflict(
        "OrderItem.ReturnQuantityExceedsBom",
        "Số lượng hoàn vượt quá định mức theo công thức (BOM × số lượng).");

    public static readonly Error ReturnQuantityInvalid = Error.BadRequest(
        "OrderItem.ReturnQuantityInvalid",
        "Số lượng hoàn phải lớn hơn 0.");

    public static readonly Error ReturnNotSetMenu = Error.BadRequest(
        "OrderItem.ReturnNotSetMenu",
        "Món này không phải set menu/combo — không gửi danh sách component.");

    public static readonly Error ReturnIsSetMenu = Error.BadRequest(
        "OrderItem.ReturnIsSetMenu",
        "Đây là set menu/combo — phải hoàn theo từng component, không hoàn ở cấp set.");

    public static readonly Error ReturnComponentsIncomplete = Error.BadRequest(
        "OrderItem.ReturnComponentsIncomplete",
        "Phải gửi đầy đủ tất cả component thuộc khu bếp của bạn trong một lần xử lý trả hàng.");

    public static readonly Error CannotCookReturn = Error.Conflict(
        "OrderItem.CannotCookReturn",
        "Đây là dòng trả hàng — hãy dùng xử lý trả hàng (process-return), không nấu như món thường.");
}
