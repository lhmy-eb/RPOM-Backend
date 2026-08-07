using Rpom.Domain.Common;

namespace Rpom.Domain.Scheduling;

public static class ShiftSwapRequestErrors
{
    public static readonly Error NotFound = Error.NotFound(
        "Swap.NotFound", "Không tìm thấy yêu cầu đổi ca.");

    public static readonly Error RequesterAssignmentNotFound = Error.NotFound(
        "Swap.RequesterAssignmentNotFound", "Không tìm thấy ca của bạn.");

    public static readonly Error TargetAssignmentNotFound = Error.NotFound(
        "Swap.TargetAssignmentNotFound", "Không tìm thấy ca cần đổi.");

    public static readonly Error NotOwnAssignment = Error.BadRequest(
        "Swap.NotOwnAssignment", "Ca nguồn không thuộc về bạn.");

    public static readonly Error SameStaff = Error.BadRequest(
        "Swap.SameStaff", "Không thể đổi ca với chính mình.");

    public static readonly Error RoleMismatch = Error.BadRequest(
        "Swap.RoleMismatch", "Chỉ đổi được giữa 2 ca cùng vị trí (role).");

    public static readonly Error NotPublished = Error.BadRequest(
        "Swap.NotPublished", "Chỉ đổi ca trên lịch đã published.");

    public static readonly Error LeadTimeTooLate = Error.BadRequest(
        "Swap.LeadTimeTooLate", "Đã quá hạn tạo yêu cầu đổi ca cho ca này.");

    public static readonly Error AlreadyPending = Error.Conflict(
        "Swap.AlreadyPending", "Đã có yêu cầu đổi ca đang chờ cho ca này.");

    public static readonly Error RequesterScheduleConflict = Error.Conflict(
        "Swap.RequesterScheduleConflict", "Bạn đã có ca khác trùng/chồng giờ với ca cần đổi đến.");

    public static readonly Error TargetScheduleConflict = Error.Conflict(
        "Swap.TargetScheduleConflict", "Đồng nghiệp đã có ca khác trùng/chồng giờ với ca của bạn.");

    public static readonly Error NotPending = Error.Conflict(
        "Swap.NotPending", "Yêu cầu không còn ở trạng thái chờ.");

    public static readonly Error NotRequester = Error.BadRequest(
        "Swap.NotRequester", "Chỉ người tạo mới huỷ được.");

    public static readonly Error AssignmentChanged = Error.Conflict(
        "Swap.AssignmentChanged", "Ca đã thay đổi từ khi tạo yêu cầu, vui lòng tải lại.");
}
