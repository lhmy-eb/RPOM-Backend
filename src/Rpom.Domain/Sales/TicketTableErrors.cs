using Rpom.Domain.Common;

namespace Rpom.Domain.Sales;

public static class TicketTableErrors
{
    public static readonly Error EmptyTableSet = Error.BadRequest(
        "TicketTable.EmptySet",
        "Phiếu phải có ít nhất một bàn.");

    public static readonly Error DuplicateTable = Error.BadRequest(
        "TicketTable.DuplicateTable",
        "Danh sách bàn không được chứa bàn trùng lặp.");

    public static readonly Error PrimaryNotInSet = Error.BadRequest(
        "TicketTable.PrimaryNotInSet",
        "Bàn chính phải nằm trong danh sách bàn của phiếu.");

    public static readonly Error RestaurantModeRequired = Error.Conflict(
        "TicketTable.RestaurantModeRequired",
        "Thao tác nhiều bàn chỉ khả dụng trong chế độ nhà hàng.");

    public static readonly Error UseTableManagement = Error.Conflict(
        "TicketTable.UseTableManagement",
        "Hãy dùng chức năng Quản lý bàn để thay đổi bàn của phiếu nhà hàng.");

    public static readonly Error DifferentArea = Error.Conflict(
        "TicketTable.DifferentArea",
        "Mọi bàn của một phiếu phải thuộc cùng khu vực.");

    public static readonly Error CrossCounter = Error.Conflict(
        "TicketTable.CrossCounter",
        "Không thể quản lý phiếu bằng bàn thuộc quầy khác.");

    public static readonly Error TargetOccupied = Error.Conflict(
        "TicketTable.TargetOccupied",
        "Bàn đích đang thuộc một phiếu khác.");

    public static readonly Error CannotReleasePrimary = Error.Conflict(
        "TicketTable.CannotReleasePrimary",
        "Không thể giải phóng bàn chính khỏi phiếu.");

    public static readonly Error AssignmentNotFound = Error.NotFound(
        "TicketTable.AssignmentNotFound",
        "Bàn không thuộc phiếu này.");

    public static readonly Error SplitTicketCannotOwnTables = Error.Conflict(
        "TicketTable.SplitTicketCannotOwnTables",
        "Phiếu tách không sở hữu bàn nên không quản lý bàn được.");
}
