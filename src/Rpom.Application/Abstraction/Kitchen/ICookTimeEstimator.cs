namespace Rpom.Application.Abstraction.Kitchen;

/// <summary>
///     Estimates cook time p (minutes) per ItemId from historical ReadyAt-StartCookAt observations.
///     Batched to avoid N+1 when scoring a whole queue; implementations cache.
/// </summary>
public interface ICookTimeEstimator
{
    Task<IReadOnlyDictionary<int, double>> GetMedianMinutesAsync(
        IReadOnlyCollection<int> itemIds, CancellationToken ct = default);
}
