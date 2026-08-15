namespace Rpom.Infrastructure.Database.Seeding;

/// <summary>Central startup policy for optional demo data.</summary>
public static class SeedExecutionPolicy
{
    public static bool ShouldRunPresentation(bool presentationEnabled) => presentationEnabled;

    /// <summary>
    ///     Resolves all seed decisions before any seeder writes, so a forbidden Production demo flag
    ///     fails startup instead of leaving a half-built presentation baseline behind.
    /// </summary>
    public static (bool Presentation, bool PresentationReportHistory, bool Demo) Resolve(
        string environmentName,
        bool demoEnabled,
        bool presentationEnabled,
        bool presentationReportHistoryEnabled = false)
    {
        bool demo = ShouldRunDemo(environmentName, demoEnabled);
        return (
            ShouldRunPresentation(presentationEnabled),
            ShouldRunPresentation(presentationReportHistoryEnabled),
            demo);
    }

    public static bool ShouldRunDemo(string environmentName, bool demoEnabled)
    {
        if (demoEnabled && string.Equals(
                environmentName, "Production", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "Seed:Demo=true is forbidden in Production. Set Seed__Demo=false before startup.");
        }

        return demoEnabled;
    }
}
