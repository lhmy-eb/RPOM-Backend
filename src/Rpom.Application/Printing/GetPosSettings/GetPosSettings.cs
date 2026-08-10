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

    public sealed record Response(bool AutoCloseOnFullPayment, bool AutoPrintOnClose);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            var rows = await db.ConfigValues.AsNoTracking()
                .Where(c => c.Code == ConfigCodes.PosAutoCloseOnFullPayment
                            || c.Code == ConfigCodes.PrintAutoPrintOnClose)
                .Select(c => new { c.Code, c.Value })
                .ToDictionaryAsync(c => c.Code, c => c.Value, ct);

            // Absent row reads as off — the safe default, since closing cannot be undone.
            bool autoClose = rows.GetValueOrDefault(ConfigCodes.PosAutoCloseOnFullPayment) == "true";

            // Absent row reads as off — must mirror CloseTicket.cs exactly (it compares
            // FirstOrDefault() == "true", so a missing row means it does NOT print). Defaulting
            // this to on would hide the POS print button for a ticket nothing ever prints.
            bool autoPrint = rows.GetValueOrDefault(ConfigCodes.PrintAutoPrintOnClose) == "true";

            return Result.Success(new Response(autoClose, autoPrint));
        }
    }
}
