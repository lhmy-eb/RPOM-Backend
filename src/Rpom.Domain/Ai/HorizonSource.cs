namespace Rpom.Domain.Ai;

/// <summary>
///     LockSuggestion.HorizonSource values — where HorizonUntil was derived from.
///     CONTEXT: derived from AiRestaurantContext.Content (e.g. stated closing time).
///     DEFAULT: no usable context found, fell back to config default horizon.
/// </summary>
public static class HorizonSource
{
    public const string Context = "CONTEXT";
    public const string Default = "DEFAULT";
}
