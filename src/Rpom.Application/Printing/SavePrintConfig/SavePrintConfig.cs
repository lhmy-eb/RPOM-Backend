using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Operations;

namespace Rpom.Application.Printing.SavePrintConfig;

public static class SavePrintConfig
{
    public sealed record Command(int? CounterId, int? KitchenStationId, string PrintType, string PrinterName)
        : ICommand<Response>;

    public sealed record Response(int PrintConfigId);

    internal sealed class Handler(IDbContext db, IDateTimeProvider clock) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            bool isCounter = request.CounterId is not null;
            if (isCounter == (request.KitchenStationId is not null))
                return Result.Failure<Response>(PrintConfigErrors.InvalidScope);

            bool registered = isCounter
                ? await db.Printers.AnyAsync(p => p.CounterId == request.CounterId
                        && p.PrinterName == request.PrinterName && p.IsActive, ct)
                : await db.Printers.AnyAsync(p => p.KitchenStationId == request.KitchenStationId
                        && p.PrinterName == request.PrinterName && p.IsActive, ct);
            if (!registered) return Result.Failure<Response>(PrintConfigErrors.PrinterNotRegistered);

            PrintConfig? config = isCounter
                ? await db.PrintConfigs.FirstOrDefaultAsync(c => c.CounterId == request.CounterId
                        && c.PrintType == request.PrintType, ct)
                : await db.PrintConfigs.FirstOrDefaultAsync(c => c.KitchenStationId == request.KitchenStationId
                        && c.PrintType == request.PrintType, ct);

            DateTime now = clock.UtcNow;
            if (config is null)
            {
                config = new PrintConfig { CounterId = request.CounterId, KitchenStationId = request.KitchenStationId,
                    PrintType = request.PrintType, PrinterName = request.PrinterName, UpdatedAt = now };
                db.PrintConfigs.Add(config);
            }
            else
            {
                config.PrinterName = request.PrinterName;
                config.UpdatedAt = now;
            }
            await db.SaveChangesAsync(ct);
            return Result.Success(new Response(config.Id));
        }
    }
}
