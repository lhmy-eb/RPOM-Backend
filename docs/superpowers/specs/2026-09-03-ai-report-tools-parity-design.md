# AI Report Tools Parity Design

## Goal

The RPOM assistant must be able to retrieve every business value that the ERP reports can display, using dedicated read-only AI tools with precise filters. Users should be able to ask broad questions, target a specific business entity, request a breakdown, or ask for a visualization without pasting report JSON into the conversation.

The AI report tools are a separate tool and payload layer. They must not change the existing ERP report behavior, API contracts, calculations, or frontend screens. Report values are obtained by dispatching the existing report queries through `ISender`; the AI layer must not reimplement their financial projections.

## Approved Boundary

This feature does not modify:

- handlers under `Rpom.Application/Reports`;
- endpoints under `/api/reports/**`;
- existing report request or response contracts;
- report calculations shown by the ERP;
- report API clients, types, tabs, or analysis buttons in NextERP;
- persisted business data or the database schema.

The feature adds AI-owned tool adapters, filter resolution, and payload shaping under a namespace such as `Rpom.Infrastructure/Ai/Chat/ReportTools`. Each adapter invokes the existing application query through `ISender`, then reshapes its response into an AI-specific bounded contract.

The adapters do not mutate or extend ERP report handlers. Reusing their public query/response contracts keeps discount, service charge, VAT, rounding, payment, and comparison calculations on one implementation path.

## Current Gaps

The current assistant catalog does not have report parity:

- the revenue tool returns only revenue, bill count, average bill, and a daily series, while the ERP revenue report exposes more than thirty financial, payment, customer, operational, comparison, receive, and payment metrics;
- detailed revenue bills, nested item-sale details, category performance, and cash receive/payment documents have no equivalent AI report tool;
- shift results omit session identifiers, staff and time metadata, bill count, payment-method revenue, receives, and payments;
- item, top-seller, ingredient, and stock projections omit identifiers and other displayed fields;
- several filters supported by backend data are absent from tool schemas, so the model cannot reliably select them;
- ordinary chat tool calls therefore have less information than a one-off analysis request containing JSON from an ERP report tab.

## Architecture

The feature uses four layers:

1. **AI filter resolver** converts human-facing codes/names into an unambiguous identifier before report dispatch. It may query lookup/master data, but it does not calculate report values.
2. **AI report adapters** call the existing report or read query through `ISender` and map every authoritative response field into a bounded AI result.
3. **AI tool dispatcher branches** validate arguments, authorize the caller, invoke the adapter, and cache renderable result arrays.
4. **Tool catalog and system prompt** teach the model which semantic tool to select, how to resolve aliases, and when to request another page or narrower filter.

An adapter may filter an existing unpaged response by an additional exact identifier or resolved code/name. It must never apply an AI-only filter after `DetailedRevenueReport` or `ItemSalesDetail` has paged its database query; doing so could omit matching rows and corrupt full-set summaries. A filter that cannot be expressed safely before paging is not declared on that tool and is routed to an existing target-capable tool instead.

Operational tools for live tickets, draft carts, kitchen order items, and payments remain separate. Report tools use closed/reporting snapshots where applicable and must not silently substitute live operational entities.

## Alternatives Considered

### Duplicate AI read models — rejected

Writing new database projections for all ten report families would duplicate the rules already implemented by `RevenueReport`, `DetailedRevenueReport`, `ItemSalesDetail`, `CategoryReport`, `ItemReport`, `TopSellerReport`, `ShiftReport`, `StockAlertReport`, `IngredientConsumption`, and `TopOrderStaffByItemReport`. That creates a direct drift risk for discount, service charge, VAT, rounding, refund, and time-boundary behavior.

### Dedicated tool adapters over existing handlers — selected

The AI contracts and routing remain fully separate from ERP endpoints and frontend reports, while the numerical source stays the existing application handler. This satisfies the approved isolation boundary without duplicating business calculations.

