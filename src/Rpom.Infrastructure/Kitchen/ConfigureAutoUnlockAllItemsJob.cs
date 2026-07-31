using Microsoft.Extensions.Options;
using Quartz;

namespace Rpom.Infrastructure.Kitchen;

/// <summary>Fires the daily item auto-unlock once a day at 00:00 (UTC, matching the codebase's clock).</summary>
internal sealed class ConfigureAutoUnlockAllItemsJob : IConfigureOptions<QuartzOptions>
{
    public void Configure(QuartzOptions options)
    {
        string jobName = typeof(AutoUnlockAllItemsJob).FullName!;

        options
            .AddJob<AutoUnlockAllItemsJob>(configure => configure.WithIdentity(jobName))
            .AddTrigger(configure =>
                configure
                    .ForJob(jobName)
                    .WithCronSchedule("0 0 0 * * ?"));
    }
}
