namespace Rpom.Application.Abstraction.Printing;

/// <summary>
///     Shared enqueue logic used by in-handler triggers (SendOrder, CloseTicket).
///     Adds PrintJob rows to the DbContext but does NOT call SaveChanges — the
///     calling handler owns the transaction and persists.
/// </summary>
public interface IPrintJobEnqueuer
{
    /// <summary>
    ///     Enqueue BEP jobs for the given sent OrderItem ids. Regular kitchen items →
    ///     1 job per item to its station. Set-menu containers (no station) → 1 job
    ///     per OrderItemDetail whose Item has a station. Items/details with no station
    ///     are skipped. Missing PrintConfig for a station → that job is skipped
    ///     (kitchen printing is best-effort; cashier print enforces config).
    /// </summary>
    Task EnqueueKitchenJobsAsync(IReadOnlyCollection<long> orderItemIds, CancellationToken ct);

    /// <summary>
    ///     Enqueue a single KET_THUC job for a ticket at the given counter, if a
    ///     PrintConfig exists. Used by CloseTicket auto-close. No-op when no config.
    /// </summary>
    Task EnqueueFinalBillAsync(long ticketId, int counterId, CancellationToken ct);
}
