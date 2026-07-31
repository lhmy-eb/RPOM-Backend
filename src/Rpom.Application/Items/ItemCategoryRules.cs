using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;

namespace Rpom.Application.Items;

/// <summary>
///     Category-root questions shared by the item use cases. A category's ancestry is encoded in
///     its materialised <c>Path</c> ("&lt;parentPath&gt;&lt;id&gt;;"), so descending from a root is
///     a prefix test against that root's own path.
/// </summary>
internal static class ItemCategoryRules
{
    /// <summary>
    ///     True when <paramref name="categoryPath" /> is the root identified by
    ///     <paramref name="rootCode" /> or any of its descendants. False when the root is absent.
    /// </summary>
    public static async Task<bool> IsUnderRootAsync(
        IDbContext db, string categoryPath, string rootCode, CancellationToken ct)
    {
        string? rootPath = await db.Categories
            .Where(c => c.Code == rootCode)
            .Select(c => c.Path)
            .FirstOrDefaultAsync(ct);

        return rootPath is not null && categoryPath.StartsWith(rootPath, StringComparison.Ordinal);
    }
}
