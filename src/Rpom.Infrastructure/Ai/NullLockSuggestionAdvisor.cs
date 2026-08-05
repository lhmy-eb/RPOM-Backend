using Microsoft.Extensions.Logging;
using Rpom.Application.Ai.LockSuggestions.RunLockSuggestionPipeline;

namespace Rpom.Infrastructure.Ai;

/// <summary>
///     Placeholder advisor used until the Azure OpenAI implementation lands. Returning null is the
///     contract's "LLM unavailable" case, so the pipeline ships the OR plan labelled "chưa qua AI"
///     rather than failing — the feature is designed to survive the LLM being absent, and that is
///     exactly the state it is in before the real advisor exists.
/// </summary>
internal sealed class NullLockSuggestionAdvisor(ILogger<NullLockSuggestionAdvisor> logger)
    : ILockSuggestionAdvisor
{
    public Task<AdvisorResult?> AdviseAsync(OrRecommendation orPlan, CancellationToken ct)
    {
        logger.LogInformation(
            "No LLM advisor configured — shipping the OR recommendation as-is ({Items} item(s), gain {Gain}).",
            orPlan.LockCandidates.Count, orPlan.ProjectedGain);
        return Task.FromResult<AdvisorResult?>(null);
    }
}
