# AI Business-Language Output Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make the RPOM AI assistant's user-visible narrative use natural Vietnamese business language without copying internal technical identifiers.

**Architecture:** Keep all tool definitions, JSON contracts, agent-loop behavior, and visualization references unchanged. Add one output-language rule to `AssistantTools.BuildSystemPrompt`, then verify it against the configured Azure chatbot with representative pasted report JSON.

**Tech Stack:** .NET 10, C# raw interpolated strings, xUnit, FluentAssertions

## Global Constraints

- This is a prompt-only behavior change in `AssistantTools.BuildSystemPrompt`.
- Keep tool names, field names, entity names, and JSON contracts unchanged.
- Do not add response validation, regeneration, sanitization, or frontend handling.
- Do not change report calculations, tool payloads, the agent loop, or visualization contracts.
- Do not enumerate specific internal identifiers in the new prompt rule.
- Familiar business abbreviations such as QR, VAT, and KPI remain allowed.
- The user approved a TDD exception for this prompt-only configuration/prose change; do not add an exact-string prompt test.

---

## File Structure

- Modify `src/Rpom.Infrastructure/Ai/Chat/AssistantTools.cs`: add the user-visible output-language contract to the generated system prompt.

### Task 1: Require Natural Vietnamese Business Language

**Files:**
- Modify: `src/Rpom.Infrastructure/Ai/Chat/AssistantTools.cs:74-122`

**Interfaces:**
- Consumes: `AssistantTools.BuildSystemPrompt(DateTime today) : string`
- Produces: the same method signature and tool catalog, with an additional user-visible language rule in the returned prompt

- [ ] **Step 1: Add the minimal system-prompt rule**

Insert this rule immediately after the assistant identity, before the date and routing instructions:

```text
YÊU CẦU ĐẦU RA ƯU TIÊN CAO NHẤT: Trong mọi nội dung hiển thị cho người dùng (tiêu đề, đoạn văn,
gạch đầu dòng, bảng và ghi chú), chỉ trình bày bằng ngôn ngữ nghiệp vụ tiếng Việt tự nhiên.
TUYỆT ĐỐI không sao chép tên công cụ, tên trường dữ liệu, tên bảng/thực thể, mã trạng thái hoặc
bất kỳ định danh kỹ thuật nào từ dữ liệu công cụ hay dữ liệu báo cáo do người dùng cung cấp — kể cả
trong ngoặc, dấu nháy, mã định dạng hoặc chú thích. Luôn diễn giải ý nghĩa của chúng bằng từ ngữ dễ
hiểu cho nhân viên và quản lý nhà hàng. Trước khi gửi câu trả lời, hãy âm thầm rà soát và viết lại mọi
định danh kỹ thuật còn sót. Các chữ viết tắt nghiệp vụ quen thuộc như QR, VAT và KPI được phép.
```

Do not change the technical routing instructions, tool definitions, or schemas elsewhere in `AssistantTools.cs`.

- [ ] **Step 2: Run formatting and build the backend**

Run:

```bash
dotnet format Rpom.slnx --no-restore --verify-no-changes --include src/Rpom.Infrastructure/Ai/Chat/AssistantTools.cs
dotnet build Rpom.slnx --no-restore
```

Expected: both commands exit 0 with no new warning caused by `AssistantTools.cs`. The full-solution format gate is not used because the repository baseline contains unrelated whitespace and migration-encoding violations.

- [ ] **Step 3: Restart the local backend and verify health**

Restart the existing local API from this worktree so it loads the rebuilt prompt, then run:

```bash
curl -fsS http://localhost:5080/health
```

Expected: health request exits 0.

- [ ] **Step 4: Verify the behavior with the configured Azure chatbot**

Authenticate as the local owner and send a new chat turn containing representative pasted report JSON with internal-style field names. Use the API response's `data.narrative` value as the assertion boundary.

Expected: the narrative explains the trend, payment/revenue match, and cancelled items in natural Vietnamese; it does not reproduce any of the supplied internal field names.

- [ ] **Step 5: Run the full backend test suite**

Run:

```bash
dotnet test Rpom.slnx --no-restore
```

Expected: Domain and Application tests pass with zero failures. Existing dependency/compiler warnings may remain, but no new warning is introduced by the changed file.

- [ ] **Step 6: Inspect the final diff**

Run:

```bash
git diff --check
git diff -- src/Rpom.Infrastructure/Ai/Chat/AssistantTools.cs docs/superpowers/specs/2026-08-23-ai-business-language-output-design.md docs/superpowers/plans/2026-08-23-ai-business-language-output.md
```

Expected: only the approved prompt rule and the test-strategy documentation update are present; there are no whitespace errors or changes to tool contracts.

- [ ] **Step 7: Commit the implementation**

```bash
git add src/Rpom.Infrastructure/Ai/Chat/AssistantTools.cs docs/superpowers/specs/2026-08-23-ai-business-language-output-design.md docs/superpowers/plans/2026-08-23-ai-business-language-output.md
git commit -m "fix: keep ai report language business friendly"
```
