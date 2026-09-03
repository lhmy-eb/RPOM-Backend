# AI Data Ontology Prompt Design

## Goal

Give the RPOM assistant a compact, always-available mental model of the entities exposed through its 14 tools. The model must understand business aliases, relationships, creation events, lifecycles, and sources of truth before it chooses a tool, while continuing to answer users in natural Vietnamese rather than leaking technical identifiers.

## Scope

Embed the ontology directly in `AssistantTools.BuildSystemPrompt`. Cover only entities needed to interpret the current tool catalog:

- Restaurant hierarchy used by operational filters.
- Ticket, order, cart, kitchen-item, payment, and closed-invoice data.
- Current stock, inventory movement, and cash-drawer data.
- The electronic-invoice boundary needed to avoid confusing it with a ticket or closed sales snapshot.

Detailed rules for menu setup, pricing configuration, reservations, access control, scheduling, printing, and electronic-invoice publication remain outside this ontology. Process questions in those domains continue through `explainConcept`; actual data remains unavailable when no data tool exists.

## Placement and Priority

Add one `BẢN ĐỒ DỮ LIỆU RPOM` section after the current-date rules and before intent classification. This ordering gives the model entity meaning before it applies alias routing.

The existing highest-priority output-language rule remains unchanged: entity names and state codes are internal reasoning vocabulary. User-facing responses translate them into natural business Vietnamese unless a future explicitly authorized developer-facing mode says otherwise.

## Core Relationship Graph

```text
Counter → Area → Table
                   └─ Ticket
                       ├─ Order
                       │   ├─ CartItem
                       │   └─ OrderItem
                       ├─ TicketItemSum
                       ├─ TicketPaymentDetail
                       └─ close
                           └─ TicketInvoice
                               └─ TicketInvoiceLine

Item ├─ ItemStock
     └─ StockMovement history

Counter + Shift ── CashDrawerSession ── Ticket
```

The graph communicates ownership and data flow, not database cascade behavior or complete schema cardinality.

## Entity Semantics and Lifecycles

### Restaurant context

- `Counter` is a service counter and the top of the operational location hierarchy.
- One `Counter` has many `Area` rows; one `Area` has many `Table` rows.
- A `Ticket` snapshots its `CounterId` and `AreaId` and references its operating table.
- `Table.Status` is only `AVAILABLE` or `OCCUPIED`. A reservation indication shown on the floor plan is derived and is not a stored `Table` state.

### Ticket and ordering

- `Ticket` is the central sale/guest-check entity. It owns orders and payment details and carries the current financial totals.
- `Ticket.Status`: `OPEN → CLOSED` after full settlement, or `OPEN → CANCELLED` with a cancellation reason. `CLOSED` and `CANCELLED` are terminal.
- `Order` is one ordering/send-to-kitchen round within a ticket.
- `Order.Status`: `DRAFT → SENT → PROCESSING → DONE`; an unused draft may become `DELETED`. `DONE` and `DELETED` are terminal.
- `CartItem` is a mutable line belonging to a `DRAFT` order. It has no independent status. Sending to the kitchen copies the selected line into an `OrderItem`, then removes that `CartItem`.
- `OrderItem` is the sent line and owns the live kitchen lifecycle: `PENDING → PROCESSING → READY → DONE`. Only `PENDING` may become `CANCELLED`.
- A damaged/returned dish is represented by a new negative-quantity `OrderItem` whose `OriginalOrderItemId` points to the original positive line. It is not represented by changing the original line to `CANCELLED`.
- `TicketItemSum` is a recomputed live aggregation of order items by their pricing/tax/discount signature. It feeds bill display, printing, and close-time invoice-line creation. It has no status.

### Payment and closed sales

- One `Ticket` may have many `TicketPaymentDetail` rows; each row is one payment attempt/event.
- `TicketPaymentDetail.Status`: `PENDING → SUCCESS` or `PENDING → CANCELLED`; a successful cash payment may later become `DELETED` for audit-preserving removal. `CANCELLED` and `DELETED` are terminal.
- `Ticket.PaidAmount` is derived from successful payment rows; outstanding amount is the non-negative difference between ticket total and paid amount.
- `TicketInvoice` is an immutable one-to-one snapshot created exactly once when a ticket closes. It is the source for finalized sales reporting.
- Each `TicketInvoiceLine` is an immutable close-time copy of one `TicketItemSum` bucket and is the source for finalized item sales, discounts, quantities, and revenue.
- `EInvoice` is the electronic-invoice publication/request entity. It is distinct from both the live `Ticket` and the internal immutable `TicketInvoice`. No current assistant data tool retrieves `EInvoice` records.

