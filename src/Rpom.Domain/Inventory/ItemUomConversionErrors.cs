using Rpom.Domain.Common;

namespace Rpom.Domain.Inventory;

public static class ItemUomConversionErrors
{
    public static readonly Error NotFound = Error.NotFound(
        "ItemUomConversion.NotFound",
        "Không tìm thấy quy đổi đơn vị tính.");

    public static readonly Error DuplicateUom = Error.Conflict(
        "ItemUomConversion.DuplicateUom",
        "Quy đổi cho đơn vị này đã tồn tại.");

    /// <summary>
    ///     The base unit converts to itself with an implicit factor of 1, short-circuited in
    ///     UomConverter before the table is read. A stored row would therefore never take
    ///     effect while still showing up in the conversion list as if it did.
    /// </summary>
    public static readonly Error SameAsBaseUom = Error.Conflict(
        "ItemUomConversion.SameAsBaseUom",
        "Không thể tạo quy đổi cho chính đơn vị gốc của hàng hoá.");
}
