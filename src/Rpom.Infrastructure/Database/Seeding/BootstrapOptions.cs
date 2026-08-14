namespace Rpom.Infrastructure.Database.Seeding;

/// <summary>
///     Bootstrap settings for service accounts. Human demo accounts are a fixed,
///     create-once roster owned by <see cref="Essential.BootstrapStaffSeeder" />.
/// </summary>
public sealed class BootstrapOptions
{
    public const string SectionName = "Bootstrap";

    /// <summary>Print Service login. Blank password skips the seed.</summary>
    public string PrintServiceUsername { get; set; } = "print-service";

    public string? PrintServicePassword { get; set; }
}
