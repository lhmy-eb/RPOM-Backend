using MediatR;
using Microsoft.Extensions.Logging;
using Quartz;
using Rpom.Application.Schedules.AutoPublishSchedule;

namespace Rpom.Infrastructure.Scheduling;

/// <summary>
///     Fires on a fixed short interval; the command checks the configured weekly publish deadline and
///     force-publishes next week's draft once it has passed.
/// </summary>
[DisallowConcurrentExecution]
internal sealed class AutoPublishScheduleJob(ISender sender, ILogger<AutoPublishScheduleJob> logger) : IJob
{
    public async Task Execute(IJobExecutionContext context)
    {
        var result = await sender.Send(new AutoPublishSchedule.Command(), context.CancellationToken);
        if (result.IsSuccess)
            logger.LogInformation("AutoPublish: published={Pub} reason={Reason}",
                result.Value.Published, result.Value.Reason);
        else
            logger.LogWarning("AutoPublish failed: {Error}", result.Error.Code);
    }
}
