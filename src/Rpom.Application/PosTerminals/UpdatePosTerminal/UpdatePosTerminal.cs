using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Domain.Access;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;
using Rpom.Domain.Operations;

namespace Rpom.Application.PosTerminals.UpdatePosTerminal;
public static class UpdatePosTerminal
{
    public sealed record Command(int Id, string Name) : ICommand<Response>;

    public sealed record Response(int Id, string Name);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.Id).GreaterThan(0);
            RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
        }
    }

    internal sealed class Handler(IDbContext db, ICurrentStaff currentStaff, IDateTimeProvider clock)
        : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            PosTerminal? terminal = await db.PosTerminals.FirstOrDefaultAsync(t => t.Id == request.Id, ct);
            if (terminal is null) return Result.Failure<Response>(PosTerminalErrors.NotFound);

            DateTime now = clock.UtcNow;
            terminal.Name = request.Name.Trim();
            terminal.UpdatedAt = now;

            int staffId = currentStaff.StaffAccountId;
            StaffAccount staff = await db.StaffAccounts.FirstAsync(s => s.Id == staffId, ct);
            db.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(PosTerminal),
                EntityId = terminal.Id,
                Action = "UPDATE",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = $"Cập nhật máy POS '{terminal.Name}'",
            });

            await db.SaveChangesAsync(ct);
            return Result.Success(new Response(terminal.Id, terminal.Name));
        }
    }
}
