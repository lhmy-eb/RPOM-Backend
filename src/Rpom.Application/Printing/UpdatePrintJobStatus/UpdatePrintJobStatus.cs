using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Operations;

namespace Rpom.Application.Printing.UpdatePrintJobStatus;

/// <summary>
///     Called by the Windows Print Service after it has processed a job.
///     Transitions PENDING -> PRINTED | FAILED and records the outcome.
///     Reprints are always new PrintJobs; this does not support retry.
/// </summary>
public static class UpdatePrintJobStatus
{
    public sealed record Command(long PrintJobId, string Status, string? ErrorMessage)
        : ICommand<Response>;

    public sealed record Response(bool Ok);

    internal sealed class Handler(IDbContext db, IDateTimeProvider clock)
        : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            if (request.Status != PrintJobStatus.Printed && request.Status != PrintJobStatus.Failed)
                return Result.Failure<Response>(PrintJobErrors.InvalidStatus);

            PrintJob? job = await db.PrintJobs
                .FirstOrDefaultAsync(j => j.Id == request.PrintJobId, ct);
            if (job is null)
                return Result.Failure<Response>(PrintJobErrors.NotFound);

            job.Status = request.Status;
            if (request.Status == PrintJobStatus.Printed)
            {
                job.PrintedAt = clock.UtcNow;
                job.ErrorMessage = null;
            }
            else
            {
                job.ErrorMessage = request.ErrorMessage;
            }

            await db.SaveChangesAsync(ct);
            return Result.Success(new Response(true));
        }
    }
}
