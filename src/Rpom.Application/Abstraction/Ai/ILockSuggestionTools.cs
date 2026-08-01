namespace Rpom.Application.Abstraction.Ai;

/// <summary>
///     Read-only tools for the lock-suggestion advisor (spec §4). Each returns compact JSON.
///     They verify the OR's assumptions and surface what it cannot see; they never re-derive
///     its arithmetic and never mutate anything. Safe on empty data — never throws for "no rows",
///     always returns an empty array/object shape instead.
/// </summary>
public interface ILockSuggestionTools
{
    /// <summary>Time, active shift, hours left, today's pace vs same-weekday baseline, PENDING demand.</summary>
    Task<string> GetCurrentSituationAsync(CancellationToken ct);

    /// <summary>Owner's free-text priorities / restock rhythm (semantic layer).</summary>
    Task<string> GetRestaurantContextAsync(CancellationToken ct);

    /// <summary>Booked reservations within the next N hours: when, how many guests, which area.</summary>
    Task<string> GetUpcomingReservationsAsync(int hours, CancellationToken ct);

    /// <summary>Raw DEDUCT consumption history for one ingredient — hour-of-day + weekday buckets.</summary>
    Task<string> GetIngredientHistoryAsync(int ingredientId, int days, CancellationToken ct);

    /// <summary>Price, BOM quantities, set-menu membership, current lock state for a batch of dishes.</summary>
    Task<string> GetDishDetailsAsync(IReadOnlyList<int> itemIds, CancellationToken ct);

    /// <summary>Sellable dishes with no BOM line on the scarce ingredient — substitutes.</summary>
    Task<string> GetAlternativeDishesAsync(int ingredientId, CancellationToken ct);
}
