# AI Visualization Validity Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Prevent malformed AI visualization payloads from reaching the UI and remove the technical chart placeholder for malformed historical messages.

**Architecture:** The backend remains the primary validity boundary: it resolves visualization data, validates each specification by kind, and omits invalid entries while preserving the narrative. The prompt distinguishes tool-backed `dataRef` from user-supplied report `inlineData`. The frontend applies a matching pure validation guard before mounting Syncfusion components.

**Tech Stack:** .NET 10, C#, xUnit, FluentAssertions, Next.js 16, React 19, TypeScript, Node `assert`, Syncfusion charts.

## Global Constraints

- Existing `dataRef` security and truncation rules remain unchanged.
- Invalid visualizations are omitted; the narrative response continues normally.
- Visualization rows must come from a tool result or user-supplied report data and must never be invented.
- Existing valid charts, tables, and KPIs must retain their current rendering behavior.

---

### Task 1: Validate visualizations at the backend boundary

**Files:**
- Modify: `tests/Rpom.Application.Tests/Ai/AgentVisualizationTests.cs`
- Modify: `src/Rpom.Application/Abstraction/Ai/AiVisualization.cs:3-12`
- Modify: `src/Rpom.Infrastructure/AI/Chat/AgentService.cs:184-316`
- Modify: `src/Rpom.Infrastructure/AI/Chat/AssistantTools.cs:93-125`

**Interfaces:**
- Consumes: model-generated `presentReport.visualizations` JSON and the per-turn `IReadOnlyDictionary<string, JsonElement> toolResults` cache.
- Produces: `AgentService.BuildVisualizations(JsonElement, IReadOnlyDictionary<string, JsonElement>)` returning only renderable `AiVisualization` entries.

- [ ] **Step 1: Change the security tests to require omission of unresolved visualization data**

Update invalid assertions in `AgentVisualizationTests` so unresolved envelope refs, truncated rows, and nested rows require an empty result rather than a result whose `Data` is null:

```csharp
AgentService.BuildVisualizations(Args("r1.breakdowns.byStatus"), cache)
    .Single().Data.Should().ContainSingle();
AgentService.BuildVisualizations(Args("r1.rows"), cache).Should().BeEmpty();
AgentService.BuildVisualizations(Args("r1"), cache).Should().BeEmpty();
AgentService.BuildVisualizations(Args("r1.data"), cache).Should().BeEmpty();
AgentService.BuildVisualizations(Args("r1.breakdowns"), cache).Should().BeEmpty();
```

For the helper-generated chart arguments, include configurable valid chart metadata so each test isolates data resolution, and pass the fields that exist in each valid fixture (`id`/`id` for non-truncated rows and `itemName`/`quantity` for staff breakdown rows):

```csharp
private static JsonElement Args(
    string dataRef,
    string xField = "status",
    string seriesField = "count") => JsonDocument.Parse(
    $$"""{"visualizations":[{"kind":"chart","title":"test","chartType":"bar","xField":"{{xField}}","series":[{"name":"Số lượng","field":"{{seriesField}}"}],"dataRef":"{{dataRef}}"}]}""").RootElement;
```

- [ ] **Step 2: Add failing backend tests for metadata validation and valid inline report data**

Add these focused tests to `AgentVisualizationTests`:

```csharp
[Fact]
public void BuildVisualizations_OmitsChart_WhenRequiredMetadataIsMissing()
{
    JsonElement args = JsonDocument.Parse(
        """{"visualizations":[{"kind":"chart","title":"Thiếu loại","xField":"day","series":[{"name":"Doanh thu","field":"revenue"}],"inlineData":[{"day":"01","revenue":10}]}]}""").RootElement;

    AgentService.BuildVisualizations(args, new Dictionary<string, JsonElement>())
        .Should().BeEmpty();
}

[Fact]
public void BuildVisualizations_OmitsEntries_WithoutRenderableContent()
{
    JsonElement args = JsonDocument.Parse(
        """{"visualizations":[{"kind":"chart","title":"Rỗng","chartType":"bar","xField":"name","series":[{"name":"Số lượng","field":"quantity"}],"inlineData":[]},{"kind":"table","title":"Rỗng","columns":[{"field":"name","header":"Tên"}],"inlineData":[]},{"kind":"kpi","title":"Rỗng","metrics":[]}]}""").RootElement;

    AgentService.BuildVisualizations(args, new Dictionary<string, JsonElement>())
        .Should().BeEmpty();
}

[Fact]
public void BuildVisualizations_OmitsChart_WhenSelectedFieldsAreAbsentFromData()
{
    JsonElement args = JsonDocument.Parse(
        """{"visualizations":[{"kind":"chart","title":"Sai field","chartType":"bar","xField":"name","series":[{"name":"Doanh thu","field":"revenue"}],"inlineData":[{"itemName":"Phở","total":100000}]}]}""").RootElement;

    AgentService.BuildVisualizations(args, new Dictionary<string, JsonElement>())
        .Should().BeEmpty();
}

[Fact]
public void BuildVisualizations_AcceptsCompleteChart_WithFlatInlineReportData()
{
    JsonElement args = JsonDocument.Parse(
        """{"visualizations":[{"kind":"chart","title":"Doanh thu","chartType":"line","xField":"day","series":[{"name":"Doanh thu","field":"revenue"}],"inlineData":[{"day":"01","revenue":10}]}]}""").RootElement;

    var result = AgentService.BuildVisualizations(
        args, new Dictionary<string, JsonElement>());

    result.Should().ContainSingle();
    result.Single().Data.Should().ContainSingle();
}
```

