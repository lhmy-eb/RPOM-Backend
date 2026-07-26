using MediatR;
using Microsoft.Extensions.Logging;
using Quartz;
using Rpom.Application.Schedules.AutoGenerateSchedule;

namespace Rpom.Infrastructure.Scheduling;

/// <summary>
///     Fires on a fixed short interval; the command itself decides whether the configured weekly
///     run-at moment has passed (timing lives in DB config, not in a startup cron).
/// </summary>
[DisallowConcurrentExecution]
internal sealed class AutoGenerateScheduleJob(ISender sender, ILogger<AutoGenerateScheduleJob> logger) : IJob
{
    public async Task Execute(IJobExecutionContext context)
    {
        var result = await sender.Send(new AutoGenerateSchedule.Command(), context.CancellationToken);
        if (result.IsSuccess)
            logger.LogInformation("AutoGenerate: generated={Gen} reason={Reason}",
                result.Value.Generated, result.Value.Reason);
        else
            logger.LogWarning("AutoGenerate failed: {Error}", result.Error.Code);
    }
}
