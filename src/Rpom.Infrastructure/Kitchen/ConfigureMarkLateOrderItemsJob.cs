using Microsoft.Extensions.Options;
using Quartz;

namespace Rpom.Infrastructure.Kitchen;

/// <summary>Schedules MarkLateOrderItemsJob every 30 seconds.</summary>
internal sealed class ConfigureMarkLateOrderItemsJob : IConfigureOptions<QuartzOptions>
{
    public void Configure(QuartzOptions options)
    {
        string jobName = typeof(MarkLateOrderItemsJob).FullName!;

        options
            .AddJob<MarkLateOrderItemsJob>(configure => configure.WithIdentity(jobName))
            .AddTrigger(configure =>
                configure
                    .ForJob(jobName)
                    .WithSimpleSchedule(schedule =>
                        schedule.WithIntervalInSeconds(30).RepeatForever()));
    }
}
