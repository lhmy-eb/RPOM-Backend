using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Operations;

namespace Rpom.Application.Printing.UploadPrintTemplate;

public static class UploadPrintTemplate
{
    public sealed record Command(string PrintType, string Name, byte[] FileContent) : ICommand<Response>;
    public sealed record Response(int Id, int Version);

    internal sealed class Handler(IDbContext db, IDateTimeProvider clock) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            if (request.FileContent is null || request.FileContent.Length == 0)
                return Result.Failure<Response>(PrintTemplateErrors.EmptyFile);

            DateTime now = clock.UtcNow;
            PrintTemplate? t = await db.PrintTemplates.FirstOrDefaultAsync(x => x.PrintType == request.PrintType, ct);
            if (t is null)
            {
                t = new PrintTemplate
                {
                    PrintType = request.PrintType,
                    Name = request.Name,
                    FileContent = request.FileContent,
                    Version = 1,
                    UpdatedAt = now
                };
                db.PrintTemplates.Add(t);
            }
            else
            {
                t.Name = request.Name;
                t.FileContent = request.FileContent;
                t.Version += 1;
                t.UpdatedAt = now;
            }
            await db.SaveChangesAsync(ct);
            return Result.Success(new Response(t.Id, t.Version));
        }
    }
}
