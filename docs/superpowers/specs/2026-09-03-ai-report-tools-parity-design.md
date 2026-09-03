# AI Report Tools Parity Design

## Goal

The RPOM assistant must be able to retrieve every business value that the ERP reports can display, using dedicated read-only AI tools with precise filters. Users should be able to ask broad questions, target a specific business entity, request a breakdown, or ask for a visualization without pasting report JSON into the conversation.

The AI report tools are a separate read model. They must not change the existing ERP report behavior, API contracts, calculations, or frontend screens.

## Approved Boundary

This feature does not modify:

- handlers under `Rpom.Application/Reports`;
- endpoints under `/api/reports/**`;
- existing report request or response contracts;
- report calculations shown by the ERP;
- report API clients, types, tabs, or analysis buttons in NextERP;
- persisted business data or the database schema.

The feature adds dedicated application queries under an AI-owned namespace such as `Rpom.Application/Ai/ReportTools`. These queries read the same source tables and billing snapshots as the ERP reports but expose AI-specific filtering, summaries, breakdowns, pagination, and payload metadata.

Existing ERP reports remain the numerical reference used to verify parity. The assistant tools do not dispatch through, mutate, or extend the ERP report handlers.

## Current Gaps

The current assistant catalog does not have report parity:

- the revenue tool returns only revenue, bill count, average bill, and a daily series, while the ERP revenue report exposes more than thirty financial, payment, customer, operational, comparison, receive, and payment metrics;
- detailed revenue bills, nested item-sale details, category performance, and cash receive/payment documents have no equivalent AI report tool;
- shift results omit session identifiers, staff and time metadata, bill count, payment-method revenue, receives, and payments;
- item, top-seller, ingredient, and stock projections omit identifiers and other displayed fields;
- several filters supported by backend data are absent from tool schemas, so the model cannot reliably select them;
- ordinary chat tool calls therefore have less information than a one-off analysis request containing JSON from an ERP report tab.

## Architecture

The feature uses three layers:

1. **AI report queries** perform read-only database projections and deterministic aggregations.
2. **AI tool dispatcher branches** validate filters, authorize the caller, execute the dedicated query, and construct a bounded result envelope.
3. **Tool catalog and system prompt** teach the model which semantic tool to select, how to resolve aliases, and when to call another page or narrower filter.

Operational tools for live tickets, draft carts, kitchen order items, and payments remain separate. Report tools use closed/reporting snapshots where applicable and must not silently substitute live operational entities.

## Tool Catalog

### Revenue and Finance

#### `getRevenueSummary`

Returns scalar KPIs for a filtered period:

- total revenue, subtotal, discount, service charge, VAT, and rounding adjustment;
- average bill, revenue per guest, and revenue per hour;
- bill, guest, and item counts plus averages per bill;
- discounted bill count and all displayed discount rates/averages;
- cash, QR, total-paid amounts and payment rates;
- average payment count and paid-versus-revenue delta;
- average service duration, cancelled items, cancellation rate, refund amount, open tickets, and cancelled tickets;
- previous-period, same-weekday, and thirty-day benchmark values and percentages;
- total cash receives and total cash payments.

It does not return bill rows or time-series rows.

#### `getRevenueBreakdown`

Returns chartable revenue rows grouped by one requested dimension: `DAY`, `HOUR`, `COUNTER`, `AREA`, or `SHIFT`.

Every breakdown row retains the ERP fields for revenue, subtotal, discount, service charge, VAT, average bill, bill count, guests, cash, QR, paid amount, and average service duration. Time-series requests also expose current-period and comparable previous-period values.

#### `compareRevenuePeriods`

Accepts two explicit periods under the same optional business dimensions. It returns deterministic absolute and percentage differences for comparable revenue-summary measures. The assistant must not estimate comparison percentages in prose when this tool can calculate them.

#### `getRevenueBills`

Returns report-level billing rows and their full filtered summary. Rows include ticket identity, close time, table, area, counter, shift, waiter, closing staff, guest and item counts, subtotal, discount, service charge, VAT, total, paid amount, refund, status, cancellation reason, duration, and payment methods.

