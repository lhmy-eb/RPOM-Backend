using FluentAssertions;
using Rpom.Application.Kitchen.CookSuggestions;
using Xunit.Abstractions;

namespace Rpom.Application.Tests.Kitchen;

/// <summary>
///     Offline replay: run ONE representative single-station lunch-rush shift through four
///     dispatching policies and compare tardiness. Same job stream, same cook times — the only
///     variable is the order the cook picks dishes, so the metric delta is the pure effect of the
///     policy. ATC's ordering decisions come from the REAL <see cref="CookSuggestionScorer" /> so
///     this is faithful to production, not a re-implementation. Prints a table (see test output)
///     and asserts ATC does not lose to FIFO on total tardiness.
/// </summary>
public sealed class AtcReplayHarness(ITestOutputHelper output)
{
    // A job = one dish sent during the shift. Release/cook/budget in minutes from shift start.
    private sealed record Job(string Name, double Release, double Cook, int Budget)
    {
        public double Due => Release + Budget;   // when it "should" be ready
    }

    // Representative moderately-loaded rush: dishes arrive across ~45 min, total cook time is a
    // bit under the span so the kitchen can keep some on time — which is exactly the regime where
    // the ordering choice matters. A slow dish with a generous budget arrives first (the trap FIFO
    // falls into) alongside quick, tight-budget dishes that need to jump ahead of it.
    private static readonly Job[] Shift =
    [
        new("Lau hai san",  0,  12, 15),
        new("Com ga",       5,   6, 10),
        new("Goi ga",       8,   3,  8),
        new("Pho bo",      10,   5,  9),
        new("Nuong BBQ",   14,  10, 14),
        new("Canh chua",   18,   2,  6),
        new("Bun bo",      22,   5,  9),
        new("Ca chien",    26,   7, 12),
        new("Nom sua",     30,   3,  7),
        new("Mien ga",     35,   5, 10),
        new("Tom rang",    40,   8, 13),
        new("Tra dao",     46,   2,  5),
    ];

    private static readonly DateTime T0 = new(2026, 7, 24, 11, 0, 0, DateTimeKind.Utc);

    private enum Policy { FIFO, SPT, EDD, ATC }

    private static CookCandidate ToCandidate(Job j) =>
        new(false, j.Name.GetHashCode(), null, 0, 0, "", 0, "",
            0, j.Name, 1m, T0.AddMinutes(j.Release), j.Budget, j.Cook, false, false, false, false);

    // Single machine, non-preemptive. At each free moment pick the next job per policy, "cook"
    // it (advance the clock by its cook time), and record completion. Returns per-job tardiness.
    private static Dictionary<string, double> Simulate(Policy policy)
    {
        var pending = Shift.ToList();
        double t = 0;
        var tardiness = new Dictionary<string, double>();

        while (pending.Count > 0)
        {
            var available = pending.Where(j => j.Release <= t).ToList();
            if (available.Count == 0) { t = pending.Min(j => j.Release); continue; }

            Job next = policy switch
            {
                Policy.FIFO => available.OrderBy(j => j.Release).ThenBy(j => j.Name).First(),
                Policy.SPT  => available.OrderBy(j => j.Cook).ThenBy(j => j.Name).First(),
                Policy.EDD  => available.OrderBy(j => j.Due).ThenBy(j => j.Name).First(),
                Policy.ATC  => PickAtc(available, t),
                _ => available.First(),
            };

            double completion = t + next.Cook;
            tardiness[next.Name] = Math.Max(0, completion - next.Due);
            t = completion;
            pending.Remove(next);
        }
        return tardiness;
    }

    // Delegate the ATC choice to the production scorer at the current sim time.
    private static Job PickAtc(List<Job> available, double t)
    {
        var byName = available.ToDictionary(j => j.Name);
        var ranked = CookSuggestionScorer.Rank(
            available.Select(ToCandidate).ToList(),
            now: T0.AddMinutes(t), k: 2.0, defaultPrepMinutes: 15, topN: 1);
        return byName[ranked[0].Candidate.ItemName];
    }

    private static (double total, int onTime, double max) Metrics(Dictionary<string, double> tard)
    {
        double total = tard.Values.Sum();
        int onTime = tard.Values.Count(v => v <= 0.0001);
        double max = tard.Values.Max();
        return (total, onTime, max);
    }

    [Fact]
    public void Replay_FifoVsSptVsEddVsAtc()
    {
        var results = Enum.GetValues<Policy>().ToDictionary(p => p, p => Metrics(Simulate(p)));

        output.WriteLine($"Offline replay — {Shift.Length} dishes, single station, identical cook times.");
        output.WriteLine("");
        output.WriteLine($"{"Policy",-6} | {"Total tardiness",16} | {"On-time",8} | {"Worst late",10}");
        output.WriteLine(new string('-', 52));
        foreach ((Policy p, (double total, int onTime, double max) m) in results)
            output.WriteLine($"{p,-6} | {m.total,13:0.0} min | {m.onTime}/{Shift.Length,-6} | {m.max,7:0.0} min");

        (double fifoTotal, _, _) = results[Policy.FIFO];
        (double atcTotal, int atcOnTime, _) = results[Policy.ATC];

        // The proof: on the same shift, ATC never does worse than FIFO on total tardiness,
        // and gets at least as many dishes out on time.
        atcTotal.Should().BeLessThanOrEqualTo(fifoTotal);
        atcOnTime.Should().BeGreaterThanOrEqualTo(results[Policy.FIFO].onTime);
    }
}
