namespace Rpom.Application.Access;

/// <summary>
///     Default page-access template per role. NOT a runtime gate — a convenience
///     default applied when resetting an account's page access and when creating
///     bootstrap/demo accounts. Unknown roles get an empty default.
/// </summary>
public static class RolePageDefaults
{
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> ByRole =
        new Dictionary<string, IReadOnlyList<string>>
        {
            [Roles.Owner] = Pages.All,
            [Roles.AdminVendor] = Pages.All,
            [Roles.Manager] = new[]
            {
                Pages.NextErpStock, Pages.NextErpStockMovement,
                Pages.NextErpReports, Pages.NextErpSchedule
            },
            [Roles.Cashier] = new[]
            {
                Pages.CashierFloorPlan, Pages.CashierTickets, Pages.CashierMenu,
                Pages.CashierPayment, Pages.CashierCashDrawer
            },
            [Roles.OrderStaff] = new[]
            {
                Pages.OrderFloorPlan, Pages.OrderTickets, Pages.OrderMenu
            },
            [Roles.KitchenStaff] = new[]
            {
                Pages.KitchenKds, Pages.KitchenStations, Pages.KitchenIngredients
            }
        };

    /// <summary>Default page codes for a role, or empty if the role has no template.</summary>
    public static IReadOnlyList<string> ForRole(string roleCode) =>
        ByRole.TryGetValue(roleCode, out IReadOnlyList<string>? pages)
            ? pages
            : Array.Empty<string>();
}