### Inventory and cash drawer

- `StockMovement` is the append-only inventory ledger and historical source of truth. Movement types include `STOCK_IN`, `ADJUST_IN`, `ADJUST_OUT`, `DEDUCT`, and `RETURN_IN`.
- Moving a kitchen item from `PENDING` to `PROCESSING` creates `DEDUCT` movements for its consumed ingredients. Those ledger rows remain immutable.
- `ItemStock` is the materialized current balance for a stockable item and is updated in the same transaction as the ledger. It is the fast-read source for current-stock questions, while `StockMovement` is the source for historical consumption.
- `CashDrawerSession` belongs to one counter and one work shift. It follows `OPEN → CLOSED`; variance is computed at close from actual closing cash minus expected closing cash.

## Internal Alias Glossary

| Business language | Internal entity meaning |
|---|---|
| phiếu, bill, hóa đơn số N, ticket | `Ticket` |
| đợt gọi món, đợt gửi bếp | `Order` |
| giỏ nháp, món chưa gửi | `CartItem` |
| món bếp, món đang nấu, món đã gửi | `OrderItem` |
| dòng tổng hợp hiện trên phiếu | `TicketItemSum` |
| lần thanh toán, giao dịch của phiếu | `TicketPaymentDetail` |
| hóa đơn/bán hàng đã chốt | `TicketInvoice` |
| dòng món đã chốt dùng cho báo cáo | `TicketInvoiceLine` |
| tồn hiện tại | `ItemStock` |
| biến động kho, nhập/xuất/tiêu hao | `StockMovement` |
| phiên quỹ, mở/đóng quỹ, lệch quỹ | `CashDrawerSession` |
| hóa đơn điện tử | `EInvoice`, currently not data-tool accessible |

## Tool Source-of-Truth Map

| Tool | Primary source understood by the model |
|---|---|
| `getSalesByPeriod`, `compareSalesPeriods` | `TicketInvoice`; successful payment rows supplement payment breakdowns |
| `getTopSellers`, `analyzeItemPerformance` | `TicketInvoiceLine` joined to its closed invoice |
| `getTopOrderStaffByItem` | `OrderItem` plus order creator, restricted to closed tickets |
| `getTicketOperations` | `Ticket` and its current operational/financial state |
| `getCartOperations` | `CartItem` belonging to `DRAFT` orders |
| `getOrderItemOperations` | live/historical `OrderItem` lifecycle records |
| `getPaymentOperations` | `TicketPaymentDetail` |
| `getStockLevel` | `ItemStock` |
| `getIngredientConsumption` | `StockMovement` rows of type `DEDUCT` |
| `getCashVariance` | closed `CashDrawerSession` rows |
| `explainConcept` | restaurant knowledge, not entity data |
| `presentReport` | no source; presentation-only |

## Prompt Constraints

- Keep the ontology declarative and compact; do not paste database columns or complete class definitions.
- State transitions describe allowed business meaning, not authorization rules or handler implementation details.
- The ontology informs routing but does not override tool descriptions, permissions, date filters, bounded payloads, or current-turn visualization grounding.
- The model must not infer access to an entity merely because the ontology names it. Only catalogued data tools grant retrieval capability.
- Actual figures still require a data tool; process explanations still require `explainConcept`.

## Backend Changes

Modify only `src/Rpom.Infrastructure/Ai/Chat/AssistantTools.cs` by inserting the ontology section into the raw system-prompt string. Do not change tool schemas, dispatchers, query handlers, domain entities, database schema, API responses, or frontend code.

## Verification

- Run the focused `AssistantToolsCatalogTests` to prove the 14-tool catalog and schemas remain valid.
- Inspect the generated prompt for every scoped entity, lifecycle, source-of-truth distinction, and the internal-only naming rule.
- Do not add exact-prose tests that make harmless wording changes fail.

## Non-goals

- Teaching the model the complete RPOM database schema.
- Adding tool access for `EInvoice`, reservations, access control, scheduling, printing, or configuration.
- Replacing RAG business-rule retrieval with an ever-growing system prompt.
- Exposing technical entity or state names in normal user-facing responses.
