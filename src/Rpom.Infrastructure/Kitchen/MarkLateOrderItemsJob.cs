using MediatR;
using Microsoft.Extensions.Logging;
using Quartz;
using Rpom.Application.Kitchen.MarkLateOrderItems;

namespace Rpom.Infrastructure.Kitchen;

/// <summary>Runs the late-dish scan on a fixed interval (see ConfigureMarkLateOrderItemsJob).</summary>
[DisallowConcurrentExecution]
internal sealed class MarkLateOrderItemsJob(ISender sender, ILogger<MarkLateOrderItemsJob> logger) : IJob
{
    public async Task Execute(IJobExecutionContext context)
    {
        var result = await sender.Send(new MarkLateOrderItems.Command(), context.CancellationToken);
        if (result.IsSuccess)
            logger.LogInformation("MarkLate: {Lines} lines, {Comps} components stamped late",
                result.Value.LineCount, result.Value.ComponentCount);
        else
            logger.LogWarning("MarkLate failed: {Error}", result.Error.Code);
    }
}
