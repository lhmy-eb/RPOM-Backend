using Microsoft.Extensions.Options;
using Quartz;

namespace Rpom.Infrastructure.Scheduling;

/// <summary>Runs the auto-publish check every 15 minutes; the command decides whether it's time.</summary>
internal sealed class ConfigureAutoPublishScheduleJob : IConfigureOptions<QuartzOptions>
{
    public void Configure(QuartzOptions options)
    {
        string jobName = typeof(AutoPublishScheduleJob).FullName!;

        options
            .AddJob<AutoPublishScheduleJob>(configure => configure.WithIdentity(jobName))
            .AddTrigger(configure =>
                configure
                    .ForJob(jobName)
                    .WithSimpleSchedule(schedule =>
                        schedule.WithIntervalInMinutes(15).RepeatForever()));
    }
}
