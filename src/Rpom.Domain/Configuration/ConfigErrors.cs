using Rpom.Domain.Common;

namespace Rpom.Domain.Configuration;

public static class ConfigErrors
{
    public static readonly Error NotFound = Error.NotFound(
        "Config.NotFound",
        "Không tìm thấy config code này.");

    public static readonly Error InvalidCode = Error.BadRequest(
        "Config.InvalidCode",
        "Config code không hợp lệ.");

    public static readonly Error InvalidValueForType = Error.BadRequest(
        "Config.InvalidValueForType",
        "Giá trị không hợp lệ với kiểu dữ liệu của config này.");

    public static readonly Error TicketTableModeConflict = Error.Conflict(
        "Config.TicketTableModeConflict",
        "Không thể đổi chế độ bàn vì dữ liệu phiếu đang mở không tương thích.");
}
