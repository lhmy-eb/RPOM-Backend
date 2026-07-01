using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Operations;

namespace Rpom.Application.Printing.RegisterPrinters;

public static class RegisterPrinters
{
    public sealed record Command(int? CounterId, int? KitchenStationId,
        IReadOnlyList<PrinterInfo> Printers) : ICommand<Response>;

    public sealed record PrinterInfo(string PrinterName, string? IpAddress);

    public sealed record Response(int ActiveCount);

    internal sealed class Handler(IDbContext db, IDateTimeProvider clock) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            bool isCounter = request.CounterId is not null;
            if (isCounter == (request.KitchenStationId is not null))
                return Result.Failure<Response>(PrintConfigErrors.InvalidScope);

            DateTime now = clock.UtcNow;
            string type = isCounter ? PrinterType.Cashier : PrinterType.Kitchen;

            List<Printer> existing = isCounter
                ? await db.Printers.Where(p => p.CounterId == request.CounterId).ToListAsync(ct)
                : await db.Printers.Where(p => p.KitchenStationId == request.KitchenStationId).ToListAsync(ct);

            var incoming = request.Printers.ToDictionary(p => p.PrinterName, p => p);

            foreach (var info in request.Printers)
            {
                Printer? match = existing.FirstOrDefault(e => e.PrinterName == info.PrinterName);
                if (match is null)
                {
                    db.Printers.Add(new Printer
                    {
                        Code = info.PrinterName.Length > 20 ? info.PrinterName[..20] : info.PrinterName,
                        Name = info.PrinterName,
                        Type = type,
                        CounterId = request.CounterId,
                        KitchenStationId = request.KitchenStationId,
                        PrinterName = info.PrinterName,
                        IpAddress = info.IpAddress,
                        IsActive = true,
                        CreatedAt = now,
                        UpdatedAt = now
                    });
                }
                else
                {
                    match.IpAddress = info.IpAddress;
                    match.IsActive = true;
                    match.UpdatedAt = now;
                }
            }

            foreach (Printer e in existing.Where(e => e.PrinterName != null && !incoming.ContainsKey(e.PrinterName!)))
            {
                e.IsActive = false;
                e.UpdatedAt = now;
            }

            await db.SaveChangesAsync(ct);
            return Result.Success(new Response(request.Printers.Count));
        }
    }
}
