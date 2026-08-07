using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Configuration;
using Rpom.Domain.Common;

namespace Rpom.Application.Printing.GetPosSettings;

/// <summary>
///     The handful of config flags the POS screens need at runtime.
///
///     Deliberately not GET /api/configs: that requires config:view (a Manager/Owner
///     permission) and returns every row, including azure_openai.api_key,
///     einvoice.password and email.smtp_password. A cashier must not read those to
///     learn one boolean.
/// </summary>
public static class GetPosSettings
{
    public sealed record Query : IQuery<Response>;

    public sealed record Response(bool AutoCloseOnFullPayment);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            string? autoClose = await db.ConfigValues.AsNoTracking()
                .Where(c => c.Code == ConfigCodes.PosAutoCloseOnFullPayment)
                .Select(c => c.Value)
                .FirstOrDefaultAsync(ct);

            // Absent row reads as off — the safe default, since closing cannot be undone.
            return Result.Success(new Response(autoClose == "true"));
        }
    }
}
