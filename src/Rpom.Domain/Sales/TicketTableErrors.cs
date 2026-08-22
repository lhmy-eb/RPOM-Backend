using Rpom.Domain.Common;

namespace Rpom.Domain.Sales;

public static class TicketTableErrors
{
    public static readonly Error RestaurantModeRequired = Error.Conflict(
        "TicketTable.RestaurantModeRequired",
        "Thao tác nhiều bàn chỉ khả dụng trong chế độ nhà hàng.");

    public static readonly Error DifferentArea = Error.Conflict(
        "TicketTable.DifferentArea",
        "Mọi bàn của một phiếu phải thuộc cùng khu vực.");

    public static readonly Error TargetOccupied = Error.Conflict(
        "TicketTable.TargetOccupied",
        "Bàn đích đang thuộc một phiếu khác.");

    public static readonly Error CannotReleasePrimary = Error.Conflict(
        "TicketTable.CannotReleasePrimary",
        "Không thể giải phóng bàn chính khỏi phiếu.");

    public static readonly Error AssignmentNotFound = Error.NotFound(
        "TicketTable.AssignmentNotFound",
        "Bàn không thuộc phiếu này.");
}
