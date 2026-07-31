using Rpom.Domain.Common;

namespace Rpom.Domain.Scheduling;

public static class ScheduleErrors
{
    public static readonly Error NotFound = Error.NotFound(
        "Schedule.NotFound", "Không tìm thấy lịch làm việc.");

    public static readonly Error WeekNotMonday = Error.BadRequest(
        "Schedule.WeekNotMonday", "Ngày bắt đầu tuần phải là Thứ 2.");

    public static readonly Error WeekNotFutureEnough = Error.BadRequest(
        "Schedule.WeekNotFutureEnough", "Chỉ tạo được lịch cho tuần sau trở đi.");

    public static readonly Error WeekAlreadyHasSchedule = Error.Conflict(
        "Schedule.WeekAlreadyHasSchedule", "Tuần này đã có lịch (draft hoặc published).");

    public static readonly Error TemplateNotFound = Error.NotFound(
        "Schedule.TemplateNotFound", "Không tìm thấy mẫu lịch.");

    public static readonly Error NotDraft = Error.Conflict(
        "Schedule.NotDraft", "Chỉ thao tác được trên lịch nháp (draft).");

    public static readonly Error AlreadyPublished = Error.Conflict(
        "Schedule.AlreadyPublished", "Lịch đã được publish.");

    public static readonly Error AssignmentNotFound = Error.NotFound(
        "Schedule.AssignmentNotFound", "Không tìm thấy ô phân công.");

    public static readonly Error PublishedEditTooLate = Error.Conflict(
        "Schedule.PublishedEditTooLate", "Không sửa được ca đã published vì đã quá gần giờ làm.");

    public static readonly Error ConcurrencyConflict = Error.Conflict(
        "Schedule.ConcurrencyConflict", "Lịch đã thay đổi, vui lòng tải lại.");

    public static readonly Error DuplicateBatchAssignment = Error.BadRequest(
        "Schedule.DuplicateBatchAssignment", "Một ô phân công xuất hiện nhiều lần trong cùng một batch.");

    public static readonly Error WorkDateOutOfWeek = Error.BadRequest(
        "Schedule.WorkDateOutOfWeek", "Ngày làm việc phải nằm trong tuần của lịch.");

    public static readonly Error InvalidShift = Error.BadRequest(
        "Schedule.InvalidShift", "Ca làm việc không hợp lệ.");

    public static readonly Error InvalidRole = Error.BadRequest(
        "Schedule.InvalidRole", "Vai trò không hợp lệ.");
}