### Extend ERP report handlers with AI filters — rejected

Adding AI-only parameters to ERP report queries would couple the two contracts and violate the approved boundary. The AI layer instead resolves supported human references to existing IDs, safely narrows unpaged results, or routes target questions to another existing handler that already supports the target.

### One universal report tool — rejected

A single schema containing every filter and response family would make tool selection ambiguous, inflate payloads, and make authorization harder to reason about. Tools remain grouped by business meaning and data grain.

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

It does not return bill rows or time-series rows. Optional `compareFromDate` and `compareToDate` parameters make the adapter invoke the same `RevenueReport.Query` for a second explicit period and return deterministic absolute and percentage deltas. Without those parameters, the existing previous-period, same-weekday, and thirty-day benchmarks are returned unchanged.

#### `getRevenueBreakdown`

Returns one chartable series selected by `seriesType`:

- `BREAKDOWN` maps `RevenueReport.Response.Breakdown` and accepts `AUTO`, `DAY`, `HOUR`, `COUNTER`, `AREA`, or `SHIFT`;
- `CURRENT_VS_PREVIOUS` maps `RevenueReport.Response.RevenueTrend` and accepts `AUTO`, `DAY`, `WEEK`, `MONTH`, or `YEAR`.

Every breakdown row retains the ERP fields for revenue, subtotal, discount, service charge, VAT, average bill, bill count, guests, cash, QR, paid amount, and average service duration. Time-series requests also expose current-period and comparable previous-period values.

`AUTO` is the default for an ordinary time-based chart request. The adapter first obtains the existing day result, then deterministically rolls it up from day to week, month, or year only when necessary to fit a complete series inside the payload limit. Roll-up sums additive money/count fields and recomputes averages from their source totals; it does not recalculate invoice pricing. The result returns both `requestedGroupBy` and `effectiveGroupBy`. An explicitly requested fine-grained grouping is never silently changed; it is paged when it cannot fit, and the assistant must narrow the period or use `AUTO` before drawing a single complete chart.

#### `getRevenueBills`

Returns report-level billing rows and their full filtered summary. Rows include ticket identity, close time, table, area, counter, shift, waiter, closing staff, guest and item counts, subtotal, discount, service charge, VAT, total, paid amount, refund, status, cancellation reason, duration, and payment methods.

This tool reads billing/reporting snapshots. It is distinct from the live `getTicketOperations` tool.

#### `getCashDocuments`

Returns cash receive/payment documents and totals by direction and status. Rows include document identity and code, direction, document type, amount, party, description, drawer session, counter, status, and creation time. The applied date range remains visible in `filtersApplied`; the existing response does not expose `DocumentDate` as a row field.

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

## Existing Tool Migration

The model must see only one tool for each intent. Old overlapping names are removed from both the catalog and dispatcher instead of being retained as executable aliases.

| Current tool | Decision | Replacement |
|---|---|---|
| `getSalesByPeriod` | Remove | `getRevenueSummary` for KPIs; `getRevenueBreakdown` for series/groups |
| `compareSalesPeriods` | Remove | `getRevenueSummary` with optional explicit comparison period |
| `analyzeItemPerformance` | Remove | `getItemPerformance` |
| `getCashVariance` | Remove | `getShiftSessions` |
| `getTopSellers` | Keep name | Replace its projection with the report adapter and complete field contract |
| `getIngredientConsumption` | Keep name | Replace its projection with the report adapter and complete field contract |
| `getTopOrderStaffByItem` | Keep name | Replace its projection with the report adapter and complete field contract |
| `getStockLevel` | Keep name | Continue wrapping `GetStockDashboard.Query`, retaining every response field |
| `getTicketOperations`, `getCartOperations`, `getOrderItemOperations`, `getPaymentOperations` | Keep unchanged | None; these remain live operational tools |
| `explainConcept`, `presentReport` | Keep unchanged | None |

