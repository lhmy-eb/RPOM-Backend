using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Operations;

namespace Rpom.Application.Printing.DeletePrintTemplate;

public static class DeletePrintTemplate
{
    public sealed record Command(int Id) : ICommand<Response>;
    public sealed record Response(int Id);

    internal sealed class Handler(IDbContext db) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            PrintTemplate? t = await db.PrintTemplates.FirstOrDefaultAsync(x => x.Id == request.Id, ct);
            if (t is null)
                return Result.Failure<Response>(PrintTemplateErrors.NotFound);

            db.PrintTemplates.Remove(t);
            await db.SaveChangesAsync(ct);
            return Result.Success(new Response(request.Id));
        }
    }
}
