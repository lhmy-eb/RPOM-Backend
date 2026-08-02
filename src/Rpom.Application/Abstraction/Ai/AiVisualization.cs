namespace Rpom.Application.Abstraction.Ai;

/// <summary>
///     One visualization the AI asks the UI to render. Data always originates from a data
///     tool: the model supplies `DataRef` (a dotted path into a prior tool result),
///     and the backend injects the resolved rows into <see cref="Data"/> before returning.
///     Contract is shared by the agent (Infrastructure) and the FE renderer.
/// </summary>
public sealed record AiVisualization(
    string Kind,                                   // "chart" | "table" | "kpi"
    string Title,
    string? ChartType,                             // "line" | "bar" | "pie" | "area" (kind=chart)
    string? XField,                                // category axis field (kind=chart)
    IReadOnlyList<AiSeries>? Series,               // kind=chart
    IReadOnlyList<AiColumn>? Columns,              // kind=table
    IReadOnlyList<AiMetric>? Metrics,              // kind=kpi
    IReadOnlyList<Dictionary<string, object?>>? Data); // resolved rows (never emitted by the model)

public sealed record AiSeries(string Name, string Field);
public sealed record AiColumn(string Field, string Header, string? Format);
public sealed record AiMetric(string Label, string Value, string? Unit);
