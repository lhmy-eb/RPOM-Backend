using Microsoft.Extensions.Options;
using Quartz;

namespace Rpom.Infrastructure.Scheduling;

/// <summary>Runs the auto-generate check every 15 minutes; the command decides whether it's time.</summary>
internal sealed class ConfigureAutoGenerateScheduleJob : IConfigureOptions<QuartzOptions>
{
    public void Configure(QuartzOptions options)
    {
        string jobName = typeof(AutoGenerateScheduleJob).FullName!;

        options
            .AddJob<AutoGenerateScheduleJob>(configure => configure.WithIdentity(jobName))
            .AddTrigger(configure =>
                configure
                    .ForJob(jobName)
                    .WithSimpleSchedule(schedule =>
                        schedule.WithIntervalInMinutes(15).RepeatForever()));
    }
}
