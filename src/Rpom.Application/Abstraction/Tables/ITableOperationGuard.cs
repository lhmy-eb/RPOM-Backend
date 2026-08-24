using Rpom.Domain.Common;

namespace Rpom.Application.Abstraction.Tables;

/// <summary>
///     Enforces the "one staff operates a table at a time" rule for cashier writes.
///     A lock is held for <see cref="DefaultTtlSeconds" /> seconds after its last heartbeat; an
///     active write refreshes the heartbeat. Implementations acquire or refresh the row
///     atomically inside the caller's transaction so missing-row races return a domain
///     conflict rather than a database uniqueness exception.
/// </summary>
public interface ITableOperationGuard
{
    /// <summary>Fallback lock lifetime (seconds) used when the config row is unset.</summary>
    const int DefaultTtlSeconds = 60;

    /// <summary>
    ///     Give <paramref name="staffId" /> the lock on <paramref name="tableId" /> and refresh
    ///     its heartbeat, taking it when free or expired and creating the row if absent.
    ///     Fails (<c>TableLock.HeldByOther</c>) only when another staff holds a LIVE lock —
    ///     the one case the rule exists to prevent.
    ///
    ///     A missing or expired row is not an error: the TTL already declared that table
    ///     abandoned, and <c>AcquireTableLock</c> has always allowed the same takeover.
    ///     Acquiring here rather than refusing means callers no longer have to re-acquire
    ///     before every write just to survive an idle gap.
    /// </summary>
    Task<Result> EnsureHeldAsync(int tableId, int staffId, CancellationToken ct);
}
