using Rpom.Domain.Common;

namespace Rpom.Application.Abstraction.EInvoicing;

public interface IEInvoicePublishService
{
    /// <summary>Publish (or reconcile) the e-invoice of one ticket. Persists status.
    /// Idempotent via key_api on the MInvoice side.</summary>
    Task<Result> PublishAsync(long ticketId, CancellationToken ct);
}
