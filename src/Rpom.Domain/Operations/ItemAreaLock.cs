using Rpom.Domain.Common;
using Rpom.Domain.Menu;
using Rpom.Domain.Restaurant;

namespace Rpom.Domain.Operations;
public class ItemAreaLock : Entity
{
    public int ItemId { get; set; }
    public int AreaId { get; set; }
    public int LockedByStaffId { get; set; }
    public string? Note { get; set; }
    public DateTime LockedAt { get; set; }

    /// <summary>
    ///     true = dòng khoá do cascade từ khoá nguyên liệu (IngredientLock), chỉ gỡ khi mở nguyên liệu.
    ///     false = khoá thủ công F5 (LockItemArea). Phân biệt để unlock ingredient không đụng khoá F5.
    /// </summary>
    public bool IsIngredientLock { get; set; }

    /// <summary>
    ///     Phạm vi khoá có áp vào việc dùng món TRONG set menu hay không.
    ///     true  = khoá cả set menu context — ẩn/không cho chọn món này khi là component/modifier của set menu,
    ///             và tính vào cascade "mọi option đã khoá → khoá set menu". (F5 với LockContainingSetMenus=true,
    ///             hoặc mọi khoá do nguyên liệu — vì nguyên liệu hết là hết thật.)
    ///     false = chỉ khoá bán lẻ (à-la-carte); món vẫn dùng được bên trong set menu. (F5 với
    ///             LockContainingSetMenus=false.)
    /// </summary>
    public bool AppliesToSetMenu { get; set; }

    public virtual Item Item { get; set; } = null!;
    public virtual Area Area { get; set; } = null!;
}
