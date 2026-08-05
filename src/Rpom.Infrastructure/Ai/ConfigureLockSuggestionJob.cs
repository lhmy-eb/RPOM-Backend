using Microsoft.Extensions.Options;
using Quartz;

namespace Rpom.Infrastructure.Ai;

/// <summary>Schedules LockSuggestionJob every 60 seconds (pipeline self-gates on config interval).</summary>
internal sealed class ConfigureLockSuggestionJob : IConfigureOptions<QuartzOptions>
{
    public void Configure(QuartzOptions options)
    {
        string jobName = typeof(LockSuggestionJob).FullName!;
        options
            .AddJob<LockSuggestionJob>(c => c.WithIdentity(jobName))
            .AddTrigger(c => c.ForJob(jobName)
                .WithSimpleSchedule(s => s.WithIntervalInSeconds(60).RepeatForever()));
    }
}