New names are added for `getRevenueBills`, `getCashDocuments`, `getItemSalesDetails`, `getCategoryPerformance`, and `getStockAlerts`. Persisted historical tool output is display-only and is not re-executed, so runtime aliases for removed tool names are unnecessary and would reduce routing accuracy.

## Filter Model

Each tool declares only filters that can be applied safely before an existing paged handler or over the complete result of an existing unpaged handler.

| Tool | Declared filters |
|---|---|
| `getRevenueSummary` | `fromDate`, `toDate`, `counterId/counterSearch`, `areaId/areaSearch`, `shiftId/shiftSearch`, optional `compareFromDate`, `compareToDate` |
| `getRevenueBreakdown` | revenue-summary scope (without comparison dates) plus `seriesType`, `groupBy`, `pageNumber`, `pageSize` |
| `getRevenueBills` | `fromDate`, `toDate`, counter, area, shift, `pageNumber`, `pageSize` |
| `getCashDocuments` | dates, counter, `cashDrawerSessionId`, `direction`, `status`, `documentId`, `documentCode`, `documentTypeId/documentTypeSearch`, `partySearch`, `minAmount`, `maxAmount`, paging |
| `getShiftSessions` | dates, counter, shift, `cashDrawerSessionId`, `staffSearch`, paging |
| `getItemSalesDetails` | dates, counter, area, `ticketId/ticketCode`, paging |
| `getCategoryPerformance` | dates, counter, area, `categoryId/categorySearch`, paging |
| `getItemPerformance` | dates, counter, area, `categoryId/categorySearch`, `itemId/itemCode/itemSearch`, paging |
| `getTopSellers` | dates, counter, area, `topN`, `by` |
| `getTopOrderStaffByItem` | dates, counter, area, `itemId/itemCode/itemSearch`, paging |
| `getIngredientConsumption` | dates, `itemId/itemCode/itemSearch`, paging; no counter or area because stock is restaurant-wide |
| `getStockAlerts` | `itemId/itemCode/itemSearch`, `stockStatus`, paging; no historical dates |
| `getStockLevel` | `itemId/itemCode/itemSearch`, `lowOnly`, paging; no historical dates |

The exact identifier is preferred when supplied. A code/name resolver must return one unambiguous ID before report dispatch. Multiple matches return a structured ambiguity result with bounded candidates; the adapter never picks the first match silently. If exact and textual filters are both supplied, they are combined, and a mismatch returns an empty result.

A ticket-specific revenue question is routed to `getTicketOperations`, while a ticket-specific closed item breakdown is routed to `getItemSalesDetails`. `getRevenueBills` deliberately does not advertise a ticket filter because `DetailedRevenueReport` pages before returning rows and has no ticket predicate.

Detail/list tools use `pageNumber` and `pageSize`, matching the existing paged reports. `pageSize` is bounded from 1 to 200, with a default of 25. Unpaged report responses are paged by the adapter only after all safe filters have been applied to the complete result. Rows use the report's business order plus a unique identifier tie-breaker where the existing response provides one.

Aggregate summaries always represent the full filtered result, not only the returned page. A pageable breakdown represents the requested grouping and reports whether more groups remain.

## Time Semantics

For every report-backed tool, the adapter constructs the existing `ReportFilter` from bare ISO calendar dates and passes it downstream unchanged. The existing handler remains solely responsible for calling `ReportFilter.ResolveFromDate`, `ResolveToDate`, `ResolveFrom`, and `ResolveTo`. The AI layer must not recreate UTC boundaries or call `DateTime` start/end-of-day helpers. This preserves the fixed Vietnamese business-day boundary, including sales between local midnight and 07:00.

Every response identifies the time basis used:

- revenue and billing snapshots use the billing/ticket close date;
- cash documents use `DocumentDate`, represented as a `DateOnly` range by the existing query;
- shift sessions include only closed sessions and filter by close time;
- ingredient consumption uses the posted stock-deduction movement time;
- stock level and stock alerts are current snapshots and return an `asOf` timestamp instead of pretending to support historical dates.

