using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Tables;
using Rpom.Application.Configuration;

namespace Rpom.Infrastructure.Tables;

internal sealed class TicketTableModeService(IConfigValueService config) : ITicketTableModeService
{
    public async Task<TicketTableMode> GetModeAsync(CancellationToken ct)
    {
        string? raw = await config.GetAsync(ConfigCodes.TicketAllowMultipleOpenTicketsPerTable, ct);
        return bool.TryParse(raw, out bool allowMultiple) && !allowMultiple
            ? TicketTableMode.Restaurant
            : TicketTableMode.QuickService;
    }
}
