namespace Rpom.Infrastructure.Database.Seeding;

/// <summary>
///     Controls whether demonstration data is seeded. Essential data (access catalog, system
///     lookups, config, rounding) always seeds; demo data (restaurant layout, menu, pricing,
///     staff roster, operational history) seeds only when <see cref="Demo" /> is true.
/// </summary>
public sealed class SeedOptions
{
    public const string SectionName = "Seed";

    /// <summary>Seed demonstration data. Default false — opt in explicitly.</summary>
    public bool Demo { get; set; }

    /// <summary>
    ///     Seed the create-once restaurant baseline used by the production presentation environment.
    ///     Default false — enable only for the first startup of a fresh demo database.
    /// </summary>
    public bool PresentationBaseline { get; set; }

    /// <summary>
    ///     Seed the deterministic July 2026 transaction snapshots used by the presentation reports.
    ///     Default false; enable once only after (or together with) PresentationBaseline.
    /// </summary>
    public bool PresentationReportHistory { get; set; }
}
