namespace Rpom.Infrastructure.Database.Seeding.Presentation;

internal static class PresentationSeedGuard
{
    public static void Equal<T>(T actual, T expected, string entity, string key, string field)
    {
        if (!EqualityComparer<T>.Default.Equals(actual, expected))
        {
            throw new InvalidOperationException(
                $"Presentation seed conflict for {entity} '{key}': " +
                $"{field} is '{actual}', expected '{expected}'.");
        }
    }

    public static InvalidOperationException Conflict(string message) =>
        new($"Presentation seed conflict: {message}");
}
