namespace Rpom.Domain.Menu;

/// <summary>
///     The two seeded category roots. Every item hangs under exactly one of them, and the root
///     decides how the item behaves: sellable items reach the kitchen and need a prep time,
///     raw materials never do.
/// </summary>
public static class CategoryCodes
{
    /// <summary>Sellable goods — dishes, drinks, combos. Reach the KDS.</summary>
    public const string HangBan = "HANG_BAN";

    /// <summary>Raw materials consumed by recipes. Never ordered or cooked directly.</summary>
    public const string NguyenVatLieu = "NGUYEN_VAT_LIEU";
}
