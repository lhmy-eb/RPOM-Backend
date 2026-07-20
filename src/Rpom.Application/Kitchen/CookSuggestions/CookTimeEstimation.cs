namespace Rpom.Application.Kitchen.CookSuggestions;

/// <summary>
///     Resolves p (cook time, minutes) for one item. Prefers the median of observed history;
///     falls back to the item's configured prep time, then to a global default. Pure — the
///     caller supplies already-filtered samples.
/// </summary>
public static class CookTimeEstimation
{
    public static double Resolve(IReadOnlyList<double> samples, int? prepMinutes, int defaultMinutes, int minSamples)
    {
        double p = samples.Count >= minSamples && samples.Count > 0
            ? Median(samples)
            : prepMinutes ?? defaultMinutes;
        return p < 1.0 ? 1.0 : p;
    }

    private static double Median(IReadOnlyList<double> values)
    {
        var sorted = values.OrderBy(v => v).ToList();
        int n = sorted.Count;
        int mid = n / 2;
        return n % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2.0;
    }
}