- [ ] **Step 3: Run the focused backend tests and verify RED**

Run:

```bash
dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --filter "FullyQualifiedName~AgentVisualizationTests"
```

Expected: FAIL because invalid visualization entries are still returned.

- [ ] **Step 4: Implement backend visualization validation**

In `AgentService.BuildVisualizations`, resolve inline data only when it is a flat object array, create the candidate, and append it only when renderable:

```csharp
IReadOnlyList<Dictionary<string, object?>>? inlineData =
    v.TryGetProperty("inlineData", out JsonElement inline)
    && inline.ValueKind == JsonValueKind.Array
    && IsFlatObjectArray(inline)
        ? RowsFrom(inline)
        : null;

var visualization = new AiVisualization(
    kind, title, chartType, xField,
    series is null ? null : (IReadOnlyList<AiSeries>)series,
    columns is null ? null : (IReadOnlyList<AiColumn>)columns,
    metrics is null ? null : (IReadOnlyList<AiMetric>)metrics,
    ResolveDataRef(GetStr(v, "dataRef"), toolResults) ?? inlineData);

if (IsRenderable(visualization))
{
    list.Add(visualization);
}
```

Add a private validator that enforces the design without changing DTOs:

```csharp
private static bool IsRenderable(AiVisualization visualization) => visualization.Kind switch
{
    "chart" => visualization.ChartType is "line" or "bar" or "pie" or "area"
        && !string.IsNullOrWhiteSpace(visualization.XField)
        && visualization.Series is { Count: > 0 }
        && visualization.Series.All(series =>
            !string.IsNullOrWhiteSpace(series.Name) && !string.IsNullOrWhiteSpace(series.Field))
        && visualization.Data is { Count: > 0 }
        && HasFields(visualization.Data,
            [visualization.XField, .. visualization.Series.Select(series => series.Field)]),
    "table" => visualization.Columns is { Count: > 0 }
        && visualization.Columns.All(column =>
            !string.IsNullOrWhiteSpace(column.Field) && !string.IsNullOrWhiteSpace(column.Header))
        && visualization.Data is { Count: > 0 }
        && HasFields(visualization.Data, visualization.Columns.Select(column => column.Field)),
    "kpi" => visualization.Metrics is { Count: > 0 }
        && visualization.Metrics.All(metric =>
            !string.IsNullOrWhiteSpace(metric.Label) && !string.IsNullOrWhiteSpace(metric.Value)),
    _ => false,
};

private static bool HasFields(
    IReadOnlyList<Dictionary<string, object?>> data,
    IEnumerable<string> fields) => data.All(row => fields.All(row.ContainsKey));
```

Before `RowsFrom(node)` in the legacy branch of `ResolveDataRef`, require `IsFlatObjectArray(node)` so malformed nested data returns null rather than being converted or throwing.

- [ ] **Step 5: Clarify direct-report visualization grounding in the system prompt**

Extend the visualization rule in `AssistantTools.BuildSystemPrompt` with:

```text
- Nếu số liệu đến từ công cụ: chỉ dùng dataRef đầy đủ trỏ đến mảng hợp lệ mà công cụ vừa trả.
- Nếu đang phân tích JSON do người dùng cung cấp trực tiếp và không gọi công cụ dữ liệu: chart/table phải dùng inlineData chỉ sao chép từ JSON đó; không được tự tạo thêm dòng dữ liệu.
- Nếu không dựng được visualization đầy đủ và có căn cứ, chỉ trả phần nhận định bằng chữ, không gọi presentReport.
```

- [ ] **Step 6: Run focused and full AI backend tests and verify GREEN**

Run:

```bash
dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --no-restore --filter "FullyQualifiedName~AgentVisualizationTests"
dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --no-restore --filter "FullyQualifiedName~Rpom.Application.Tests.Ai"
```

Expected: PASS with zero failures.

- [ ] **Step 7: Commit the backend fix**

```bash
git add src/Rpom.Application/Abstraction/Ai/AiVisualization.cs src/Rpom.Infrastructure/AI/Chat/AgentService.cs src/Rpom.Infrastructure/AI/Chat/AssistantTools.cs tests/Rpom.Application.Tests/Ai/AgentVisualizationTests.cs
git commit -m "fix(ai): reject invalid visualizations"
```

