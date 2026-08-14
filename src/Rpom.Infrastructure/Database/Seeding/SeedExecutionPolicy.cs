namespace Rpom.Infrastructure.Database.Seeding;

/// <summary>Central startup policy for optional demo data.</summary>
public static class SeedExecutionPolicy
{
    public static bool ShouldRunPresentation(bool presentationEnabled) => presentationEnabled;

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
