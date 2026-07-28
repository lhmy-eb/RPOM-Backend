using Microsoft.Extensions.Options;
using Quartz;

namespace Rpom.Infrastructure.Scheduling;

/// <summary>Fires the swap work-date expiry once a day at 00:00 (UTC, matching the codebase's clock).</summary>
internal sealed class ConfigureExpireSwapsOnWorkDateJob : IConfigureOptions<QuartzOptions>
{
    public void Configure(QuartzOptions options)
    {
        string jobName = typeof(ExpireSwapsOnWorkDateJob).FullName!;

        options
            .AddJob<ExpireSwapsOnWorkDateJob>(configure => configure.WithIdentity(jobName))
            .AddTrigger(configure =>
                configure
                    .ForJob(jobName)
                    .WithCronSchedule("0 0 0 * * ?"));
    }
}
