# AI Visualization Validity Design

## Goal

The AI assistant must never send an unrenderable visualization that causes the frontend to display the technical fallback `[chart] không hiển thị được`.

## Root Cause

`presentReport` currently accepts a model-generated visualization even when its `dataRef` cannot be resolved or required chart metadata is missing. `AgentService.BuildVisualizations` still adds that incomplete visualization to the response with `Data = null`. The frontend renderer then falls through to its technical placeholder.

Report-analysis requests are especially exposed because their JSON data is embedded in the user message and is not present in the backend's per-turn `toolResults` cache. A chart for that data must use `inlineData`; a generated `dataRef` has nothing to resolve against.

## Backend Behavior

- A chart is returned only when it has a supported `chartType`, a non-empty `xField`, at least one valid series, and a resolved non-empty flat data array containing the selected x/series fields.
- A pie chart follows the same requirements and uses its first series as the value field.
- A table is returned only when it has at least one column and a resolved non-empty flat data array containing the selected column fields.
- A KPI is returned only when it has at least one metric.
- Invalid visualization entries are omitted while the narrative answer continues normally.
- Existing `dataRef` security and truncation rules remain unchanged; invalid or truncated references are not made permissive again.

## Prompt Behavior

- When the assistant has called a data tool, visualization data must refer to a valid full `dataRef` exposed by that tool result.
- When the user supplies report JSON directly and no data tool is called, charts and tables must use `inlineData` copied only from that supplied report data.
- The assistant must not invent visualization rows. If the supplied data cannot support a valid chart, it should provide narrative analysis without calling `presentReport`.

## Frontend Behavior

- Valid charts, tables, and KPIs continue to render exactly as before.
- A malformed visualization loaded from existing conversation history is ignored instead of showing a technical placeholder to the user.
- The frontend remains a final defensive boundary; backend validation is the primary guarantee for new responses.

## Testing

- Backend tests cover rejection of unresolved `dataRef`, missing chart metadata, empty data, and valid inline-data charts.
- The prompt change is reviewed as model guidance; deterministic tests stay at the payload boundary instead of asserting prose text.
- Frontend tests cover valid renderable specifications and silent omission of malformed historical specifications without mounting Syncfusion charts.

## Non-goals

- Relaxing bounded/truncated operational result protections.
- Reconstructing charts from malformed historical data.
- Changing the report calculations or AI data tools.
- Changing the frontend chart library.
