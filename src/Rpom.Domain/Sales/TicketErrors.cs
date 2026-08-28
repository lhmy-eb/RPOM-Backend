using Rpom.Domain.Common;

namespace Rpom.Domain.Sales;

public static class TicketErrors
{
    public static readonly Error NotFound = Error.NotFound(
        "Ticket.NotFound",
        "Phiếu không tồn tại");

    public static readonly Error NotOpen = Error.Conflict(
        "Ticket.NotOpen",
        "Phiếu không ở trạng thái mở (OPEN).");

    public static readonly Error NoOpenCashDrawer = Error.Conflict(
        "Ticket.NoOpenCashDrawer",
        "Quầy chưa mở ca tiền mặt. Hãy mở ca trước khi mở bàn.");

    public static readonly Error TableAlreadyOwned = Error.Conflict(
        "Ticket.TableAlreadyOwned",
        "Bàn đã thuộc một phiếu đang mở trong chế độ nhà hàng.");

    public static readonly Error TableOwnershipChanged = Error.Conflict(
        "Ticket.TableOwnershipChanged",
        "Danh sách bàn của phiếu vừa thay đổi. Hãy tải lại và thử lại.");

    public static readonly Error ShiftNotFound = Error.NotFound(
        "Ticket.ShiftNotFound",
        "Ca làm việc không tồn tại.");

    public static readonly Error TransferSameTable = Error.Conflict(
        "Ticket.TransferSameTable",
        "Bàn đích trùng với bàn hiện tại của phiếu.");

    public static readonly Error TransferCrossCounter = Error.Conflict(
        "Ticket.TransferCrossCounter",
        "Không thể chuyển phiếu sang bàn thuộc quầy khác.");

    public static readonly Error TransferWouldCrossArea = Error.Conflict(
        "Ticket.TransferWouldCrossArea",
        "Bàn chính mới phải cùng khu với các bàn phụ còn lại của phiếu.");


    public static readonly Error HasActiveItems = Error.Conflict(
        "Ticket.HasActiveItems",
        "Phiếu còn món chưa huỷ. Hãy huỷ hết món trước khi huỷ phiếu.");

    public static readonly Error HasPendingPayment = Error.Conflict(
        "Ticket.HasPendingPayment",
        "Phiếu còn thanh toán đang chờ. Hãy xử lý thanh toán trước khi huỷ phiếu.");

    public static readonly Error HasSuccessfulPayment = Error.Conflict(
        "Ticket.HasSuccessfulPayment",
        "Phiếu đã có thanh toán thành công nên không thể huỷ.");

    public static readonly Error InvalidCancellationReason = Error.BadRequest(
        "Ticket.InvalidCancellationReason",
        "Lý do huỷ không hợp lệ hoặc đã ngừng sử dụng.");

    public static readonly Error InvalidManager = Error.BadRequest(
        "Ticket.InvalidManager",
        "Người duyệt huỷ phải là Quản lý hoặc Chủ nhà hàng đang hoạt động.");

    public static readonly Error NotFullyPaid = Error.Conflict(
        "Ticket.NotFullyPaid",
        "Hoá đơn chưa thanh toán đủ — không thể đóng.");

    public static readonly Error RefundOutstanding = Error.Conflict(
        "Ticket.RefundOutstanding",
        "Khách đã trả thừa so với tổng tiền hoá đơn — hãy hoàn lại phần chênh lệch cho khách trước khi đóng.");

    public static readonly Error HasProcessingOrder = Error.Conflict(
        "Ticket.HasProcessingOrder",
        "Hoá đơn còn item đợt gọi món đang chế biến (PROCESSING). Hãy hoàn tất (DONE) hoặc huỷ các món/đợt đó trước khi đóng.");

    public static readonly Error MergeSameTicket = Error.BadRequest(
        "Ticket.MergeSameTicket",
        "Không thể gộp một hoá đơn với chính nó.");

    public static readonly Error MergeDifferentArea = Error.Conflict(
        "Ticket.MergeDifferentArea",
        "Hai hoá đơn không cùng khu vực — không thể gộp.");

