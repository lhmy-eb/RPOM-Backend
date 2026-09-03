# AI Data Ontology Prompt Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Complete the alias-routing work by giving the RPOM assistant an always-available entity, relationship, lifecycle, alias, and source-of-truth map for every data domain exposed by its 14 tools.

**Architecture:** Keep the existing alias capability contracts from commit `9e6e2f4`. Insert one compact `BẢN ĐỒ DỮ LIỆU RPOM` section into `BuildSystemPrompt` after date resolution and before intent classification, so the model understands the domain before routing. Do not change schemas, dispatch, queries, or external contracts.

**Tech Stack:** .NET 10, C# raw string literals, Azure chat-completion system prompt.

## Global Constraints

- Modify only `src/Rpom.Infrastructure/Ai/Chat/AssistantTools.cs` plus this plan document.
- Preserve all alias routing, response-state, visualization, report-analysis, date, and security rules already present.
- Entity names and state codes are internal reasoning vocabulary; normal user-facing output remains natural Vietnamese.
- Only catalogued tools grant data access; naming an entity in the ontology must not imply that it is retrievable.
- Do not add or change tools, schemas, query handlers, database structures, API responses, permissions, or frontend code.
- Do not add exact-prose prompt tests.

---

### Task 1: Embed the RPOM data ontology

**Files:**
- Modify: `src/Rpom.Infrastructure/Ai/Chat/AssistantTools.cs`
- Verify: `tests/Rpom.Application.Tests/Ai/AssistantToolsCatalogTests.cs`

**Interfaces:**
- Consumes: the current system prompt, existing semantic alias contracts, and the 14-tool catalog.
- Produces: the same `BuildSystemPrompt(DateTime today)` string with an ontology section inserted before routing rules.

- [x] **Step 1: Add the internal-name and retrieval boundary**

Start the ontology section with:

```text
BẢN ĐỒ DỮ LIỆU RPOM — dùng nội bộ để suy luận:
- Tên entity và mã state dưới đây chỉ dùng để hiểu dữ liệu/chọn tool; khi trả lời phải dịch sang tiếng Việt nghiệp vụ.
- Biết một entity không có nghĩa là truy xuất được nó; chỉ data tool trong catalog mới được lấy số liệu thực tế.
```

- [x] **Step 2: Add the core relationship and lifecycle map**

Encode these compact facts:

```text
Counter 1-N Area 1-N Table; Ticket snapshots Counter/Area and references its operating table.
Table: AVAILABLE ↔ OCCUPIED; reservation display is derived, never a stored Table state.
Ticket owns Orders and TicketPaymentDetails: OPEN → CLOSED after settlement or OPEN → CANCELLED; both terminal.
Order is one send round: DRAFT → SENT → PROCESSING → DONE; unused DRAFT → DELETED.
CartItem exists only in DRAFT; Send Kitchen copies it to OrderItem and removes the CartItem.
OrderItem: PENDING → PROCESSING → READY → DONE; only PENDING → CANCELLED.
A refund is a new negative OrderItem linked by OriginalOrderItemId, not cancellation of the original.
TicketItemSum is a status-less live aggregation recomputed from OrderItems.
TicketPaymentDetail: PENDING → SUCCESS/CANCELLED; SUCCESS → DELETED; Ticket.PaidAmount sums SUCCESS rows.
Ticket close creates one immutable TicketInvoice; its TicketInvoiceLines copy TicketItemSum buckets.
StockMovement is append-only history; PENDING → PROCESSING creates DEDUCT; ItemStock is the current-balance cache.
CashDrawerSession belongs to Counter + Shift and follows OPEN → CLOSED; variance is finalized at close.
EInvoice is distinct from Ticket and TicketInvoice and has no current data tool.
```

- [x] **Step 3: Add business aliases and source-of-truth mapping**

Encode these internal mappings without changing the tool descriptions:

```text
phiếu/bill/hóa đơn số N → Ticket; giỏ nháp → CartItem; món bếp → OrderItem;
hóa đơn/bán hàng đã chốt → TicketInvoice; dòng món đã chốt → TicketInvoiceLine;
lần thanh toán → TicketPaymentDetail; tồn hiện tại → ItemStock;
biến động/tiêu hao → StockMovement; phiên/lệch quỹ → CashDrawerSession; hóa đơn điện tử → EInvoice.

Revenue/comparison → TicketInvoice; top/item performance → TicketInvoiceLine;
top ordering staff → closed-ticket OrderItem + Order creator; ticket operations → Ticket;
cart operations → DRAFT CartItem; kitchen operations → OrderItem; payment operations → TicketPaymentDetail;
stock → ItemStock; consumption → DEDUCT StockMovement; cash variance → closed CashDrawerSession.
```

- [x] **Step 4: Run focused structural verification**

Run:

```bash
dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj \
  --no-restore \
  --filter FullyQualifiedName~AssistantToolsCatalogTests
```

Expected: PASS with the same 14 unique tools and unchanged JSON parameter schemas.

- [x] **Step 5: Review and commit**

Run `git diff --check`; confirm only `AssistantTools.cs` and this plan changed. Commit:

```bash
git add src/Rpom.Infrastructure/Ai/Chat/AssistantTools.cs \
  docs/superpowers/plans/2026-09-03-ai-data-ontology-prompt.md
git commit -m "fix(ai): teach the prompt RPOM data ontology"
```
