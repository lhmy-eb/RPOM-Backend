using Rpom.Domain.Common;

namespace Rpom.Domain.Documents;

public static class CashDocumentErrors
{
    public static readonly Error CashDrawerNotOpen = Error.Conflict(
        "CashDocument.CashDrawerNotOpen",
        "Chưa có phiên két đang mở tại quầy. Hãy vào ca trước.");

    public static readonly Error DocumentTypeInvalid = Error.BadRequest(
        "CashDocument.DocumentTypeInvalid",
        "Loại phiếu không hợp lệ hoặc sai loại thu/chi.");

    public static readonly Error NotFound = Error.NotFound(
        "CashDocument.NotFound",
        "Không tìm thấy phiếu.");

    public static readonly Error AlreadyVoided = Error.Conflict(
        "CashDocument.AlreadyVoided",
        "Phiếu đã bị huỷ.");

    public static readonly Error SessionClosed = Error.Conflict(
        "CashDocument.SessionClosed",
        "Phiên két đã đóng — không thể huỷ phiếu.");

    public static readonly Error CodeConflict = Error.Conflict(
        "CashDocument.CodeConflict",
        "Mã phiếu vừa bị trùng do có thao tác đồng thời. Vui lòng thử lại.");
}
