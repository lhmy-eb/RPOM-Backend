using MediatR;
using Microsoft.Extensions.Logging;
using Quartz;
using Rpom.Application.EInvoicing.ProcessPendingEInvoices;

namespace Rpom.Infrastructure.EInvoicing;

/// <summary>Publishes due e-invoices, retries failures, reconciles stuck rows. Self-healing:
/// every tick re-scans, so a crashed/failed publish is picked up on a later run.</summary>
[DisallowConcurrentExecution]
internal sealed class EInvoicePublishJob(ISender sender, ILogger<EInvoicePublishJob> logger) : IJob
{
    public async Task Execute(IJobExecutionContext context)
    {
        var result = await sender.Send(new ProcessPendingEInvoices.Command(), context.CancellationToken);
        if (result.IsSuccess && result.Value.Processed > 0)
            logger.LogInformation("EInvoice worker processed {Count} invoice(s)", result.Value.Processed);
        if (result.IsSuccess && result.Value.Failed > 0)
            logger.LogWarning("EInvoice worker: {Count} invoice(s) failed and were skipped this tick", result.Value.Failed);
        else if (result.IsFailure)
            logger.LogWarning("EInvoice worker failed: {Error}", result.Error.Code);
    }
}
