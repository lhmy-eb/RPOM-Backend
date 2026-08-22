namespace Rpom.Application.Abstraction.Tables;

public interface ITicketTableModeService
{
    Task<TicketTableMode> GetModeAsync(CancellationToken ct);
}
