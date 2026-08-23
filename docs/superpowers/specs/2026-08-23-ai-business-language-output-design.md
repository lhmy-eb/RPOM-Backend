# AI Business-Language Output Design

**Date:** 2026-08-23

## Goal

Ensure the RPOM operations assistant answers staff and managers in natural Vietnamese business language without exposing internal tool names, JSON field names, schema identifiers, or programming-style jargon.

## Scope

This is a prompt-only behavior change in `AssistantTools.BuildSystemPrompt`.

- Keep tool names, field names, entity names, and JSON contracts unchanged because they are required for tool routing, report data references, and visualization binding.
- Do not add response validation, regeneration, sanitization, or frontend handling.
- Do not change report calculations, tool payloads, the agent loop, or visualization contracts.

## Prompt Rule

Add a concise output-language rule that requires the assistant to:

- write user-visible narrative only in natural Vietnamese suitable for restaurant staff and managers;
- never copy tool names, data-field names, schema identifiers, or other technical identifiers into the answer;
- interpret internal identifiers by meaning and express that meaning in ordinary business language;
- apply the rule to headings, bullet points, tables, notes, and analysis of JSON pasted by the user;
- continue allowing familiar business abbreviations such as QR, VAT, and KPI.

The rule will not enumerate specific internal identifiers. Avoiding those examples reduces unnecessary repetition and keeps the instruction applicable to future tools and fields.

## Data Flow

The agent continues to receive technical tool definitions and JSON payloads internally. Those identifiers remain available for hidden tool calls and `presentReport` references. Only the final user-visible narrative must translate their meaning into natural Vietnamese.

## Testing

Extend `AssistantToolsCatalogTests` with a regression test over the generated system prompt. The test must verify that the prompt explicitly:

- requires natural Vietnamese business language;
- prohibits copying tool names, data-field names, and technical identifiers into user-visible answers;
- covers report data pasted by the user;
- does not require any production behavior outside the prompt.

The implementation follows prompt-only scope; therefore the automated test validates the prompt contract rather than making a nondeterministic live-model assertion.

## Acceptance Criteria

1. AI report narratives use natural Vietnamese labels such as “xu hướng doanh thu”, “số món bị hủy”, and “chênh lệch giữa tiền thanh toán và doanh thu”.
2. User-visible answers do not reproduce internal identifier-style labels from tool results or pasted report JSON.
3. Tool calls and report visualizations continue using their existing internal contracts.
4. Existing backend tests remain green.
