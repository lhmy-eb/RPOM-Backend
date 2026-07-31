namespace Rpom.Domain.Ai;

/// <summary>
///     LockSuggestion.LlmVerdict values. NULL on the entity means the LLM call
///     never completed ("chưa qua AI") — distinct from an explicit REJECT verdict.
/// </summary>
public static class LlmVerdict
{
    public const string Accept = "ACCEPT";
    public const string Modify = "MODIFY";
    public const string Reject = "REJECT";
}