This tool reads billing/reporting snapshots. It is distinct from the live `getTicketOperations` tool.

#### `getCashDocuments`

Returns cash receive/payment documents and totals by direction and status. Rows include document identity and code, direction, document type, amount, party, description, drawer session, counter, status, document date, and creation metadata.

Cash receives and payments are not revenue. The tool description and system prompt must preserve that distinction.

#### `getShiftSessions`

Returns the full shift-report row for each drawer session: session, counter, shift, opening and closing staff, opening/closing times, opening cash, expected cash, actual cash, variance, bills, total revenue, cash revenue, QR revenue, receives, and payments.

### Sales by Item

#### `getItemSalesDetails`

Returns full report-level ticket item rows, including ticket context, item identity, unit, quantity, unit price, choice price, VAT rate, line subtotal, discount, total, and modifiers. It also returns the full filtered totals for bills, item lines, quantity, revenue, discount, and paid amount.

#### `getCategoryPerformance`

Returns category identity, category name, parent category, sold quantity, revenue, and discount.

#### `getItemPerformance`

Returns item identity, item code, item name, unit, sold quantity, revenue, discount, and bill count.

#### `getTopSellers`

Returns rank, item identity, item code, item name, quantity, revenue, and percentage of the selected total. Ranking is explicitly selected by `REVENUE` or `QUANTITY`.

#### `getTopOrderStaffByItem`

Returns the complete item identity and totals plus the ranked staff identity, name, quantity, and percentage for each item. It preserves the existing net-quantity rule: cancelled lines are excluded and refund quantities reduce the total.

### Inventory and Consumption

#### `getIngredientConsumption`

Returns ingredient identity and code, name, base unit, consumed quantity, current stock, and percentage used for the selected period.

#### `getStockAlerts`

Returns the fields available in the ERP stock-alert report: item identity/code/name, base-unit code/name, current quantity, threshold, calculated alert status, and last movement time. It uses the report-item-consumption permission.

#### `getStockLevel`

Remains a separate inventory tool because it exposes inventory-dashboard information governed by the inventory-view permission. Its result is expanded to retain item identity/code/name, base-unit code/name, current quantity, reserved quantity, threshold, last movement time, and update time.

The two stock tools must not be merged because their ERP authorization boundaries differ.

## Filter Model

Each tool declares only relevant filters, but the naming and interpretation are consistent.

### Common period and location filters

- `fromDate`, `toDate`;
- `counterId`, `counterSearch`;
- `areaId`, `areaSearch`;
- `shiftId`, `shiftSearch`.

### Entity target filters

- `ticketId`, `ticketCode`;
- `tableId`, `tableSearch`;
- `itemId`, `itemCode`, `itemSearch`;
- `categoryId`, `categorySearch`;
- `staffAccountId`, `staffSearch`;
- `cashDrawerSessionId`;
- `paymentMethodId`, `paymentMethodSearch`;
- `documentId`, `documentCode`, `documentTypeId`, `documentTypeSearch`.

The exact identifier is preferred when provided. A textual filter searches only the documented code/name fields. If exact and textual filters are both supplied, they are combined; a mismatch returns no rows instead of silently discarding one filter.

### State and value filters

- ticket, payment, drawer-session, or cash-document status where relevant;
- cash-document direction: receive or payment;
- ranking mode and top count;
- stock status such as normal, low, or out;
- minimum and maximum amount where relevant;
- grouping dimension for revenue breakdowns.

### Pagination

Detail/list tools accept `offset` and `limit`. `limit` is bounded from 1 to 200, with a default of 25. Rows use a deterministic business sort followed by a unique identifier so repeated pages are stable.

Aggregate summaries and breakdowns always represent the full filtered result, not only the returned page.

## Time Semantics

Every response identifies the time basis used:

- revenue and billing snapshots use the billing/ticket close date;
- cash documents use document date;
- shift sessions use their applicable opening or closing time as documented by the tool;
- ingredient consumption uses the posted stock-deduction movement time;
- stock level and stock alerts are current snapshots and return an `asOf` timestamp instead of pretending to support historical dates.

