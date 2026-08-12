using Rpom.Domain.Common;

namespace Rpom.Domain.Menu;

public static class ItemErrors
{
    public static readonly Error NotFound = Error.NotFound(
        "Item.NotFound",
        "Không tìm thấy hàng hoá.");

    public static readonly Error CodeDuplicate = Error.Conflict(
        "Item.CodeDuplicate",
        "Mã hàng hoá đã tồn tại.");

    public static readonly Error UomNotFound = Error.NotFound(
        "Item.UomNotFound",
        "Đơn vị tính được tham chiếu không tồn tại.");

    /// <summary>
    ///     BaseUomId is the unit every derived number is denominated in — ItemUomConversion
    ///     factors, ItemStock.CurrentQty, the append-only StockMovement ledger, and BomLine
    ///     quantities. None of them record which unit they were written under, so changing
    ///     the base silently redenominates existing data instead of converting it. Immutable
    ///     after creation; a genuinely different unit means a new Item.
    /// </summary>
    public static readonly Error BaseUomImmutable = Error.Conflict(
        "Item.BaseUomImmutable",
        "Không thể đổi đơn vị gốc sau khi đã tạo hàng hoá. "
        + "Tồn kho, quy đổi đơn vị và công thức đều tính theo đơn vị này. "
        + "Nếu cần đơn vị gốc khác, hãy tạo hàng hoá mới.");

    public static readonly Error KitchenStationNotFound = Error.NotFound(
        "Item.KitchenStationNotFound",
        "Bếp được tham chiếu không tồn tại.");

    public static readonly Error CategoriesRequired = Error.BadRequest(
        "Item.CategoriesRequired",
        "Hàng hoá phải thuộc ít nhất 1 nhóm.");

    public static readonly Error PrepMinutesRequired = Error.BadRequest(
        "Item.PrepMinutesRequired",
        "Hàng bán phải có thời gian nấu (1-600 phút). Nguyên vật liệu thì để trống.");

    public static readonly Error PrimaryCategoryRequired = Error.BadRequest(
        "Item.PrimaryCategoryRequired",
        "Phải chỉ định đúng 1 nhóm chính (primary category).");

    public static readonly Error CategoryNotFound = Error.NotFound(
        "Item.CategoryNotFound",
        "Một nhóm được tham chiếu không tồn tại.");

    public static readonly Error InUse = Error.Conflict(
        "Item.InUse",
        "Không xoá được — hàng hoá đang được sử dụng (đơn hàng, bảng giá, công thức, hoặc set menu). Hãy tắt kích hoạt thay vì xoá.");

    public static readonly Error WrongStation = Error.Conflict(
        "Item.WrongStation",
        "Hàng hoá này không thuộc khu bếp của bạn — không thể bật/tắt hết hàng.");

    public static readonly Error NotKitchenRouted = Error.Conflict(
        "Item.NotKitchenRouted",
        "Hàng hoá này không gắn khu bếp nào — không thể thao tác hết hàng tại bếp.");

    public static readonly Error AreaNotServing = Error.BadRequest(
        "Item.AreaNotServing",
        "Khu vực được chọn không phục vụ món này — không thể khoá/mở tại đây. Hoặc tất cả AreaId phải > 0");

    public static readonly Error Locked = Error.Conflict(
        "Item.Locked",
        "Món này đang được bếp đánh hết hàng tại khu vực này — không thể thêm vào đơn.");

    public static readonly Error NotAnIngredient = Error.BadRequest(
        "Item.NotAnIngredient",
        "Hàng hoá này không phải nguyên vật liệu (không được dùng làm material trong công thức nào).");

    /// <summary>
    ///     BOM expansion is deliberately single-level: StockMovementService walks an item's
    ///     BomLines once and deducts each material directly, without recursing into the
    ///     material's own recipe. CreateBomLine already rejects a material that HasRecipe;
    ///     this is the mirror guard for the other direction — turning the flag on for an item
    ///     that is already someone's material would create a second level that never deducts.
    /// </summary>
    public static readonly Error RecipeMaterialInUse = Error.Conflict(
        "Item.RecipeMaterialInUse",
        "Không bật được công thức — hàng hoá này đang là nguyên liệu trong công thức của món khác. "
        + "Công thức chỉ hỗ trợ 1 cấp, nên một hàng hoá không thể vừa là nguyên liệu vừa có công thức riêng.");

    /// <summary>
    ///     Turning the flag off would strand the existing BomLines: they stay in the table but
    ///     DeductAsync never reads them again, so the dish silently stops consuming stock.
    ///     Force the caller to clear the recipe first, so the data loss is explicit.
    /// </summary>
    public static readonly Error RecipeHasLines = Error.Conflict(
        "Item.RecipeHasLines",
        "Không tắt được công thức — món này vẫn còn dòng nguyên liệu. Hãy xoá hết nguyên liệu trong công thức trước.");

    /// <summary>
    ///     DeductAsync branches on HasRecipe alone: when both flags are set only the BOM branch
    ///     runs, so the item's own ItemStock receives stock-in but is never deducted on sale and
    ///     drifts upward forever. The combination is described in the ERD as a future batch-prep
    ///     case; until deduction handles it, refuse it rather than corrupt stock.
    /// </summary>
    public static readonly Error RecipeStockableConflict = Error.Conflict(
        "Item.RecipeStockableConflict",
        "Không bật được công thức — hàng hoá này đang bật theo dõi tồn kho. "
        + "Món có công thức thì trừ kho qua nguyên liệu, nên bản thân nó không được track tồn.");
}
