using MediatR;
using Microsoft.Extensions.Logging;
using Quartz;
using Rpom.Application.Ai.LockSuggestions.RunLockSuggestionPipeline;

namespace Rpom.Infrastructure.Ai;

/// <summary>
///     Fires every 60s; the pipeline self-gates on ai_lock_suggestion.check_interval_minutes read
///     from config_values each tick, so cadence changes take effect without a restart (spec §8).
/// </summary>
[DisallowConcurrentExecution]
internal sealed class LockSuggestionJob(ISender sender, ILogger<LockSuggestionJob> logger) : IJob
{
    public async Task Execute(IJobExecutionContext context)
    {
        var result = await sender.Send(new RunLockSuggestionPipeline.Command(Force: false), context.CancellationToken);
        if (result.IsSuccess && result.Value.Outcome == "CREATED")
            logger.LogInformation("LockSuggestion created: {Id}", result.Value.SuggestionId);
        else if (result.IsFailure)
            logger.LogWarning("LockSuggestion pipeline failed: {Error}", result.Error.Code);
    }
}
