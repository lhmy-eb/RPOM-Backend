using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Domain.Common;
using Rpom.Domain.Operations;

namespace Rpom.Application.PosTerminals.SetPosTerminalScreen;

/// <summary>
///     Cashier client reports whether its POS terminal is currently on the Ticket ("Phiếu") screen, as
///     opposed to Floor Plan or Menu. <c>PollCustomerDisplayState</c> only shows a pending QR payment on
///     the linked customer display when the terminal is on the Ticket screen — switching away hides it
///     until the cashier comes back. Identified via X-Terminal-Token (<see cref="ICurrentTerminal" />),
///     not the JWT staff — this is a machine UI-state signal, not a business action (no AuditLog, no
///     DomainVersion bump — nothing polls this via a version cursor).
/// </summary>
public static class SetPosTerminalScreen
{
    public sealed record Command(bool IsOnTicketScreen) : ICommand;

    internal sealed class Handler(
        IDbContext db,
        ICurrentTerminal currentTerminal,
        IDateTimeProvider clock) : ICommandHandler<Command>
    {
        public async Task<Result> Handle(Command request, CancellationToken ct)
        {
            if (currentTerminal.TerminalToken is not { } token)
                return Result.Failure(PosTerminalErrors.InvalidToken);

            PosTerminal? terminal = await db.PosTerminals
                .FirstOrDefaultAsync(t => t.DeviceToken == token && t.IsActive, ct);
            if (terminal is null) return Result.Failure(PosTerminalErrors.InvalidToken);

            DateTime now = clock.UtcNow;
            terminal.IsOnTicketScreen = request.IsOnTicketScreen;
            terminal.LastSeenAt = now;
            terminal.UpdatedAt = now;

            await db.SaveChangesAsync(ct);
            return Result.Success();
        }
    }
}
