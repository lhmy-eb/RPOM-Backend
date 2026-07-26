using Rpom.Domain.Common;

namespace Rpom.Domain.Scheduling;

public static class ScheduleTemplateErrors
{
    public static readonly Error NotFound = Error.NotFound(
        "ScheduleTemplate.NotFound",
        "Không tìm thấy mẫu lịch làm việc.");

    public static readonly Error DuplicateLine = Error.BadRequest(
        "ScheduleTemplate.DuplicateLine",
        "Trùng dòng cấu hình (thứ + ca + vị trí) trong mẫu.");

    public static readonly Error InvalidShift = Error.BadRequest(
        "ScheduleTemplate.InvalidShift",
        "Ca làm việc không tồn tại hoặc không hoạt động.");

    public static readonly Error InvalidRole = Error.BadRequest(
        "ScheduleTemplate.InvalidRole",
        "Vị trí (role) không tồn tại hoặc không hoạt động.");

    public static readonly Error IsAutoTemplate = Error.Conflict(
        "ScheduleTemplate.IsAutoTemplate",
        "Không xoá được mẫu đang được dùng để tạo lịch tự động. Hãy đổi mẫu auto sang mẫu khác trước.");
}