### Task 2: Guard the frontend renderer against malformed historical payloads

**Files:**
- Create: `components/ai/visualizationValidation.ts`
- Create: `components/ai/visualizationValidation.test.ts`
- Modify: `components/ai/VisualizationRenderer.tsx:9-110`
- Modify: `package.json`

**Interfaces:**
- Consumes: `ChatVisualization` returned live by the API or restored from conversation history.
- Produces: `isRenderableVisualization(viz: ChatVisualization): boolean`, used before Syncfusion components are mounted.

- [ ] **Step 1: Add a failing pure TypeScript validation test**

Create `components/ai/visualizationValidation.test.ts`:

```typescript
import assert from "node:assert/strict";
import { isRenderableVisualization } from "./visualizationValidation";

assert.equal(isRenderableVisualization({ kind: "chart", title: "broken" }), false);
assert.equal(isRenderableVisualization({
  kind: "chart",
  title: "valid",
  chartType: "bar",
  xField: "name",
  series: [{ name: "Doanh thu", field: "revenue" }],
  data: [{ name: "Phở", revenue: 100_000 }],
}), true);
assert.equal(isRenderableVisualization({
  kind: "chart",
  title: "wrong fields",
  chartType: "bar",
  xField: "name",
  series: [{ name: "Doanh thu", field: "revenue" }],
  data: [{ itemName: "Phở", total: 100_000 }],
}), false);
assert.equal(isRenderableVisualization({
  kind: "table",
  title: "empty",
  columns: [{ field: "name", header: "Món" }],
  data: [],
}), false);
assert.equal(isRenderableVisualization({
  kind: "kpi",
  title: "valid KPI",
  metrics: [{ label: "Doanh thu", value: "100.000", unit: "đ" }],
}), true);
```

Add the script:

```json
"test:ai-visualization": "tsx components/ai/visualizationValidation.test.ts"
```

- [ ] **Step 2: Run the frontend test and verify RED**

Run:

```bash
npm run test:ai-visualization
```

Expected: FAIL because `visualizationValidation.ts` does not exist.

- [ ] **Step 3: Implement the frontend validity guard**

Create `visualizationValidation.ts` with a pure validator matching the backend contract:

```typescript
import type { ChatVisualization } from "@/types/api/ai";

const CHART_TYPES = new Set(["line", "bar", "pie", "area"]);
const present = (value: string | undefined) => Boolean(value?.trim());
const hasFields = (data: Record<string, unknown>[], fields: string[]) =>
  data.every((row) => fields.every((field) => Object.prototype.hasOwnProperty.call(row, field)));

export function isRenderableVisualization(viz: ChatVisualization): boolean {
  if (viz.kind === "chart") {
    return Boolean(
      viz.chartType && CHART_TYPES.has(viz.chartType) && present(viz.xField) &&
      viz.series?.length && viz.series.every((series) => present(series.name) && present(series.field)) &&
      viz.data?.length && hasFields(viz.data, [viz.xField!, ...viz.series.map((series) => series.field)])
    );
  }
  if (viz.kind === "table") {
    return Boolean(
      viz.columns?.length && viz.columns.every((column) => present(column.field) && present(column.header)) &&
      viz.data?.length && hasFields(viz.data, viz.columns.map((column) => column.field))
    );
  }
  if (viz.kind === "kpi") {
    return Boolean(
      viz.metrics?.length && viz.metrics.every((metric) => present(metric.label) && present(metric.value))
    );
  }
  return false;
}
```

At the top of `VisualizationRenderer`, add:

```tsx
if (!isRenderableVisualization(viz)) return null;
```

Import the helper and replace the final technical placeholder with `return null;` as defense in depth.

- [ ] **Step 4: Run focused tests and type-check**

Run:

```bash
npm run test:ai-visualization
npm run test:top-order-staff
npx tsc --noEmit
```

Expected: all commands exit 0.

- [ ] **Step 5: Commit the frontend fix**

```bash
git add package.json components/ai/VisualizationRenderer.tsx components/ai/visualizationValidation.ts components/ai/visualizationValidation.test.ts
git commit -m "fix(ai): hide invalid visualizations"
```

### Task 3: Cross-repository verification

**Files:**
- Verify only; no additional files.

**Interfaces:**
- Consumes: backend-filtered `AiVisualization` JSON and frontend `ChatVisualization` rendering contract.
- Produces: evidence that both repositories accept the same validity rules.

- [ ] **Step 1: Re-run the focused backend suite**

```bash
dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --no-restore --filter "FullyQualifiedName~AgentVisualizationTests"
```

- [ ] **Step 2: Re-run the frontend validation and type-check**

```bash
npm run test:ai-visualization
npx tsc --noEmit
```

- [ ] **Step 3: Inspect repository state and commit scope**

```bash
git status --short
git show --stat --oneline HEAD
```

Expected: no task-related uncommitted changes; unrelated pre-existing files remain untouched.
