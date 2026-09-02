using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.EInvoicing;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Configuration;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.EInvoicing.ProcessPendingEInvoices;

public static class ProcessPendingEInvoices
{
    public sealed record Command : ICommand<Response>;

    public sealed record Response(int Processed, int Failed);

    internal sealed class Handler(
        IDbContext db,
        IEInvoicePublishService publisher,
        IDateTimeProvider clock,
        IConfigValueService config) : ICommandHandler<Command, Response>
    {
        /// <summary>Rows stuck in PUBLISHING longer than this are re-checked (crash recovery).</summary>
        private static readonly TimeSpan StuckThreshold = TimeSpan.FromMinutes(2);

        private const int BatchSize = 50;
        private const string DataIntegrityErrorPrefix = "[BillingDocument.DataIntegrity]";

        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            // Cờ RIÊNG của worker. KHÔNG dùng einvoice.enabled: cờ đó chỉ quyết định CloseTicket
            // có tạo sẵn yêu cầu hay không, còn việc tự phát hành là quyết định độc lập.
            bool enabled = await config.GetBoolAsync(ConfigCodes.EInvoiceAutoPublishEnabled, false, ct);
            if (!enabled) return Result.Success(new Response(0, 0));

            int maxRetry = await config.GetIntAsync(ConfigCodes.EInvoiceMaxRetry, 5, ct);
            DateTime now = clock.UtcNow;
            DateTime stuckBefore = now - StuckThreshold;

            var due = await db.EInvoices
                .Where(e =>
                    (e.Status == EInvoiceStatus.Pending && e.ScheduledPublishAt <= now)
                    || (e.Status == EInvoiceStatus.Failed && e.RetryCount < maxRetry &&
                        (e.LastError == null || !e.LastError.StartsWith(DataIntegrityErrorPrefix)))
                    || (e.Status == EInvoiceStatus.Publishing && e.UpdatedAt < stuckBefore))
                .OrderBy(e => e.TicketId)
                .Select(e => e.TicketId)
                .Take(BatchSize)
                .ToListAsync(ct);

            int processed = 0;
            int failed = 0;
            foreach (long ticketId in due)
            {
                try
                {
                    Result publish = await publisher.PublishAsync(ticketId, ct);
                    if (publish.IsSuccess)
                    {
                        processed++;
                        continue;
                    }

                    failed++;
                    if (publish.Error == BillingDocumentErrors.DataIntegrity)
                    {
                        // Projection errors are deterministic for the immutable invoice snapshot.
                        // Exhaust automatic retries immediately while leaving the row diagnosable and
                        // manually correctable; retrying the same snapshot every tick cannot heal it.
                        EInvoice einvoice = await db.EInvoices.FirstAsync(e => e.TicketId == ticketId, ct);
                        einvoice.Status = EInvoiceStatus.Failed;
                        einvoice.RetryCount = maxRetry;
                        einvoice.LastError = $"{DataIntegrityErrorPrefix} {publish.Error.Description}";
                        einvoice.UpdatedAt = now;
                        await db.SaveChangesAsync(ct);
                    }
                }
                catch
                {
                    // One ticket throwing must not starve the rest of the batch — the failing
                    // ticket stays PUBLISHING/PENDING and is picked up again next tick.
                    failed++;
                }
            }

            return Result.Success(new Response(processed, failed));
        }
    }
}
