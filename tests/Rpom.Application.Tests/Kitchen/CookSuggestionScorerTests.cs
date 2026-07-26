using FluentAssertions;
using Rpom.Application.Kitchen.CookSuggestions;

namespace Rpom.Application.Tests.Kitchen;

public sealed class CookSuggestionScorerTests
{
    private static readonly DateTime Now = new(2026, 7, 20, 12, 30, 0, DateTimeKind.Utc);

    private static CookCandidate C(string name, int minutesAgo, double p, int prep,
        bool rushed = false, bool pinned = false) =>
        new(false, name.GetHashCode(), null, 1, 1, "T1", 1, "B1",
            1, name, 1m, Now.AddMinutes(-minutesAgo), prep, p, rushed, pinned, false);

    [Fact]
    public void Ranks_ByAtcIndex_MatchingWorkedExample()
    {
        // Spec worked example: FIFO order M1..M5 re-ranks under ATC to M3, M5, M2, M4, M1.
        var cands = new[]
        {
            C("M1", 10, 15, 30), C("M2", 8, 8, 12), C("M3", 6, 3, 10),
            C("M4", 4, 6, 15),  C("M5", 2, 2, 8),
        };

        var ranked = CookSuggestionScorer.Rank(cands, Now, k: 1.0, defaultPrepMinutes: 15, topN: 5);

        ranked.Select(r => r.Candidate.ItemName)
            .Should().ContainInOrder("M3", "M5", "M2", "M4", "M1");
    }

    [Fact]
    public void RushedFloatsToTop_OverHigherScore()
    {
        var quick = C("Quick", 1, 2, 20);                  // high score, lots of slack
        var rushed = C("Rushed", 1, 20, 60, rushed: true); // low score but rushed
        var ranked = CookSuggestionScorer.Rank(new[] { quick, rushed }, Now, 1.0, 15, 5);
        ranked[0].Candidate.ItemName.Should().Be("Rushed");
    }

    [Fact]
    public void RespectsTopN()
    {
        var cands = new[] { C("a", 1, 3, 10), C("b", 1, 4, 10), C("c", 1, 5, 10) };
        CookSuggestionScorer.Rank(cands, Now, 1.0, 15, topN: 2).Should().HaveCount(2);
    }
}
