namespace Rpom.Application.Abstraction.Tables;

public interface ITableRowLockService
{
    Task LockAsync(IEnumerable<int> tableIds, CancellationToken ct);
}
