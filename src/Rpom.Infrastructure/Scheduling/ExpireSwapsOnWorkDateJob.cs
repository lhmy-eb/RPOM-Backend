using MediatR;
using Microsoft.Extensions.Logging;
using Quartz;
using Rpom.Application.SwapRequests.ExpireSwapsOnWorkDate;

namespace Rpom.Infrastructure.Scheduling;

/// <summary>Daily (midnight) expiry of pending swaps whose requester/target assignment falls on today.</summary>
[DisallowConcurrentExecution]
internal sealed class ExpireSwapsOnWorkDateJob(ISender sender, ILogger<ExpireSwapsOnWorkDateJob> logger) : IJob
{
    public async Task Execute(IJobExecutionContext context)
    {
        var result = await sender.Send(new ExpireSwapsOnWorkDate.Command(), context.CancellationToken);
        if (result.IsSuccess)
            logger.LogInformation("ExpireSwapsOnWorkDate: expired={Expired}", result.Value.Expired);
        else
            logger.LogWarning("ExpireSwapsOnWorkDate failed: {Error}", result.Error.Code);
    }
}
