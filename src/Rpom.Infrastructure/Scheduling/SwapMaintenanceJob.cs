using MediatR;
using Microsoft.Extensions.Logging;
using Quartz;
using Rpom.Application.SwapRequests.RunSwapMaintenance;

namespace Rpom.Infrastructure.Scheduling;

/// <summary>Hourly upkeep of pending swap requests: escalation emails + expiry.</summary>
[DisallowConcurrentExecution]
internal sealed class SwapMaintenanceJob(ISender sender, ILogger<SwapMaintenanceJob> logger) : IJob
{
    public async Task Execute(IJobExecutionContext context)
    {
        var result = await sender.Send(new RunSwapMaintenance.Command(), context.CancellationToken);
        if (result.IsSuccess)
            logger.LogInformation("SwapMaintenance: escalated={Escalated} expired={Expired}",
                result.Value.Escalated, result.Value.Expired);
        else
            logger.LogWarning("SwapMaintenance failed: {Error}", result.Error.Code);
    }
}
