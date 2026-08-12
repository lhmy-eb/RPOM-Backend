using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Domain.Common;
using Rpom.Domain.Menu;

namespace Rpom.Application.Items;

/// <summary>
///     Guards for flipping <c>Item.HasRecipe</c>, shared by the use cases that can change it
///     (SetItemRecipe from the recipe window, UpdateItem from the item window) so neither can
///     reach a state the other forbids.
///     <para>
///         The flag is not free-form: stock deduction reads it to pick a branch, and BOM
///         expansion is single-level by design. See <see cref="ItemErrors.RecipeMaterialInUse" />,
///         <see cref="ItemErrors.RecipeHasLines" /> and
///         <see cref="ItemErrors.RecipeStockableConflict" /> for why each direction is restricted.
///     </para>
/// </summary>
internal static class ItemRecipeRules
{
    /// <summary>
    ///     Validates a pending transition of <c>HasRecipe</c> for <paramref name="itemId" />.
    ///     Returns success when the flag is unchanged, so callers can invoke it unconditionally.
    /// </summary>
    /// <param name="isStockable">
    ///     The value the item will have after the update, not the value it has now — an update may
    ///     change both flags in one request.
    /// </param>
    public static async Task<Result> ValidateTransitionAsync(
        IDbContext db,
        int itemId,
        bool currentHasRecipe,
        bool newHasRecipe,
        bool isStockable,
        CancellationToken ct)
    {
        if (currentHasRecipe == newHasRecipe)
        {
            return Result.Success();
        }

        if (newHasRecipe)
        {
            if (isStockable)
            {
                return Result.Failure(ItemErrors.RecipeStockableConflict);
            }

            bool usedAsMaterial = await db.BomLines.AnyAsync(bl => bl.MaterialItemId == itemId, ct);
            if (usedAsMaterial)
            {
                return Result.Failure(ItemErrors.RecipeMaterialInUse);
            }

            return Result.Success();
        }

        // Turning off: any surviving line — active or not — would become unreachable.
        bool hasLines = await db.BomLines.AnyAsync(bl => bl.SellableItemId == itemId, ct);
        return hasLines ? Result.Failure(ItemErrors.RecipeHasLines) : Result.Success();
    }
}
