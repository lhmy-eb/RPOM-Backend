# AI Chart Data Requery Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make every tool-backed chart request obtain fresh data in the current agent turn and prevent `presentReport` from reporting success when no visualization is renderable.

**Architecture:** Keep tool results turn-scoped. Teach the model that `presentReport` is presentation-only and that chart creation or chart-format follow-ups must rerun the matching data tool before presenting its result. Keep backend visualization validation as the final boundary and return a structured tool error when it accepts nothing.

**Tech Stack:** .NET 10, C#, Azure chat-completion tool calling.

## Global Constraints

- Do not persist or replay raw tool results across turns.
- Do not add a deterministic intent router or new data tools.
- Do not change report queries, database schema, external API response DTOs, or frontend code.
- Per user instruction, do not add or run tests for this change.

---

### Task 1: Enforce current-turn chart grounding

**Files:**
- Modify: `src/Rpom.Infrastructure/Ai/Chat/AssistantTools.cs`
- Modify: `src/Rpom.Infrastructure/Ai/Chat/AssistantToolDispatcher.cs`

**Interfaces:**
- Consumes: current conversation text, current-turn `toolResults`, and model-generated `presentReport` arguments.
- Produces: a stronger assistant tool-use contract and an `AssistantToolExecution` error when `BuildVisualizations` accepts zero entries.

- [x] **Step 1: Strengthen the `presentReport` tool description**

State that the tool never retrieves data, can reference only data returned in the current turn, and must not be called alone for a follow-up chart conversion. Require rerunning the source data tool while preserving the prior subject and filters.

- [x] **Step 2: Strengthen system-prompt chart routing**

Add these rules to visualization routing:

```text
- Mọi yêu cầu tạo chart/table từ dữ liệu hệ thống phải gọi data tool phù hợp trong CHÍNH lượt hiện tại rồi mới gọi presentReport.
- Với yêu cầu tiếp nối chỉ đổi cách hiển thị, suy nguồn dữ liệu và bộ lọc từ hội thoại, gọi lại data tool đó, rồi dùng resultId và field thật vừa trả về.
- Không gọi presentReport một mình, không tái sử dụng resultId của lượt trước, và không tự đặt dataRef hoặc field.
```

Keep direct user-supplied JSON on the existing grounded `inlineData` path.

- [x] **Step 3: Return a structured failure for an unrenderable report**

Replace unconditional success in the `presentReport` dispatch path with:

```csharp
IReadOnlyList<AiVisualization> accepted = AgentService.BuildVisualizations(args, toolResults);
if (accepted.Count == 0)
{
    AssistantToolPayloadResult error = AssistantToolPayload.InvalidArguments(
        "visualization.not_renderable",
        "No visualization was rendered. For system data, call the matching data tool in this turn, then retry presentReport with its current resultId and actual fields. Do not tell the user that a chart was created.");
    return FromPayload(error, AiToolCallStatus.Error, error.Error!.Message, rid);
}

visualizations.AddRange(accepted);
return new AssistantToolExecution(
    JsonSerializer.Serialize(new { ok = true, renderedCount = accepted.Count }, JsonOptions),
    AiToolCallStatus.Success,
    null,
    rid);
```

This preserves partial acceptance: success is returned when at least one requested visualization is valid.

- [x] **Step 4: Review and commit without running tests**

Inspect only the targeted diff, confirm no unrelated files changed, and commit:

```bash
git add src/Rpom.Infrastructure/Ai/Chat/AssistantTools.cs \
  src/Rpom.Infrastructure/Ai/Chat/AssistantToolDispatcher.cs \
  docs/superpowers/plans/2026-09-03-ai-chart-data-requery.md
git commit -m "fix(ai): requery data for chart follow-ups"
```