    public static readonly Error SplitDestinationInvalid = Error.BadRequest(
        "Ticket.SplitDestinationInvalid",
        "Phải chỉ định đúng một đích: hoặc ticket đích có sẵn, hoặc bàn để mở ticket đích mới.");

    public static readonly Error SplitRestaurantDestinationTicketNotAllowed = Error.BadRequest(
        "Ticket.SplitRestaurantDestinationTicketNotAllowed",
        "Chế độ nhà hàng chỉ cho phép tách sang đúng một bàn, không tách vào phiếu có sẵn.");

    public static readonly Error SplitRestaurantTargetInvalid = Error.Conflict(
        "Ticket.SplitRestaurantTargetInvalid",
        "Bàn đích phải là một bàn phụ của phiếu nguồn hoặc một bàn trống cùng khu.");

    public static readonly Error SplitMovedGuestCountRequired = Error.BadRequest(
        "Ticket.SplitMovedGuestCountRequired",
        "Phải nhập số khách chuyển sang phiếu mới.");

    public static readonly Error SplitMovedGuestCountInvalid = Error.Conflict(
        "Ticket.SplitMovedGuestCountInvalid",
        "Số khách chuyển phải lớn hơn 0 và nhỏ hơn số khách của phiếu nguồn.");

    public static readonly Error SplitSameTicket = Error.BadRequest(
        "Ticket.SplitSameTicket",
        "Hoá đơn đích phải khác hoá đơn nguồn.");

    public static readonly Error SplitDifferentArea = Error.Conflict(
        "Ticket.SplitDifferentArea",
        "Hoá đơn/bàn đích không cùng khu vực với hoá đơn nguồn — không thể tách.");

    public static readonly Error SplitItemInvalid = Error.Conflict(
        "Ticket.SplitItemInvalid",
        "Có món không thuộc hoá đơn nguồn, đã huỷ, hoặc không hợp lệ để tách.");

    public static readonly Error SplitQuantityExceeds = Error.Conflict(
        "Ticket.SplitQuantityExceeds",
        "Số lượng tách vượt quá số lượng hiện có của món ở hoá đơn nguồn.");

    public static readonly Error SplitNoItems = Error.BadRequest(
        "Ticket.SplitNoItems",
        "Phải chọn ít nhất một món để tách.");

    public static readonly Error SplitSourcePaid = Error.Conflict(
        "Ticket.SplitSourcePaid",
        "Hoá đơn nguồn đã có thanh toán — không thể tách. Hãy tách trước khi thanh toán.");

    public static readonly Error SplitItemsNotAllDone = Error.Conflict(
        "Ticket.SplitItemsNotAllDone",
        "Chỉ được tách hoá đơn khi tất cả món đã hoàn thành (DONE).");

    public static readonly Error SplitItemHasPendingRefund = Error.Conflict(
        "Ticket.SplitItemHasPendingRefund",
        "Món đang có dòng hoàn trả chưa gửi — xử lý xong dòng đó rồi mới tách được.");

    public static readonly Error SplitItemFullyRefunded = Error.Conflict(
        "Ticket.SplitItemFullyRefunded",
        "Món đã được trả hết — không còn số lượng nào để tách.");

    public static readonly Error SplitTicketReadOnly = Error.Conflict(
        "Ticket.SplitTicketReadOnly",
        "Phiếu tách không nhận thêm món hay dòng hoàn trả — chỉ thanh toán.");

    public static readonly Error SplitTicketCannotBeMergeDestination = Error.Conflict(
        "Ticket.SplitTicketCannotBeMergeDestination",
        "Không thể gộp vào một phiếu tách. Hãy chọn phiếu chủ bàn làm đích.");

    public static readonly Error SplitTicketMergeMustTargetParent = Error.Conflict(
        "Ticket.SplitTicketMergeMustTargetParent",
        "Phiếu tách chỉ gộp được về đúng phiếu đã tách ra nó, và phiếu đó phải đang mở.");
}
