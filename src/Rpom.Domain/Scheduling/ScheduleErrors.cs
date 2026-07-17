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
}
