using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Operations;

namespace Rpom.Application.Printing.EnqueuePrintJob;

/// <summary>
///     Cashier-facing enqueue for TAM_TINH / KET_THUC / KIEM_MON. Derives the counter from the
///     target Ticket (Ticket.CounterId), looks up the PrintConfig printer for the type,
///     and inserts a PENDING PrintJob. Does NOT close the ticket -- the "In ket thuc"
///     endpoint runs CloseTicket first, then calls this.
/// </summary>
public static class EnqueuePrintJob
{
    public sealed record Command(string PrintType, string EntityType, long EntityId)
        : ICommand<Response>;

    public sealed record Response(long PrintJobId, string PrinterName);

    internal sealed class Handler(
        IDbContext db,
        IDateTimeProvider clock) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            if (request.PrintType != Domain.Operations.PrintType.TamTinh &&
                request.PrintType != Domain.Operations.PrintType.KetThuc &&
                request.PrintType != Domain.Operations.PrintType.KiemMon)
            {
                return Result.Failure<Response>(PrintJobErrors.InvalidPrintType);
            }

            // Counter is derived server-side from the ticket itself (Ticket.CounterId is
            // denormalized). TAM_TINH/KET_THUC always target a TICKET, so EntityId == ticketId.
            int? counterId = await db.Tickets
                .Where(t => t.Id == request.EntityId)
                .Select(t => (int?)t.CounterId)
                .FirstOrDefaultAsync(ct);
            if (counterId is null)
            {
                return Result.Failure<Response>(PrintJobErrors.EntityNotFound);
            }

            string? printerName = await db.PrintConfigs
                .Where(c => c.CounterId == counterId && c.PrintType == request.PrintType)
                .Select(c => c.PrinterName)
                .FirstOrDefaultAsync(ct);
            if (printerName is null)
            {
                return Result.Failure<Response>(PrintJobErrors.ConfigMissing);
            }

            DateTime now = clock.UtcNow;
            var job = new PrintJob
            {
                PrintType = request.PrintType,
                EntityType = request.EntityType,
                EntityId = request.EntityId,
                PrinterName = printerName,
                CounterId = counterId,
                Status = PrintJobStatus.Pending,
                CreatedAt = now
            };
            db.PrintJobs.Add(job);
            await db.SaveChangesAsync(ct);

            return Result.Success(new Response(job.Id, printerName));
        }
    }
}
