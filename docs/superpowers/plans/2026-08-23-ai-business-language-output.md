# AI Business-Language Output Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make the RPOM AI assistant's user-visible narrative use natural Vietnamese business language without copying internal technical identifiers.

**Architecture:** Keep all tool definitions, JSON contracts, agent-loop behavior, and visualization references unchanged. Add one output-language rule to `AssistantTools.BuildSystemPrompt`; cover that prompt contract with a deterministic unit test rather than a live-model assertion.

**Tech Stack:** .NET 10, C# raw interpolated strings, xUnit, FluentAssertions

## Global Constraints

- This is a prompt-only behavior change in `AssistantTools.BuildSystemPrompt`.
- Keep tool names, field names, entity names, and JSON contracts unchanged.
- Do not add response validation, regeneration, sanitization, or frontend handling.
- Do not change report calculations, tool payloads, the agent loop, or visualization contracts.
- Do not enumerate specific internal identifiers in the new prompt rule.
- Familiar business abbreviations such as QR, VAT, and KPI remain allowed.

---

## File Structure

- Modify `src/Rpom.Infrastructure/Ai/Chat/AssistantTools.cs`: add the user-visible output-language contract to the generated system prompt.
- Modify `tests/Rpom.Application.Tests/Ai/AssistantToolsCatalogTests.cs`: add a deterministic regression test for the generated prompt.

### Task 1: Require Natural Vietnamese Business Language

**Files:**
- Modify: `src/Rpom.Infrastructure/Ai/Chat/AssistantTools.cs:74-122`
- Test: `tests/Rpom.Application.Tests/Ai/AssistantToolsCatalogTests.cs`

**Interfaces:**
- Consumes: `AssistantTools.BuildSystemPrompt(DateTime today) : string`
- Produces: the same method signature and tool catalog, with an additional user-visible language rule in the returned prompt

- [ ] **Step 1: Write the failing prompt-contract test**

Append this test to `AssistantToolsCatalogTests`:

```csharp
[Fact]
public void BuildSystemPrompt_RequiresNaturalBusinessLanguageWithoutTechnicalIdentifiers()
{
    string prompt = AssistantTools.BuildSystemPrompt(new DateTime(2026, 8, 23));

    prompt.Should().Contain("NGÔN NGỮ ĐẦU RA");
    prompt.Should().Contain("ngôn ngữ nghiệp vụ tiếng Việt tự nhiên");
    prompt.Should().Contain("Không sao chép tên công cụ, tên trường dữ liệu");
    prompt.Should().Contain("dữ liệu báo cáo do người dùng cung cấp");
    prompt.Should().Contain("Luôn diễn giải ý nghĩa");
    prompt.Should().Contain("QR, VAT và KPI");
}
```

- [ ] **Step 2: Run the focused test and verify RED**

Run:

```bash
dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --no-restore --filter FullyQualifiedName~AssistantToolsCatalogTests.BuildSystemPrompt_RequiresNaturalBusinessLanguageWithoutTechnicalIdentifiers
```

Expected: FAIL because the existing prompt does not contain `NGÔN NGỮ ĐẦU RA` or the required output-language clauses.

- [ ] **Step 3: Add the minimal system-prompt rule**

Insert this rule after the existing report-analysis rule and renumber the existing security rule from 8 to 9:

```text
8. NGÔN NGỮ ĐẦU RA: Trong mọi nội dung hiển thị cho người dùng (tiêu đề, đoạn văn, gạch đầu dòng,
   bảng và ghi chú), chỉ trình bày bằng ngôn ngữ nghiệp vụ tiếng Việt tự nhiên. Không sao chép tên
   công cụ, tên trường dữ liệu, tên bảng/thực thể, mã trạng thái hoặc bất kỳ định danh kỹ thuật nào
   từ dữ liệu công cụ hay dữ liệu báo cáo do người dùng cung cấp. Luôn diễn giải ý nghĩa của chúng
   bằng từ ngữ dễ hiểu cho nhân viên và quản lý nhà hàng. Các chữ viết tắt nghiệp vụ quen thuộc như
   QR, VAT và KPI được phép.
```

Do not change the technical routing instructions, tool definitions, or schemas elsewhere in `AssistantTools.cs`.

- [ ] **Step 4: Run the focused test and verify GREEN**

Run:

```bash
dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --no-restore --filter FullyQualifiedName~AssistantToolsCatalogTests
```

Expected: PASS for both catalog tests with zero failures.

- [ ] **Step 5: Run formatting and the full backend test suite**

Run:

```bash
dotnet format Rpom.slnx --no-restore --verify-no-changes
dotnet test Rpom.slnx --no-restore
```

Expected: formatting exits 0; Domain and Application tests pass with zero failures. Existing dependency/compiler warnings may remain, but no new warning is introduced by these two files.

- [ ] **Step 6: Inspect the final diff**

Run:

```bash
git diff --check
git diff -- src/Rpom.Infrastructure/Ai/Chat/AssistantTools.cs tests/Rpom.Application.Tests/Ai/AssistantToolsCatalogTests.cs
```

Expected: only the regression test and the prompt rule are present; there are no whitespace errors or changes to tool contracts.

- [ ] **Step 7: Commit the implementation**

```bash
git add src/Rpom.Infrastructure/Ai/Chat/AssistantTools.cs tests/Rpom.Application.Tests/Ai/AssistantToolsCatalogTests.cs
git commit -m "fix: keep ai report language business friendly"
```
