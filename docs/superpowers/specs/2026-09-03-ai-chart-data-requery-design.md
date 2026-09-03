# AI Chart Data Requery Design

## Goal

When a user asks the AI assistant to create or change a chart, the assistant must obtain grounded data in the current agent turn before calling `presentReport`. A follow-up such as “đổi sang biểu đồ tròn” must produce a real chart instead of claiming success while returning no visualization.

## Root Cause

Tool results are intentionally scoped to one `AgentService.RunAsync` invocation. Conversation replay contains USER and ASSISTANT narrative only; it does not restore a prior turn's tool-result cache. Therefore, a `dataRef` from a previous turn cannot be resolved in the current turn.

The model currently treats `presentReport` as sufficient for a chart-conversion follow-up. In production it called `presentReport` without rerunning the source data tool, invented a result path and field names, and received `{ "ok": true }` even though no renderable visualization was produced.

## Agent Contract

`presentReport` is a presentation tool, not a data source.

For every tool-backed chart or table request, including follow-up requests that only change presentation:

1. Identify the business-data intent from the current request and conversation context.
2. Call the matching data tool in the current turn.
3. Preserve the previous subject and filters for presentation-only follow-ups unless the user changes them.
4. Inspect the returned result identifier and actual data shape.
5. Call `presentReport` with a full `dataRef` to a flat array from that current-turn result and with field names that exist in those rows.

The assistant must not reuse or invent a prior result identifier, alias, path, or field name.

Examples:

| User request | Required tool sequence |
|---|---|
| “Vẽ biểu đồ tồn kho” | `getStockLevel` → `presentReport` |
| “Đổi biểu đồ vừa rồi sang biểu đồ tròn” after a stock chart | `getStockLevel` with the prior filters → `presentReport(chartType: pie)` |
| “Vẽ top món bán chạy tháng này” | `getTopSellers` → `presentReport` |
| “Đổi chart trên thành bảng” | Repeat the prior data tool → `presentReport(kind: table)` |

## Direct User Data

When the user supplies the complete dataset directly in the current message, the assistant may use `inlineData` copied from that dataset instead of calling a system data tool. It must not invent or supplement rows.

## Failure Behavior

- If the data intent is ambiguous and conversation context does not resolve it, ask one concise clarification question.
- If RPOM has no tool capable of retrieving the requested data, explain that the assistant cannot currently retrieve that data.
- If the data tool fails or is denied, do not call `presentReport`; explain the corresponding failure.
- If `presentReport` produces zero accepted visualizations, its result must tell the model that rendering failed. The assistant must not say that a chart was created.
- Narrative may still be returned when supported by grounded tool data, but it must accurately state whether a visualization was rendered.

## Backend Changes

- Strengthen the system prompt and `presentReport` capability description with the current-turn data requirement and follow-up requery rule.
- Make `presentReport` return a structured failure when none of its requested visualizations pass backend validation.
- Keep the existing backend visualization validity checks as the rendering boundary.

No database schema, report query, API response contract, or frontend component change is required.

## Testing

- Prompt contract tests verify that tool-backed visualization requests must rerun the relevant data tool in the current turn, including presentation-only follow-ups.
- Dispatcher tests verify that `presentReport` reports failure when no visualization is accepted and success when at least one is accepted.
- Existing visualization validation and AI test suites remain green.

An end-to-end model evaluation may additionally verify representative Vietnamese aliases, but correctness must not depend on asserting one exact narrative sentence.

## Non-goals

- Persisting raw tool results across conversation turns.
- Reconstructing data from a previous visualization payload.
- Adding a deterministic or regex intent router.
- Adding new report/data tools.
- Changing frontend chart rendering or report calculations.
