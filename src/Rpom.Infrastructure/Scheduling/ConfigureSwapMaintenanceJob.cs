using Microsoft.Extensions.Options;
using Quartz;

namespace Rpom.Infrastructure.Scheduling;

/// <summary>Runs swap escalation/expiry upkeep hourly.</summary>
internal sealed class ConfigureSwapMaintenanceJob : IConfigureOptions<QuartzOptions>
{
    public void Configure(QuartzOptions options)
    {
        string jobName = typeof(SwapMaintenanceJob).FullName!;

        options
            .AddJob<SwapMaintenanceJob>(configure => configure.WithIdentity(jobName))
            .AddTrigger(configure =>
                configure
                    .ForJob(jobName)
                    .WithSimpleSchedule(schedule =>
                        schedule.WithIntervalInMinutes(60).RepeatForever()));
    }
}
