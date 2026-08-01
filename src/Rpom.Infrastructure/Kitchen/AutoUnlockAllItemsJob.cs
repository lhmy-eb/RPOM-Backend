using MediatR;
using Microsoft.Extensions.Logging;
using Quartz;
using Rpom.Application.Kitchen.AutoUnlockAllItems;

namespace Rpom.Infrastructure.Kitchen;

/// <summary>
///     Daily (midnight) auto-unlock of ALL item locks — no-op unless Owner/Admin bật config
///     <c>kitchen.auto_unlock_all_on_new_day</c>. Ignores ingredient status; no Cashier/Order Staff notify.
/// </summary>
[DisallowConcurrentExecution]
internal sealed class AutoUnlockAllItemsJob(ISender sender, ILogger<AutoUnlockAllItemsJob> logger) : IJob
{
    public async Task Execute(IJobExecutionContext context)
    {
        var result = await sender.Send(new AutoUnlockAllItems.Command(), context.CancellationToken);
        if (result.IsSuccess)
            logger.LogInformation("AutoUnlockAllItems: enabled={Enabled} removed={Removed}",
                result.Value.Enabled, result.Value.RemovedLockCount);
        else
            logger.LogWarning("AutoUnlockAllItems failed: {Error}", result.Error.Code);
    }
}
