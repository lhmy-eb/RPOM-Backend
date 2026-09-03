# AI Intent Alias Routing Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make the existing RPOM assistant route varied Vietnamese/English business phrasing to the correct one of its 14 tools and respond honestly when data is empty, forbidden, unavailable, failed, or outside scope.

**Architecture:** Keep routing model-driven. Encode a capability contract in each tool description and a three-way intent hierarchy, ambiguity rules, and response-state policy in the system prompt. Preserve every existing tool schema, dispatcher, query, permission, API, and frontend contract.

**Tech Stack:** .NET 10, C# raw string literals, Azure chat-completion tool definitions.

## Global Constraints

- Modify only `src/Rpom.Infrastructure/Ai/Chat/AssistantTools.cs` plus this plan document.
- Keep all 14 tool names and JSON parameter schemas unchanged.
- Do not add a regex router, deterministic classifier, data tool, query, frontend change, or write-capable AI action.
- Preserve existing Vietnamese date, business-language, visualization-grounding, direct-report, and prompt-injection rules.
- Do not add brittle tests that assert exact prompt prose.

---

### Task 1: Add semantic capability contracts and routing policy

**Files:**
- Modify: `src/Rpom.Infrastructure/Ai/Chat/AssistantTools.cs`
- Verify: `tests/Rpom.Application.Tests/Ai/AssistantToolsCatalogTests.cs`

**Interfaces:**
- Consumes: natural-language USER messages and the current conversation transcript supplied by `AgentService`.
- Produces: unchanged `AssistantTools.Defs` schemas plus an enriched `BuildSystemPrompt(DateTime today)` routing contract.

- [x] **Step 1: Expand all tool descriptions without changing schemas**

For each tool description, state its aliases, returned business data, and exclusion boundary:

```text
getSalesByPeriod: doanh thu/tổng bán/tiền bán/số lượng hóa đơn/trung bình hóa đơn; aggregate only, not one ticket or payment attempt.
getTopSellers: top/bán chạy/bán nhiều/món phổ biến; ranking only.
compareSalesPeriods: so sánh/tăng giảm/kỳ này với kỳ trước; exactly two periods.
analyzeItemPerformance: món chậm/ế/hiệu suất/doanh thu/giảm giá từng món; closed invoice snapshots, not live kitchen.
getStockLevel: tồn/còn bao nhiêu/trong kho/sắp hết/hết hàng; current stock, not consumption.
getIngredientConsumption: tiêu hao/đã dùng/xuất dùng/hao nguyên liệu; usage, not stock alone.
getCashVariance: lệch quỹ/thừa thiếu tiền/đối soát/bàn giao ca; closed cash sessions, not payment details.
getTopOrderStaffByItem: ai tạo/order món nhiều nhất; order creator, not generic staff revenue.
getTicketOperations: phiếu/bill/hóa đơn số N/ticket/TicketId plus ticket subtotal, discount, service charge, VAT, total, paid, outstanding; not electronic invoice.
getCartOperations: giỏ nháp/draft/chưa gửi bếp.
getOrderItemOperations: đang nấu/chờ bếp/ra món/rush/trễ/hủy-hoàn món live; not closed item sales.
getPaymentOperations: thanh toán/giao dịch/QR/tiền mặt/công nợ/pending/cancelled payment; not whole-ticket summary.
explainConcept: quy trình/business rule/tại sao/cách xử lý/hướng dẫn/quy định; knowledge only, never actual figures.
presentReport: chart/biểu đồ/bảng/KPI; presentation only after current-turn grounded data.
```

- [x] **Step 2: Replace the single-line routing map with a three-way classification hierarchy**

Add this decision order before detailed tool selection:

```text
1. Số liệu/trạng thái/bản ghi thực tế của RPOM → gọi data tool phù hợp; không dùng trí nhớ hoặc explainConcept để trả số.
2. Quy trình/quy định/business rule/cách xử lý → gọi explainConcept.
3. Ngoài RPOM → từ chối lịch sự và nêu đúng phạm vi hỗ trợ.
```

Allow multiple tools for mixed questions, and retain the detailed tool mapping using the aliases from Step 1.

- [x] **Step 3: Add ambiguity rules**

Add explicit rules:

```text
“hóa đơn số 68” / “bill 68” / “phiếu 68” / “ticket 68” / “TicketId 68” → getTicketOperations(ticketId=68).
“hôm nay có bao nhiêu hóa đơn?” → getSalesByPeriod.
“hóa đơn điện tử” is never a ticket alias: actual lookup is unsupported; process questions use explainConcept.
doanh thu versus payment records; stock versus consumption; cancelled ticket versus payment versus dish;
closed item ranking versus live kitchen; ticket financial summary versus individual payment attempts.
```

Require extracting explicit IDs/dates/statuses/names and reusing unambiguous prior context. Ask one concise clarification only when materially different interpretations remain.

- [x] **Step 4: Add the response-state policy**

Teach the model to distinguish:

```text
data returned → answer only from it;
empty result → no data matched the conditions;
permission denied → user lacks permission;
in-domain data with no tool → assistant cannot currently retrieve it, not “the database has none”;
RAG no match → knowledge base lacks the information;
tool failure → temporarily cannot retrieve;
outside RPOM → decline with scope.
```

- [x] **Step 5: Run focused structural verification**

Run:

```bash
dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj \
  --no-restore \
  --filter FullyQualifiedName~AssistantToolsCatalogTests
```

Expected: the catalog still contains 14 unique tools with unchanged bounded schemas and the test passes.

- [x] **Step 6: Inspect and commit the targeted change**

Run `git diff --check`, confirm only the plan and `AssistantTools.cs` changed, then commit:

```bash
git add src/Rpom.Infrastructure/Ai/Chat/AssistantTools.cs \
  docs/superpowers/plans/2026-09-03-ai-intent-alias-routing.md
git commit -m "fix(ai): broaden intent alias routing"
```
