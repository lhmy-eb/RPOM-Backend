namespace Rpom.Application.Ai.LockSuggestions.Engine;

/// <summary>
///     DEFAULT horizon = the next 06:00 — the closed shift-cycle boundary (Ca Đêm ends 06:00),
///     i.e. the natural business-day edge and the conservative "next restock" assumption.
///     A CONTEXT horizon (Owner wrote the restock rhythm) is produced by the LLM advisor instead.
/// </summary>
public static class HorizonResolver
{
    public static DateTime DefaultUntil(DateTime now)
    {
        var six = now.Date.AddHours(6);
        return now < six ? six : six.AddDays(1);
    }
}
