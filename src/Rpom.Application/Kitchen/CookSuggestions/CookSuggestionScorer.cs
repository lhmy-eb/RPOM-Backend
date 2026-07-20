namespace Rpom.Application.Kitchen.CookSuggestions;

/// <summary>A PENDING dish considered for suggestion, with its cook-time estimate already resolved.</summary>
public sealed record CookCandidate(
    bool IsSetComponent, long Id, long? ParentOrderItemId, long OrderId,
    long TicketId, string TicketCode, int? TableId, string? TableCode,
    int ItemId, string ItemName, decimal Quantity,
    DateTime SentAt, int? PrepMinutes, double P,
    bool IsRushed, bool IsPinned, bool IsLate);

public sealed record ScoredCandidate(CookCandidate Candidate, double Score, double DueInMinutes, double Slack);

/// <summary>
///     ATC (Apparent Tardiness Cost) ranking. Pure: no DB, no clock, no config.
///     Index = (w/p)·exp(-max(slack,0)/(K·p̄)); w is 1 in v1 because rush/pin act as
///     ordering overrides rather than weights.
/// </summary>
public static class CookSuggestionScorer
{
    public static IReadOnlyList<ScoredCandidate> Rank(
        IReadOnlyList<CookCandidate> candidates, DateTime now, double k, int defaultPrepMinutes, int topN)
    {
        if (candidates.Count == 0) return [];

        double pBar = candidates.Average(c => c.P);
        if (pBar < 1.0) pBar = 1.0;
        if (k <= 0) k = 1.0;

        var scored = new List<ScoredCandidate>(candidates.Count);
        foreach (CookCandidate c in candidates)
        {
            double p = c.P < 1.0 ? 1.0 : c.P;
            int prep = c.PrepMinutes ?? defaultPrepMinutes;
            double dueInMin = (c.SentAt.AddMinutes(prep) - now).TotalMinutes;
            double slack = dueInMin - p;
            double urgency = Math.Exp(-Math.Max(slack, 0) / (k * pBar));
            double score = (1.0 / p) * urgency;
            scored.Add(new ScoredCandidate(c, score, dueInMin, slack));
        }

        return scored
            .OrderByDescending(s => s.Candidate.IsRushed)
            .ThenByDescending(s => s.Candidate.IsPinned)
            .ThenByDescending(s => s.Score)
            .ThenBy(s => s.Candidate.SentAt)
            .Take(topN)
            .ToList();
    }
}