Relative Vietnamese expressions such as “hôm nay”, “tuần trước”, and “30 ngày gần đây” continue to be resolved to ISO dates before a tool call.

## Result Contract

The existing `AssistantToolPayloadData` and `AssistantToolPayload.Create` contract remain unchanged for current operational tools. The feature adds a separate `AssistantReportToolPayload` builder for the new report adapters; this explicitly avoids a constructor and JSON-contract change across existing tools.

AI report tools use this additive bounded envelope:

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
    "pageNumber": 1,
    "pageSize": 25,
    "returnedCount": 25,
    "totalCount": 120,
    "isTruncated": true,
    "nextPageNumber": 2
  }
}
```

Rules:

- field coverage is complete even though row count is bounded;
- `filtersApplied` records the normalized filters actually used;
- `summary` is calculated over all matching records;
- `breakdowns` contains only bounded, complete categorical breakdowns and never stores an unbounded daily series;
- chartable grouped/time-series data is returned in `rows`, with `requestedGroupBy` and `effectiveGroupBy` in metadata;
- `rows` contains exactly the requested page; the adapter never shortens an already-paged source result because that could skip records on the next page;
- `isTruncated` is true whenever more matching rows exist;
- `nextPageNumber` is present only when another page exists;
- visualization must use full `breakdowns` or returned, non-truncated rows as allowed by the existing visualization-safety rules;
- the model must narrow filters or request another page rather than claiming that a truncated list is complete.

### Payload overflow strategy

`PayloadTooLarge` must not be the normal result of a valid long-period revenue question.

1. `getRevenueSummary` discards the source report's row collections and returns scalar KPIs only, so its fixed summary remains below the 16 KiB cap.
2. `getRevenueBreakdown` serializes the complete requested series. For `AUTO`, it rolls day rows up to week, month, then year until the complete series fits; it never drops points silently.
3. For an explicit grouping, the requested grain is preserved and rows are paged. A truncated page is not eligible to be presented as a complete chart.
4. List/detail tools use conservative tool-specific default and maximum page sizes. They never shorten a page after the existing handler has applied `Skip/Take`.
5. If a requested page is too wide, the tool returns `page_too_large` with a smaller suggested page size and instructs the model to restart from page 1 with that stable size. This avoids gaps or overlaps caused by changing page size mid-sequence.
6. Only a fixed summary or a single indivisible row exceeding the cap produces `payload_too_large`.

## Authorization

Every tool checks authorization before querying data. It uses the same permission boundary as the corresponding ERP capability:

- revenue summary, breakdown, and billing details: `report:revenue`;
- category, item, top-seller, order-staff, ingredient, and stock-alert reports: `report:item_consumption`;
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
- An oversized explicit page returns `page_too_large` with a retry size; `AUTO` revenue grouping rolls up before this point.
- An indivisible row or fixed summary that still exceeds 16 KiB returns `payload_too_large`.
- Query failures remain bounded and do not expose exception details or SQL.

## Authoritative Field Coverage

The compiled application response records, not prose or frontend copies, are authoritative. The following mapping defines where every source property must appear. A public property added to one of these records without a mapping must fail the coverage test.

| Source response | AI destination | Authoritative members |
|---|---|---|
| `RevenueReport.Response` | `getRevenueSummary.summary` | `TotalRevenue`, `TotalSubtotal`, `TotalDiscount`, `TotalServiceCharge`, `TotalVat`, `TotalRoundingAdjustment`, `AverageBill`, `RevenuePerGuest`, `RevenuePerHour`, `BillCount`, `TotalGuests`, `TotalItemsSold`, `AverageItemsPerBill`, `AverageGuestsPerBill`, `DiscountedBillCount`, `DiscountRate`, `AverageDiscountPerDiscountedBill`, `TotalDiscountPercent`, `CashAmount`, `QrAmount`, `CashRate`, `QrRate`, `TotalPaidAmount`, `AveragePaymentCountPerBill`, `PaidVsRevenueDelta`, `AverageServiceDurationMinutes`, `CancelledItemCount`, `CancellationRate`, `RefundAmount`, `OpenTicketCount`, `CancelledTicketCount`, `PrevPeriodRevenue`, `PrevPeriodChangePct`, `SameDowLastWeekRevenue`, `SameDowChangePct`, `ThirtyDayAvgRevenue`, `VsThirtyDayAvgPct`, `TotalReceive`, `TotalPayment` |
| `RevenueReport.Response.Breakdown` / `BreakdownRow` | `getRevenueBreakdown.rows` | `Label`, `TotalRevenue`, `TotalSubtotal`, `TotalDiscount`, `TotalServiceCharge`, `TotalVat`, `AverageBill`, `BillCount`, `TotalGuests`, `CashAmount`, `QrAmount`, `TotalPaidAmount`, `AverageServiceDurationMinutes` |
| `RevenueReport.Response.RevenueTrend` / `TrendPoint` | `getRevenueBreakdown.rows` in trend mode | `Label`, `CurrentRevenue`, `PreviousRevenue` |
| `DetailedRevenueReport.Response` | `getRevenueBills` | `Bills` to rows; `Summary` to summary; `PageNumber`, `PageSize`, `TotalCount` to pagination metadata |
| `DetailedRevenueReport.BillRow` | `getRevenueBills.rows` | `RowNumber`, `TicketId`, `TicketCode`, `ClosedAt`, `TableCode`, `AreaName`, `CounterName`, `ShiftName`, `WaiterName`, `ClosedByName`, `GuestCount`, `ItemCount`, `Subtotal`, `DiscountAmount`, `ServiceChargeAmount`, `VatAmount`, `TotalAmount`, `PaidAmount`, `RefundAmount`, `Status`, `CancellationReason`, `DurationMinutes`, `PaymentMethods` |
| `DetailedRevenueReport.SummaryRow` | `getRevenueBills.summary` | `TotalBills`, `TotalRevenue`, `TotalDiscount`, `TotalPaid`, `AverageBill` |
| `ItemSalesDetail.Response` | `getItemSalesDetails` | `Bills` to rows; `Summary` to summary; `PageNumber`, `PageSize`, `TotalCount` to pagination metadata |
| `ItemSalesDetail.BillWithItems` | `getItemSalesDetails.rows` | `RowNumber`, `TicketId`, `TicketCode`, `ClosedAt`, `TableCode`, `AreaName`, `WaiterName`, `GuestCount`, `Subtotal`, `DiscountAmount`, `ServiceChargeAmount`, `TotalAmount`, `PaidAmount`, `Status`, `Items` |
| `ItemSalesDetail.BillItemRow` | nested item rows | `RowNumber`, `ItemCode`, `ItemName`, `UomCode`, `Quantity`, `UnitPrice`, `ChoicePricePerUnit`, `VatPercent`, `LineSubtotal`, `DiscountAmount`, `TotalAmount`, `Modifiers` |
| `ItemSalesDetail.SummaryRow` | `getItemSalesDetails.summary` | `TotalBills`, `TotalItems`, `TotalQuantity`, `TotalRevenue`, `TotalDiscount`, `TotalPaid` |
| `CategoryReport.Response` | `getCategoryPerformance.rows` | `CategoryId`, `CategoryName`, `ParentCategoryName`, `TotalQuantity`, `TotalRevenue`, `TotalDiscount` |
| `ItemReport.Response` | `getItemPerformance.rows` | `ItemId`, `ItemCode`, `ItemName`, `UomCode`, `TotalQuantity`, `TotalRevenue`, `TotalDiscount`, `BillCount` |
| `TopSellerReport.Response` | `getTopSellers.rows` | `Rank`, `ItemId`, `ItemCode`, `ItemName`, `TotalQuantity`, `TotalRevenue`, `PercentageOfTotal` |
| `ShiftReport.Response` | `getShiftSessions.rows` | `CashDrawerSessionId`, `CounterId`, `CounterName`, `ShiftId`, `ShiftName`, `OpenedByStaffName`, `ClosedByStaffName`, `OpenedAt`, `ClosedAt`, `OpeningCash`, `ExpectedClosingCash`, `ActualClosingCash`, `Variance`, `TotalBills`, `TotalRevenue`, `CashRevenue`, `QrRevenue`, `TotalReceive`, `TotalPayment` |
| `IngredientConsumption.Response` | `getIngredientConsumption.rows` | `IngredientItemId`, `IngredientCode`, `IngredientName`, `BaseUomCode`, `TotalConsumedQty`, `CurrentStock`, `PercentUsed` |
| `StockAlertReport.Response` | `getStockAlerts.rows` | `ItemId`, `ItemCode`, `ItemName`, `BaseUomCode`, `BaseUomName`, `CurrentQty`, `LowStockThreshold`, `Status`, `LastMovementAt` |
| `TopOrderStaffByItemReport.Response` | `getTopOrderStaffByItem.rows` | `ItemId`, `ItemCode`, `ItemName`, `UomCode`, `TotalQuantity`, `TopStaff` |
| `TopOrderStaffByItemReport.StaffRank` | nested staff rows | `Rank`, `StaffAccountId`, `StaffName`, `Quantity`, `PercentageOfItemQuantity` |
| `GetStockDashboard.StockItem` | `getStockLevel.rows` | `ItemId`, `ItemCode`, `ItemName`, `BaseUomCode`, `BaseUomName`, `CurrentQty`, `ReservedQty`, `LowStockThreshold`, `LastMovementAt`, `UpdatedAt` |
| `ListCashDocuments.Response` | `getCashDocuments.rows` | `DocumentId`, `Code`, `Direction`, `DocumentTypeId`, `DocumentTypeName`, `Amount`, `PartyName`, `Description`, `CashDrawerSessionId`, `CounterId`, `Status`, `CreatedAt` |

## Verification

- Add adapter tests with sentinel report responses to prove every value is preserved in the designated AI section.
- Add reflection-based coverage tests comparing the public properties of each authoritative response record with the mapping above. Adding an ERP response field without mapping it must fail the test.
- Add dispatch tests proving each adapter sends the existing query with the normalized filter and does not query business tables directly.
- Add tests proving AI-only post-filters are never applied after a paged report result.
- Add dispatcher tests for permissions, validation, pagination, truncation, empty results, and normalized filters.
- Add payload tests for `AUTO` roll-up, explicit-breakdown paging, `page_too_large`, and the unchanged legacy `AssistantToolPayloadData` contract.
- Add catalog and prompt tests for tool selection, aliases, time semantics, and the distinction between revenue and cash receives/payments.
- Add visualization routing tests confirming that requests for charts retrieve data first and reference only valid arrays.
- Keep the existing `ReportFilter` Vietnamese boundary tests authoritative; add an adapter test proving bare dates flow into that type without independent UTC conversion.

No NextERP report regression is expected because no report frontend or endpoint contract changes.

## Non-goals

- Changing report formulas, filters, UI, exports, or existing report JSON.
- Reimplementing report database projections or financial formulas in an AI namespace.
- Changing the existing operational-tool `AssistantToolPayloadData` JSON contract.
- Adding write-capable assistant tools.
- Allowing the assistant to bypass ERP permissions.
- Returning unlimited database rows in one model call.
- Treating cash receives as sales revenue or cash payments as negative sales revenue.
- Replacing live operational tools with reporting snapshots.
- Adding historical stock reconstruction when the current system stores only current stock for this view.
