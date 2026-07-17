using Microsoft.Extensions.Options;
using Quartz;

namespace Rpom.Infrastructure.EInvoicing;

/// <summary>Schedules EInvoicePublishJob every 15 seconds (matches einvoice.poll_interval_seconds default).</summary>
internal sealed class ConfigureEInvoicePublishJob : IConfigureOptions<QuartzOptions>
{
    public void Configure(QuartzOptions options)
    {
        string jobName = typeof(EInvoicePublishJob).FullName!;

        options
            .AddJob<EInvoicePublishJob>(configure => configure.WithIdentity(jobName))
            .AddTrigger(configure =>
                configure
                    .ForJob(jobName)
                    .WithSimpleSchedule(schedule =>
                        schedule.WithIntervalInSeconds(15).RepeatForever()));
    }
}