Relative Vietnamese expressions such as “hôm nay”, “tuần trước”, and “30 ngày gần đây” continue to be resolved to ISO dates before a tool call.

## Result Contract

All AI report tools use the bounded assistant envelope:

```json
{
  "resultId": "r1",
  "data": {
    "filtersApplied": {},
    "timeBasis": "...",
    "asOf": "...",
    "summary": {},
    "breakdowns": {},
    "rows": [],
    "returnedCount": 25,
    "totalCount": 120,
    "isTruncated": true,
    "nextOffset": 25
  }
}
```

Rules:

- field coverage is complete even though row count is bounded;
- `filtersApplied` records the normalized filters actually used;
- `summary` and `breakdowns` are calculated over all matching records;
- `rows` contains only the requested page and may be reduced further to respect the 16 KiB tool-payload limit;
- `isTruncated` is true whenever more matching rows exist;
- `nextOffset` is present only when another page exists;
- visualization must use full `breakdowns` or returned, non-truncated rows as allowed by the existing visualization-safety rules;
- the model must narrow filters or request another page rather than claiming that a truncated list is complete.

## Authorization

Every tool checks authorization before querying data. It uses the same permission boundary as the corresponding ERP capability:

- revenue summary, breakdown, comparison, and billing details: `report:revenue`;
- category, item, top-seller, order-staff, ingredient, and stock-alert reports: `report:item-consumption`;
- drawer-session report: `report:shift`;
- cash-document details: `cash_document:view`;
- inventory stock level: `inventory:view`.

The assistant endpoint permission alone never grants access to report data. Denied tool calls return a bounded authorization error and no partial data.

## Model Routing and Aliases

The system prompt describes business intent rather than requiring users to know tool names. It maps common Vietnamese aliases to the semantic tools, including:

- doanh thu, tiền bán hàng, tiền hàng, doanh số;
- hóa đơn, hoá đơn, bill, phiếu, ticket;
- giảm giá, chiết khấu;
- phí phục vụ, phí dịch vụ;
- phiếu thu, khoản thu, thu ngoài bán hàng;
- phiếu chi, khoản chi, chi tiền mặt;
- ca, phiên quỹ, bàn giao quỹ, lệch quỹ;
- món, mặt hàng, sản phẩm;
- nguyên liệu, tiêu hao;
- tồn kho, tồn hiện tại, tồn giữ chỗ, sắp hết, dưới ngưỡng.

When the user asks to draw or change a chart without supplying fresh rows, the assistant first calls the relevant data tool with filters recovered from conversation context, then calls `presentReport` using a valid result reference.

Questions about unsupported entities or measures must be rejected explicitly. The assistant must not substitute a loosely related metric merely because a tool exists.

## Error Behavior

- Invalid dates, ranges, enum values, pagination, or amounts return structured validation errors.
- No matching data is a successful empty result with the applied filters, not a query failure.
- Permission errors reveal only the required business permission and no data.
- Oversized summaries or breakdowns return the existing bounded payload error; row lists are reduced before this occurs.
- Query failures remain bounded and do not expose exception details or SQL.

## Verification

- Add focused query tests for every new AI read model and its meaningful filters.
- Add parity tests comparing AI results with the existing ERP report result for identical supported scopes, without changing the ERP handler.
- Add field-coverage tests so a displayed ERP field cannot be silently omitted from its AI contract.
- Add dispatcher tests for permissions, validation, pagination, truncation, empty results, and normalized filters.
- Add catalog and prompt tests for tool selection, aliases, time semantics, and the distinction between revenue and cash receives/payments.
- Add visualization routing tests confirming that requests for charts retrieve data first and reference only valid arrays.

No NextERP report regression is expected because no report frontend or endpoint contract changes.

## Non-goals

- Changing report formulas, filters, UI, exports, or existing report JSON.
- Adding write-capable assistant tools.
- Allowing the assistant to bypass ERP permissions.
- Returning unlimited database rows in one model call.
- Treating cash receives as sales revenue or cash payments as negative sales revenue.
- Replacing live operational tools with reporting snapshots.
- Adding historical stock reconstruction when the current system stores only current stock for this view.
