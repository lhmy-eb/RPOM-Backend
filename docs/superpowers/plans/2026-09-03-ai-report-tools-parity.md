# AI Report Tools Parity Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Give the RPOM assistant complete, permission-safe access to every field exposed by ERP reports through focused AI tools, without changing any ERP report handler, endpoint, contract, or frontend screen.

**Architecture:** AI-owned adapters call the existing report/read queries through `ISender`, preserving one implementation of all financial and reporting calculations. A separate report payload builder adds filter/time/paging metadata without changing the operational-tool envelope, while a dedicated report dispatcher handles authorization, safe filter resolution, bounded results, and revenue-series roll-up.

**Tech Stack:** .NET 10, C#, MediatR `ISender`, Entity Framework Core, System.Text.Json, xUnit, FluentAssertions, NSubstitute, Testcontainers PostgreSQL.

## Global Constraints

- Do not modify handlers under `src/Rpom.Application/Reports`.
- Do not modify endpoints under `src/Rpom.Api/Endpoints/Erp/Reports` or `/api/reports/**` contracts.
- Do not modify NextERP report clients, types, tabs, or analysis buttons.
- Do not add a migration or write-capable AI tool.
- Report values must come from existing handlers invoked through `ISender`; do not recreate discount, service-charge, VAT, rounding, refund, payment, or time-boundary formulas.
- Existing operational tools and `AssistantToolPayloadData` remain behaviorally and contractually unchanged.
- Every report tool enforces the same permission as its ERP capability.
- Date-backed report tools pass bare ISO dates into `ReportFilter`; only `ReportFilter.ResolveFromDate`, `ResolveToDate`, `ResolveFrom`, and `ResolveTo` may create Vietnamese business-day boundaries.
- Tool output remains at or below `AssistantToolPayload.MaximumPayloadBytes` (`16 * 1024`).
- Never post-filter a result after `DetailedRevenueReport` or `ItemSalesDetail` has applied database pagination.

## File Structure

- Create `src/Rpom.Infrastructure/AI/Chat/ReportTools/AssistantReportToolPayload.cs`: additive report-only result envelope and bounded error factories.
- Create `src/Rpom.Infrastructure/AI/Chat/ReportTools/AssistantReportTools.cs`: report tool names, schemas, and permission map.
- Create `src/Rpom.Infrastructure/AI/Chat/ReportTools/AssistantReportFilterResolver.cs`: unambiguous code/name-to-ID resolution only.
- Create `src/Rpom.Infrastructure/AI/Chat/ReportTools/AssistantReportToolArguments.cs`: strict JSON/date/ID/enum/amount/paging parsing for report tools.
- Create `src/Rpom.Infrastructure/AI/Chat/ReportTools/AssistantReportToolDispatcher.cs`: report-tool routing and shared cache/error handling.
- Create `src/Rpom.Infrastructure/AI/Chat/ReportTools/RevenueReportToolAdapter.cs`: revenue summary, optional comparison, breakdown/trend, roll-up, and detailed bills.
- Create `src/Rpom.Infrastructure/AI/Chat/ReportTools/SalesReportToolAdapter.cs`: item-sale details, category, item, top-seller, top-order-staff, and ingredient reports.
- Create `src/Rpom.Infrastructure/AI/Chat/ReportTools/FinanceReportToolAdapter.cs`: shift sessions and cash documents.
- Create `src/Rpom.Infrastructure/AI/Chat/ReportTools/InventoryReportToolAdapter.cs`: stock alerts and current stock level.
- Modify `src/Rpom.Infrastructure/AI/Chat/AssistantTools.cs`: compose report definitions with unchanged operational/knowledge/presentation definitions and update routing instructions.
- Modify `src/Rpom.Infrastructure/AI/Chat/AssistantToolDispatcher.cs`: delegate report names and remove overlapping legacy report branches.
- Add focused tests under `tests/Rpom.Application.Tests/Ai` for payload, resolver, each adapter family, dispatcher, catalog, visualization, and field coverage.
- Modify `tests/Rpom.Application.Tests/Reports/ReportIntegrationTests.cs` only for resolver integration; do not change report behavior assertions.

---

### Task 1: Add the report-only bounded payload contract

**Files:**
- Create: `tests/Rpom.Application.Tests/Ai/AssistantReportToolPayloadTests.cs`
- Create: `src/Rpom.Infrastructure/AI/Chat/ReportTools/AssistantReportToolPayload.cs`

**Interfaces:**
- Consumes: result ID, applied filters, time metadata, summary, bounded breakdowns, one exact page, page metadata, and optional grouping metadata.
- Produces: `AssistantReportToolPayloadResult` with `Json`, `Data`, and `Error`; it never changes `AssistantToolPayloadData`.

- [ ] **Step 1: Write failing payload contract tests**

```csharp
[Fact]
public void Create_EmitsMetadataWithoutChangingTheRequestedPage()
{
    AssistantReportToolPayloadResult result = AssistantReportToolPayload.Create(
        "r1", new { fromDate = "2026-09-01", toDate = "2026-09-03" },
        "TicketInvoice.ClosedAt", null, new { totalRevenue = 300m }, new { },
        new[] { new { ticketId = 68L }, new { ticketId = 69L } },
        pageNumber: 1, pageSize: 2, totalCount: 3);

    result.Error.Should().BeNull();
    result.Data!.ReturnedCount.Should().Be(2);
    result.Data.IsTruncated.Should().BeTrue();
    result.Data.NextPageNumber.Should().Be(2);
    result.Data.FiltersApplied.GetProperty("fromDate").GetString().Should().Be("2026-09-01");
}

[Fact]
public void Create_ReturnsPageTooLargeInsteadOfTrimmingAPagedSource()
{
    var rows = new[]
    {
        new { id = 1, text = new string('x', 9_000) },
        new { id = 2, text = new string('x', 9_000) },
    };
    AssistantReportToolPayloadResult result = AssistantReportToolPayload.Create(
        "r1", new { }, "TicketInvoice.ClosedAt", null,
        new { total = 2 }, new { }, rows, 1, 2, 2);

    result.Data.Should().BeNull();
    result.Error!.Error.Should().Be("page_too_large");
    result.Json.Should().Contain("suggestedPageSize");
}
```

Add a regression assertion that existing `AssistantToolPayload.Create(...)` JSON still has exactly `summary`, `breakdowns`, `rows`, `returnedCount`, `totalCount`, and `isTruncated` under `data`.

- [ ] **Step 2: Run the focused tests and verify RED**

```bash
dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --no-restore --filter FullyQualifiedName~AssistantReportToolPayloadTests
```

Expected: FAIL because `AssistantReportToolPayload` does not exist.

- [ ] **Step 3: Implement the additive report envelope**

```csharp
internal sealed record AssistantReportToolPayloadData(
    JsonElement FiltersApplied, string TimeBasis, DateTime? AsOf,
    JsonElement Summary, JsonElement Breakdowns, JsonElement Rows,
    int PageNumber, int PageSize, int ReturnedCount, int TotalCount,
    bool IsTruncated, int? NextPageNumber,
    string? RequestedGroupBy, string? EffectiveGroupBy);

internal sealed record AssistantReportToolPayloadError(
    string Error, string Code, string Message, string Type,
    int? SuggestedPageSize = null, string? Field = null,
    JsonElement? Candidates = null);

internal sealed record AssistantReportToolPayloadResult(
    string Json, AssistantReportToolPayloadData? Data,
    AssistantReportToolPayloadError? Error);
```

Implement generic `Create<TFilters, TSummary, TBreakdowns, TRow>`. Validate `pageNumber >= 1` and `pageSize` within the global 1..200 ceiling; each tool dispatcher enforces its stricter table limit. Serialize once and return `page_too_large` instead of removing rows. Set `NextPageNumber = pageNumber + 1` only when `pageNumber * pageSize < totalCount`. Add bounded factories for invalid arguments, permission denied, query failure, ambiguous filter, page too large, and indivisible payload too large.

- [ ] **Step 4: Run payload tests and verify GREEN**

Run the command from Step 2. Expected: PASS with zero failures.

- [ ] **Step 5: Commit the payload contract**

```bash
git add src/Rpom.Infrastructure/AI/Chat/ReportTools/AssistantReportToolPayload.cs tests/Rpom.Application.Tests/Ai/AssistantReportToolPayloadTests.cs
git commit -m "feat(ai): add bounded report tool payload"
```

### Task 2: Replace the overlapping catalog with semantic report tools

**Files:**
- Create: `src/Rpom.Infrastructure/AI/Chat/ReportTools/AssistantReportTools.cs`
- Modify: `src/Rpom.Infrastructure/AI/Chat/AssistantTools.cs:5-52`
- Modify: `tests/Rpom.Application.Tests/Ai/AssistantToolsCatalogTests.cs`

**Interfaces:**
- Consumes: existing `AzureChatCompletionClient.ChatTool` definitions.
- Produces: `AssistantReportTools.Defs`, `Names`, and `RequiredPermissions` for thirteen report/data tools.

- [ ] **Step 1: Write failing catalog and migration tests**

```csharp
string[] expected =
[
    "getRevenueSummary", "getRevenueBreakdown", "getRevenueBills",
    "getCashDocuments", "getShiftSessions", "getItemSalesDetails",
    "getCategoryPerformance", "getItemPerformance", "getTopSellers",
    "getTopOrderStaffByItem", "getIngredientConsumption", "getStockAlerts",
    "getStockLevel", "getTicketOperations", "getCartOperations",
    "getOrderItemOperations", "getPaymentOperations", "explainConcept",
    "presentReport",
];

AssistantTools.Defs.Select(x => x.Function.Name).Should().BeEquivalentTo(expected);
AssistantTools.Defs.Select(x => x.Function.Name).Should().OnlyHaveUniqueItems();
AssistantTools.Defs.Select(x => x.Function.Name).Should().NotContain(
    "getSalesByPeriod", "compareSalesPeriods", "analyzeItemPerformance", "getCashVariance");
```

Add `AssertProperties` schema tests for every filter row in the approved spec. Explicitly assert no `ticketId` on `getRevenueBills`, no date/counter/area on current-stock tools, and no counter/area on ingredient consumption. Assert `seriesType` permits `BREAKDOWN`/`CURRENT_VS_PREVIOUS`, grouping enums match the spec, and every `pageSize` has minimum 1 and maximum no greater than 200.

- [ ] **Step 2: Run catalog tests and verify RED**

```bash
dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --no-restore --filter FullyQualifiedName~AssistantToolsCatalogTests
```

Expected: FAIL against the old fourteen-tool catalog.

- [ ] **Step 3: Add the report catalog and permission map**

```csharp
internal static readonly IReadOnlyDictionary<string, string> RequiredPermissions =
    new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["getRevenueSummary"] = Permissions.ReportRevenue,
        ["getRevenueBreakdown"] = Permissions.ReportRevenue,
        ["getRevenueBills"] = Permissions.ReportRevenue,
        ["getCashDocuments"] = Permissions.CashDocumentView,
        ["getShiftSessions"] = Permissions.ReportShift,
        ["getItemSalesDetails"] = Permissions.ReportItemConsumption,
        ["getCategoryPerformance"] = Permissions.ReportItemConsumption,
        ["getItemPerformance"] = Permissions.ReportItemConsumption,
        ["getTopSellers"] = Permissions.ReportItemConsumption,
        ["getTopOrderStaffByItem"] = Permissions.ReportItemConsumption,
        ["getIngredientConsumption"] = Permissions.ReportItemConsumption,
        ["getStockAlerts"] = Permissions.ReportItemConsumption,
        ["getStockLevel"] = Permissions.InventoryView,
    };
```

Define schemas exactly from the spec Filter Model. Compose `AssistantTools.Defs` from these thirteen definitions plus the unchanged four operational tools, `explainConcept`, and `presentReport`. Remove the four replaced definitions; do not expose runtime alias tools.

Use these conservative defaults/maxima so normal rows remain below 16 KiB:

| Tool | Default page size | Maximum page size |
|---|---:|---:|
| `getRevenueBreakdown` | 25 | 50 |
| `getRevenueBills` | 10 | 25 |
| `getCashDocuments` | 25 | 50 |
| `getShiftSessions` | 10 | 25 |
| `getItemSalesDetails` | 2 | 5 |
| `getCategoryPerformance` | 25 | 50 |
| `getItemPerformance` | 25 | 50 |
| `getTopOrderStaffByItem` | 5 | 10 |
| `getIngredientConsumption` | 25 | 50 |
| `getStockAlerts` | 25 | 50 |
| `getStockLevel` | 25 | 50 |

`getTopSellers.topN` defaults to 10 and is limited to 50. Summary-only tools do not expose paging.

- [ ] **Step 4: Run catalog tests and verify GREEN**

Run Step 2. Expected: PASS with nineteen unique definitions.

- [ ] **Step 5: Commit catalog migration**

```bash
git add src/Rpom.Infrastructure/AI/Chat/ReportTools/AssistantReportTools.cs src/Rpom.Infrastructure/AI/Chat/AssistantTools.cs tests/Rpom.Application.Tests/Ai/AssistantToolsCatalogTests.cs
git commit -m "feat(ai): define semantic report tool catalog"
```

### Task 3: Resolve human report filters without changing report queries

**Files:**
- Create: `src/Rpom.Infrastructure/AI/Chat/ReportTools/AssistantReportFilterResolver.cs`
- Create: `tests/Rpom.Application.Tests/Ai/AssistantReportFilterResolverTests.cs`
- Modify: `tests/Rpom.Application.Tests/Reports/ReportIntegrationTests.cs`

**Interfaces:**
- Consumes: optional exact ID, optional code/name search, and bounded master-data candidates.
- Produces: exact identifier or bounded ambiguity/validation output; never report calculations.

- [ ] **Step 1: Write failing pure resolution tests**

```csharp
FilterCandidate<int>[] candidates =
[
    new(1, "Q1", "Quầy chính"),
    new(2, "Q2", "Quầy phụ"),
];

AssistantReportFilterResolver.ResolveUnique(null, "Q1", candidates, "counterSearch")
    .Value.Should().Be(1);
AssistantReportFilterResolver.ResolveUnique(null, "Quầy", candidates, "counterSearch")
    .Error!.Error.Should().Be("ambiguous_filter");
AssistantReportFilterResolver.ResolveUnique(2, "Q1", candidates, "counterSearch")
    .IsNoMatch.Should().BeTrue();
```

- [ ] **Step 2: Add failing database-backed resolver tests**

In `ReportIntegrationTests`, use the existing seed helpers:

```csharp
var resolver = new AssistantReportFilterResolver(_ctx);
(await resolver.ResolveCounterAsync(null, env.Counter.Name, CancellationToken.None))
    .Value.Should().Be(env.Counter.Id);
(await resolver.ResolveAreaAsync(null, env.Area.Name, CancellationToken.None))
    .Value.Should().Be(env.Area.Id);
```

Seed two matching names and require `ambiguous_filter` with no selected ID.

- [ ] **Step 3: Run resolver tests and verify RED**

```bash
dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --no-restore --filter "FullyQualifiedName~AssistantReportFilterResolverTests|FullyQualifiedName~ReportIntegrationTests"
```

Expected: FAIL because the resolver does not exist.

- [ ] **Step 4: Implement exact and text resolution**

```csharp
internal sealed record FilterCandidate<TId>(TId Id, string? Code, string Name)
    where TId : struct;
internal sealed record AssistantFilterResolution<TId>(
    TId? Value, bool IsNoMatch, AssistantReportToolPayloadError? Error)
    where TId : struct;

internal static AssistantFilterResolution<TId> ResolveUnique<TId>(
    TId? exactId, string? search,
    IReadOnlyList<FilterCandidate<TId>> candidates, string field)
    where TId : struct;
```

Add async resolvers for counter, area, shift, category, item, ticket, and document type. Normalize with `Trim()` and case-insensitive matching. Exact code equality outranks name containment; multiple equal-rank matches are ambiguous. Limit ambiguity candidates to 10 and expose only ID, code, and name. If both exact ID and text exist, require the same candidate or return a successful no-match result.

- [ ] **Step 5: Run resolver tests and verify GREEN**

Run Step 3. Expected: PASS for exact, unique, ambiguous, mismatch, and database-backed cases.

- [ ] **Step 6: Commit filter resolution**

```bash
git add src/Rpom.Infrastructure/AI/Chat/ReportTools/AssistantReportFilterResolver.cs tests/Rpom.Application.Tests/Ai/AssistantReportFilterResolverTests.cs tests/Rpom.Application.Tests/Reports/ReportIntegrationTests.cs
git commit -m "feat(ai): resolve targeted report filters"
```

### Task 4: Add revenue summary and detailed-bill adapters

**Files:**
- Create: `src/Rpom.Infrastructure/AI/Chat/ReportTools/AssistantReportToolDispatcher.cs`
- Create: `src/Rpom.Infrastructure/AI/Chat/ReportTools/AssistantReportToolArguments.cs`
- Create: `src/Rpom.Infrastructure/AI/Chat/ReportTools/RevenueReportToolAdapter.cs`
- Create: `tests/Rpom.Application.Tests/Ai/RevenueReportToolAdapterTests.cs`

**Interfaces:**
- Consumes: `RevenueReport.Query`, `DetailedRevenueReport.Query`, resolved `ReportFilter`, and optional comparison dates.
- Produces: report payloads for `getRevenueSummary` and `getRevenueBills`, with every source response field in its designated section.

- [ ] **Step 1: Write failing revenue-summary mapping and query tests**

Stub `ISender.Send(Arg.Any<RevenueReport.Query>())` with non-zero first, middle, and last scalar values. Require direct scalar names under `data.summary`, no source row collections in summary, and a cached `r1` data object:

```csharp
JsonElement data = JsonDocument.Parse(execution.OutputJson).RootElement.GetProperty("data");
data.GetProperty("summary").GetProperty("totalRevenue").GetDecimal().Should().Be(335_502m);
data.GetProperty("summary").GetProperty("totalServiceCharge").GetDecimal().Should().Be(16_350m);
data.GetProperty("summary").GetProperty("totalPayment").GetDecimal().Should().Be(20_000m);
data.GetProperty("summary").TryGetProperty("breakdown", out _).Should().BeFalse();
cache.Should().ContainKey("r1");
```

Capture the sent `RevenueReport.Query`. Assert `FromDate`, `ToDate`, `CounterId`, `AreaId`, and `ShiftId` retain the requested bare values; do not assert independently converted UTC instants.

- [ ] **Step 2: Write failing comparison and detailed-bill tests**

For explicit comparison dates, return two sentinel revenue responses and require exactly two `RevenueReport.Query` sends. Require `explicitComparison.summary` and deterministic delta objects for `TotalRevenue`, `BillCount`, `AverageBill`, `TotalGuests`, `TotalItemsSold`, `TotalDiscount`, `TotalServiceCharge`, `TotalVat`, `TotalPaidAmount`, `TotalReceive`, and `TotalPayment`. Each delta has `absolute` and nullable `percentage`; percentage is null when the comparison value is zero.

Stub a `DetailedRevenueReport.Response` and assert `Bills` map directly to `rows`, `Summary` maps directly to `summary`, and source `PageNumber`, `PageSize`, and `TotalCount` are retained. Verify no post-filter runs after dispatch.

- [ ] **Step 3: Run revenue adapter tests and verify RED**

```bash
dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --no-restore --filter FullyQualifiedName~RevenueReportToolAdapterTests
```

Expected: FAIL because the report dispatcher and adapter do not exist.

- [ ] **Step 4: Implement the report dispatch shell**

```csharp
internal sealed class AssistantReportToolDispatcher(ISender sender, IDbContext db)
{
    internal bool CanHandle(string name) => AssistantReportTools.Names.Contains(name);

    internal Task<AssistantToolExecution> DispatchAsync(
        string name, string argsJson, IReadOnlySet<string> permissions,
        Dictionary<string, JsonElement> toolResults,
        int rid, CancellationToken ct);
}
```

Authorize using `AssistantReportTools.RequiredPermissions` before parsing `argsJson`, filter resolution, or `ISender`. Parse strict ISO dates, positive IDs, decimals, enums, `pageNumber`, and tool-specific `pageSize` in `AssistantReportToolArguments`; return the same bounded validation shape for malformed JSON and invalid ranges. On success, store the new payload's `data` as `r{rid + 1}` and return `NextResultId = rid + 1`.

- [ ] **Step 5: Implement revenue summary and bill mapping**

Serialize `RevenueReport.Response` with camel-case naming into a `JsonObject`; remove only `breakdown` and `revenueTrend`, then use the remaining scalars as summary. For comparison, send the same query type with the second date range and attach its scalar summary plus the eleven specified deltas. Reject a request containing only one comparison boundary.

For bills, call exactly:

```csharp
new DetailedRevenueReport.Query(resolvedFilter, pageNumber, pageSize)
```

Pass `response.Summary` and `response.Bills` directly to `AssistantReportToolPayload.Create`; never query invoice tables and never filter the returned page.

- [ ] **Step 6: Run revenue adapter tests and verify GREEN**

Run Step 3. Expected: PASS for field mapping, comparison, paging, authorization, and cache registration.

- [ ] **Step 7: Commit revenue summary and bill tools**

```bash
git add src/Rpom.Infrastructure/AI/Chat/ReportTools/AssistantReportToolDispatcher.cs src/Rpom.Infrastructure/AI/Chat/ReportTools/AssistantReportToolArguments.cs src/Rpom.Infrastructure/AI/Chat/ReportTools/RevenueReportToolAdapter.cs tests/Rpom.Application.Tests/Ai/RevenueReportToolAdapterTests.cs
git commit -m "feat(ai): add revenue report adapters"
```

### Task 5: Add complete revenue breakdowns with safe roll-up

**Files:**
- Modify: `src/Rpom.Infrastructure/AI/Chat/ReportTools/RevenueReportToolAdapter.cs`
- Modify: `src/Rpom.Infrastructure/AI/Chat/ReportTools/AssistantReportToolDispatcher.cs`
- Modify: `tests/Rpom.Application.Tests/Ai/RevenueReportToolAdapterTests.cs`
- Modify: `tests/Rpom.Application.Tests/Ai/AgentVisualizationTests.cs`

**Interfaces:**
- Consumes: `RevenueReport.Response.Breakdown`, `RevenueTrend`, `seriesType`, `groupBy`, and the report date range.
- Produces: one complete `AUTO` series or one explicit paged series with requested/effective grouping metadata.

- [ ] **Step 1: Write failing full-field breakdown and trend tests**

Use sentinel rows and assert every `RevenueReport.BreakdownRow` property is present. In `CURRENT_VS_PREVIOUS`, assert each `TrendPoint` returns `label`, `currentRevenue`, and `previousRevenue` with unchanged values.

Add a 365-day response and require:

```csharp
data.GetProperty("requestedGroupBy").GetString().Should().Be("AUTO");
data.GetProperty("effectiveGroupBy").GetString().Should().BeOneOf("WEEK", "MONTH", "YEAR");
data.GetProperty("isTruncated").GetBoolean().Should().BeFalse();
Encoding.UTF8.GetByteCount(execution.OutputJson).Should().BeLessThanOrEqualTo(16 * 1024);
```

Add explicit `DAY`, `pageSize = 25`; require 25 rows, `effectiveGroupBy = DAY`, `isTruncated = true`, and `nextPageNumber = 2`.

- [ ] **Step 2: Write a failing visualization-cache test**

Call `AgentService.BuildVisualizations` with `dataRef = "r1.rows"`. Require a complete non-truncated `AUTO` result to render and an explicit truncated page to be rejected by the existing safety rule.

- [ ] **Step 3: Run focused tests and verify RED**

```bash
dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --no-restore --filter "FullyQualifiedName~RevenueReportToolAdapterTests|FullyQualifiedName~AgentVisualizationTests"
```

Expected: FAIL because breakdown dispatch and roll-up are absent.

- [ ] **Step 4: Implement series selection and query reuse**

Validate exact combinations:

```text
BREAKDOWN: AUTO, DAY, HOUR, COUNTER, AREA, SHIFT
CURRENT_VS_PREVIOUS: AUTO, DAY, WEEK, MONTH, YEAR
```

Call `RevenueReport.Query` using only `day`, `hour`, `counter`, `area`, or `shift`. For week/month/year, first request `day` and aggregate returned rows. Reconstruct trend dates from `ReportFilter.ResolveFromDate(now)` plus row index because `TrendPoint.Label` omits the year. Group by ISO week-year, `yyyy-MM`, or `yyyy`.

- [ ] **Step 5: Implement deterministic roll-up and fitting**

For breakdowns, sum revenue, subtotal, discount, service charge, VAT, bills, guests, cash, QR, and paid amount. Recompute averages:

```csharp
decimal averageBill = billCount == 0 ? 0m : totalRevenue / billCount;
decimal averageDuration = billCount == 0
    ? 0m
    : rows.Sum(x => x.AverageServiceDurationMinutes * x.BillCount) / billCount;
```

For trend rows, sum current and previous revenue. With `AUTO`, try DAY, WEEK, MONTH, then YEAR and select the first complete serialization within 16 KiB. With an explicit grain, preserve it and page the grouped rows.

- [ ] **Step 6: Run focused tests and verify GREEN**

Run Step 3. Expected: PASS with complete AUTO data, explicit paging, cache safety, and bounded output.

- [ ] **Step 7: Commit revenue breakdown support**

```bash
git add src/Rpom.Infrastructure/AI/Chat/ReportTools/RevenueReportToolAdapter.cs src/Rpom.Infrastructure/AI/Chat/ReportTools/AssistantReportToolDispatcher.cs tests/Rpom.Application.Tests/Ai/RevenueReportToolAdapterTests.cs tests/Rpom.Application.Tests/Ai/AgentVisualizationTests.cs
git commit -m "feat(ai): add bounded revenue breakdowns"
```

### Task 6: Add all sales-by-item report adapters

**Files:**
- Create: `src/Rpom.Infrastructure/AI/Chat/ReportTools/SalesReportToolAdapter.cs`
- Create: `tests/Rpom.Application.Tests/Ai/SalesReportToolAdapterTests.cs`
- Modify: `src/Rpom.Infrastructure/AI/Chat/ReportTools/AssistantReportToolDispatcher.cs`

**Interfaces:**
- Consumes: existing item-sale-detail, category, item, top-seller, top-order-staff, and ingredient queries.
- Produces: six complete AI report payloads without recalculating sales values.

- [ ] **Step 1: Write failing routing and preservation tests**

Return one sentinel source record for each tool and assert the first and last authoritative properties survive unchanged:

```csharp
AssertRow("getCategoryPerformance", "categoryId", 5, "totalDiscount", 1_000m);
AssertRow("getItemPerformance", "itemId", 7, "billCount", 4);
AssertRow("getTopSellers", "rank", 1, "percentageOfTotal", 42.5m);
AssertRow("getIngredientConsumption", "ingredientItemId", 9, "percentUsed", 12.5m);
```

For `getTopOrderStaffByItem`, assert all item fields and all nested staff-rank fields. For `getItemSalesDetails`, assert every `BillWithItems`, nested `BillItemRow`, summary, and pagination property.

Capture query arguments and require:

- item sales passes `TicketId` into its query before paging;
- item performance passes `CategoryId` through `ReportFilter` and applies item narrowing only over the complete unpaged response;
- ingredient resolution becomes its query's `ItemId` and never adds counter/area;
- top seller uses requested `TopN` and lowercase `By`;
- top-order-staff passes existing `ItemId` and `Search` arguments.

- [ ] **Step 2: Run sales adapter tests and verify RED**

```bash
dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --no-restore --filter FullyQualifiedName~SalesReportToolAdapterTests
```

Expected: FAIL because `SalesReportToolAdapter` is absent.

- [ ] **Step 3: Implement direct response adaptation**

Dispatch exactly:

```csharp
new ItemSalesDetail.Query(filter, ticketId, pageNumber, pageSize)
new CategoryReport.Query(filter)
new ItemReport.Query(filter)
new TopSellerReport.Query(filter, topN, by.ToLowerInvariant())
new TopOrderStaffByItemReport.Query(filter, itemId, itemSearch)
new IngredientConsumption.Query(filter, itemId)
```

Pass source response records directly as rows wherever possible. For unpaged lists, resolve/apply safe target filters to the full list, calculate `totalCount`, then slice the page. For `ItemSalesDetail`, preserve the handler page exactly and never post-filter it.

- [ ] **Step 4: Run sales adapter tests and verify GREEN**

Run Step 2. Expected: PASS for all six report families and nested rows.

- [ ] **Step 5: Commit sales report tools**

```bash
git add src/Rpom.Infrastructure/AI/Chat/ReportTools/SalesReportToolAdapter.cs src/Rpom.Infrastructure/AI/Chat/ReportTools/AssistantReportToolDispatcher.cs tests/Rpom.Application.Tests/Ai/SalesReportToolAdapterTests.cs
git commit -m "feat(ai): add sales report adapters"
```

### Task 7: Add shift, cash-document, stock-alert, and stock-level adapters

**Files:**
- Create: `src/Rpom.Infrastructure/AI/Chat/ReportTools/FinanceReportToolAdapter.cs`
- Create: `src/Rpom.Infrastructure/AI/Chat/ReportTools/InventoryReportToolAdapter.cs`
- Create: `tests/Rpom.Application.Tests/Ai/FinanceInventoryReportToolAdapterTests.cs`
- Modify: `src/Rpom.Infrastructure/AI/Chat/ReportTools/AssistantReportToolDispatcher.cs`

**Interfaces:**
- Consumes: existing `ShiftReport.Query`, `ListCashDocuments.Query`, `StockAlertReport.Query`, and `GetStockDashboard.Query`.
- Produces: complete rows, full-set safe summaries, permission-correct payloads, and current-snapshot metadata.

- [ ] **Step 1: Write failing finance tests**

Stub a full `ShiftReport.Response`; assert all nineteen fields appear in `rows`, `timeBasis` is `CashDrawerSession.ClosedAt`, and sent `ReportFilter` retains counter/shift.

Stub receive and payment `ListCashDocuments.Response` rows. Require:

```json
"summary": {
  "totalDocuments": 2,
  "totalReceive": 100000,
  "totalPayment": 30000,
  "netCashMovement": 70000
}
```

Assert session/counter/direction/date/status are sent into `ListCashDocuments.Query`. Assert document ID/code/type, party, and amount filters are applied over its complete unpaged response before adapter pagination.

- [ ] **Step 2: Write failing inventory tests**

Stub one `StockAlertReport.Response` and one `GetStockDashboard.StockItem`. Assert all nine and ten authoritative properties, respectively. Require `getStockAlerts` permission `ReportItemConsumption`, `getStockLevel` permission `InventoryView`, non-null `asOf`, and no historical date arguments.

- [ ] **Step 3: Run tests and verify RED**

```bash
dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --no-restore --filter FullyQualifiedName~FinanceInventoryReportToolAdapterTests
```

Expected: FAIL because the finance and inventory adapters are absent.

- [ ] **Step 4: Implement finance adaptation**

Dispatch only:

```csharp
new ShiftReport.Query(filter)
new ListCashDocuments.Query(sessionId, counterId, direction, fromDateOnly, toDateOnly, status)
```

Use `DateOnly.FromDateTime` only for the existing cash-document calendar-date arguments; do not create UTC instants. Apply remaining safe filters to the complete cash-document response, then calculate document count, receive total, payment total, and net movement. Keep cash documents semantically separate from sales revenue.

Default cash-document `status` to `ACTIVE` for financial totals. Accept `ACTIVE`, `VOIDED`, or `ALL`; map `ALL` to a null status in `ListCashDocuments.Query`. This prevents voided documents from silently entering an unqualified total while still allowing explicit audit questions.

- [ ] **Step 5: Implement inventory adaptation**

Dispatch only:

```csharp
new StockAlertReport.Query(itemSearch, lowStock)
new GetStockDashboard.Query(itemSearch, lowOnly)
```

Apply exact item narrowing to the complete returned list, then page it. Pass source rows directly and set `asOf` from the tool-response UTC clock; do not accept dates.

- [ ] **Step 6: Run tests and verify GREEN**

Run Step 3. Expected: PASS with full fields, summaries, permissions, filters, and snapshot metadata.

- [ ] **Step 7: Commit finance and inventory tools**

```bash
git add src/Rpom.Infrastructure/AI/Chat/ReportTools/FinanceReportToolAdapter.cs src/Rpom.Infrastructure/AI/Chat/ReportTools/InventoryReportToolAdapter.cs src/Rpom.Infrastructure/AI/Chat/ReportTools/AssistantReportToolDispatcher.cs tests/Rpom.Application.Tests/Ai/FinanceInventoryReportToolAdapterTests.cs
git commit -m "feat(ai): add finance and inventory report adapters"
```

### Task 8: Integrate report dispatch and remove legacy branches

**Files:**
- Modify: `src/Rpom.Infrastructure/AI/Chat/AssistantToolDispatcher.cs:25-310`
- Modify: `tests/Rpom.Application.Tests/Ai/AssistantToolDispatcherTests.cs`

**Interfaces:**
- Consumes: `AssistantReportTools.Names` and `AssistantReportToolDispatcher.DispatchAsync`.
- Produces: one top-level dispatcher preserving operational, knowledge, and presentation behavior.

- [ ] **Step 1: Update permission and routing tests to fail**

Replace `ToolPermissions()` with all nineteen names and their exact permissions. Require removed names to return `unknown_tool`. Retain byte-level operational envelope assertions for:

```csharp
string[] operations =
[
    "getTicketOperations", "getCartOperations",
    "getOrderItemOperations", "getPaymentOperations",
];
```

Add one routing case for every new/retained report tool and verify the matching existing query type is sent. Keep permission-before-JSON-parsing, bounded errors, knowledge, and visualization tests.

Add a report query returning an empty collection and require a successful payload with `totalCount = 0`, empty `rows`, `isTruncated = false`, and the normalized `filtersApplied`; absence of matching data is not a tool failure.

- [ ] **Step 2: Run dispatcher tests and verify RED**

```bash
dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --no-restore --filter FullyQualifiedName~AssistantToolDispatcherTests
```

Expected: FAIL while legacy report branches remain in the top-level dispatcher.

- [ ] **Step 3: Delegate report names and delete overlaps**

Add:

```csharp
private readonly AssistantReportToolDispatcher reportDispatcher = new(sender, db);
```

At the very start of `DispatchAsync`, before the existing authorization/parsing path:

```csharp
if (reportDispatcher.CanHandle(name))
{
    return await reportDispatcher.DispatchAsync(
        name, argsJson, effectivePermissions, toolResults, rid, ct);
}
```

The report dispatcher performs its own permission check before parsing, preserving the current anti-disclosure ordering. After this early delegation, the existing top-level permission map and unknown-tool check apply only to operational, knowledge, and presentation tools.

Remove branches/permissions/usings for `getSalesByPeriod`, `compareSalesPeriods`, `analyzeItemPerformance`, `getCashVariance`, `getTopSellers`, `getIngredientConsumption`, `getTopOrderStaffByItem`, and `getStockLevel`. The last four now exist only in the report dispatcher. Do not alter the four operations branches.

- [ ] **Step 4: Run dispatcher and operational regression tests**

```bash
dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --no-restore --filter "FullyQualifiedName~AssistantToolDispatcherTests|FullyQualifiedName~SalesOperationsQueryTests|FullyQualifiedName~AssistantToolPayloadTests"
```

Expected: PASS; operations keep the old envelope and report tools use the new envelope.

- [ ] **Step 5: Commit dispatcher integration**

```bash
git add src/Rpom.Infrastructure/AI/Chat/AssistantToolDispatcher.cs tests/Rpom.Application.Tests/Ai/AssistantToolDispatcherTests.cs
git commit -m "refactor(ai): route dedicated report tools"
```

### Task 9: Enforce field coverage and model routing

**Files:**
- Create: `tests/Rpom.Application.Tests/Ai/AssistantReportFieldCoverageTests.cs`
- Modify: `src/Rpom.Infrastructure/AI/Chat/AssistantTools.cs:93-130`
- Modify: `tests/Rpom.Application.Tests/Ai/AssistantToolsCatalogTests.cs`
- Modify: `tests/Rpom.Application.Tests/Ai/AgentVisualizationTests.cs`

**Interfaces:**
- Consumes: compiled response properties, final catalog, conversation context, and `presentReport` references.
- Produces: reflection-enforced field coverage and prompt routing by business meaning.

- [ ] **Step 1: Write failing reflection coverage tests**

Use a helper that compares `typeof(T).GetProperties().Select(p => p.Name)` with exact expected members:

```csharp
AssertProperties<DetailedRevenueReport.BillRow>(
    "RowNumber", "TicketId", "TicketCode", "ClosedAt", "TableCode", "AreaName",
    "CounterName", "ShiftName", "WaiterName", "ClosedByName", "GuestCount",
    "ItemCount", "Subtotal", "DiscountAmount", "ServiceChargeAmount", "VatAmount",
    "TotalAmount", "PaidAmount", "RefundAmount", "Status", "CancellationReason",
    "DurationMinutes", "PaymentMethods");

AssertProperties<GetStockDashboard.StockItem>(
    "ItemId", "ItemCode", "ItemName", "BaseUomCode", "BaseUomName", "CurrentQty",
    "ReservedQty", "LowStockThreshold", "LastMovementAt", "UpdatedAt");
```

Add the remaining exact calls:

```csharp
AssertProperties<RevenueReport.Response>(
    "TotalRevenue", "TotalSubtotal", "TotalDiscount", "TotalServiceCharge", "TotalVat",
    "TotalRoundingAdjustment", "AverageBill", "RevenuePerGuest", "RevenuePerHour",
    "BillCount", "TotalGuests", "TotalItemsSold", "AverageItemsPerBill", "AverageGuestsPerBill",
    "DiscountedBillCount", "DiscountRate", "AverageDiscountPerDiscountedBill",
    "TotalDiscountPercent", "CashAmount", "QrAmount", "CashRate", "QrRate", "TotalPaidAmount",
    "AveragePaymentCountPerBill", "PaidVsRevenueDelta", "AverageServiceDurationMinutes",
    "CancelledItemCount", "CancellationRate", "RefundAmount", "OpenTicketCount",
    "CancelledTicketCount", "PrevPeriodRevenue", "PrevPeriodChangePct",
    "SameDowLastWeekRevenue", "SameDowChangePct", "ThirtyDayAvgRevenue",
    "VsThirtyDayAvgPct", "TotalReceive", "TotalPayment", "Breakdown", "RevenueTrend");
AssertProperties<RevenueReport.BreakdownRow>(
    "Label", "TotalRevenue", "TotalSubtotal", "TotalDiscount", "TotalServiceCharge",
    "TotalVat", "AverageBill", "BillCount", "TotalGuests", "CashAmount", "QrAmount",
    "TotalPaidAmount", "AverageServiceDurationMinutes");
AssertProperties<RevenueReport.TrendPoint>("Label", "CurrentRevenue", "PreviousRevenue");
AssertProperties<DetailedRevenueReport.Response>("Bills", "Summary", "PageNumber", "PageSize", "TotalCount");
AssertProperties<DetailedRevenueReport.SummaryRow>(
    "TotalBills", "TotalRevenue", "TotalDiscount", "TotalPaid", "AverageBill");
AssertProperties<ItemSalesDetail.Response>("Bills", "Summary", "PageNumber", "PageSize", "TotalCount");
AssertProperties<ItemSalesDetail.BillWithItems>(
    "RowNumber", "TicketId", "TicketCode", "ClosedAt", "TableCode", "AreaName",
    "WaiterName", "GuestCount", "Subtotal", "DiscountAmount", "ServiceChargeAmount",
    "TotalAmount", "PaidAmount", "Status", "Items");
AssertProperties<ItemSalesDetail.BillItemRow>(
    "RowNumber", "ItemCode", "ItemName", "UomCode", "Quantity", "UnitPrice",
    "ChoicePricePerUnit", "VatPercent", "LineSubtotal", "DiscountAmount", "TotalAmount", "Modifiers");
AssertProperties<ItemSalesDetail.SummaryRow>(
    "TotalBills", "TotalItems", "TotalQuantity", "TotalRevenue", "TotalDiscount", "TotalPaid");
AssertProperties<CategoryReport.Response>(
    "CategoryId", "CategoryName", "ParentCategoryName", "TotalQuantity", "TotalRevenue", "TotalDiscount");
AssertProperties<ItemReport.Response>(
    "ItemId", "ItemCode", "ItemName", "UomCode", "TotalQuantity", "TotalRevenue", "TotalDiscount", "BillCount");
AssertProperties<TopSellerReport.Response>(
    "Rank", "ItemId", "ItemCode", "ItemName", "TotalQuantity", "TotalRevenue", "PercentageOfTotal");
AssertProperties<ShiftReport.Response>(
    "CashDrawerSessionId", "CounterId", "CounterName", "ShiftId", "ShiftName",
    "OpenedByStaffName", "ClosedByStaffName", "OpenedAt", "ClosedAt", "OpeningCash",
    "ExpectedClosingCash", "ActualClosingCash", "Variance", "TotalBills", "TotalRevenue",
    "CashRevenue", "QrRevenue", "TotalReceive", "TotalPayment");
AssertProperties<IngredientConsumption.Response>(
    "IngredientItemId", "IngredientCode", "IngredientName", "BaseUomCode",
    "TotalConsumedQty", "CurrentStock", "PercentUsed");
AssertProperties<StockAlertReport.Response>(
    "ItemId", "ItemCode", "ItemName", "BaseUomCode", "BaseUomName", "CurrentQty",
    "LowStockThreshold", "Status", "LastMovementAt");
AssertProperties<TopOrderStaffByItemReport.Response>(
    "ItemId", "ItemCode", "ItemName", "UomCode", "TotalQuantity", "TopStaff");
AssertProperties<TopOrderStaffByItemReport.StaffRank>(
    "Rank", "StaffAccountId", "StaffName", "Quantity", "PercentageOfItemQuantity");
AssertProperties<ListCashDocuments.Response>(
    "DocumentId", "Code", "Direction", "DocumentTypeId", "DocumentTypeName", "Amount",
    "PartyName", "Description", "CashDrawerSessionId", "CounterId", "Status", "CreatedAt");
```

For `RevenueReport.Response`, the two collection properties map to the breakdown tool and every other property maps to the summary tool. A new public property on any source record must fail this test.

- [ ] **Step 2: Write failing prompt-routing tests**

Require the prompt to route:

- revenue KPI to `getRevenueSummary`;
- grouped/chart revenue to `getRevenueBreakdown`, then `presentReport`;
- ticket live state to the four operation tools;
- closed item detail to `getItemSalesDetails`;
- receive/payment documents to `getCashDocuments`, explicitly not revenue;
- closed drawer variance to `getShiftSessions`;
- stock alerts and current/reserved stock to their separate tools;
- aliases from the approved spec to their semantic tools.

Require removed tool names to be absent from routing instructions. Require a chart-change request with no valid current result to reacquire data using conversation filters before calling `presentReport`. Require unsupported entities/measures to be rejected explicitly instead of substituting the nearest available metric.

- [ ] **Step 3: Run coverage and routing tests and verify RED**

```bash
dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --no-restore --filter "FullyQualifiedName~AssistantReportFieldCoverageTests|FullyQualifiedName~AssistantToolsCatalogTests|FullyQualifiedName~AgentVisualizationTests"
```

Expected: FAIL because final coverage/routing rules are absent.

- [ ] **Step 4: Implement final system-prompt routing**

Preserve existing date, security, business-language, direct-JSON, and visualization-validity rules. Add:

```text
- Dữ liệu tổng/KPI doanh thu dùng getRevenueSummary; chuỗi hoặc phân nhóm dùng getRevenueBreakdown.
- Phiếu thu và phiếu chi không phải doanh thu; dùng getCashDocuments khi cần chi tiết chứng từ.
- Câu hỏi về một phiếu đang vận hành dùng tool operations phù hợp; không thay bằng report tổng hợp.
- Khi rows bị cắt hoặc còn trang tiếp theo, không được tuyên bố đã xem toàn bộ và không dùng rows đó làm biểu đồ đầy đủ.
- Khi người dùng yêu cầu vẽ/đổi biểu đồ mà chưa có mảng hợp lệ trong lượt hiện tại, gọi lại tool dữ liệu với filter từ ngữ cảnh rồi mới gọi presentReport.
```

Keep the response mapping direct/dynamic so the reflection assertions validate production behavior rather than a second prose-only list.

- [ ] **Step 5: Run coverage and routing tests and verify GREEN**

Run Step 3. Expected: PASS with every authoritative field covered and no legacy routing.

- [ ] **Step 6: Commit coverage and routing**

```bash
git add src/Rpom.Infrastructure/AI/Chat/AssistantTools.cs tests/Rpom.Application.Tests/Ai/AssistantReportFieldCoverageTests.cs tests/Rpom.Application.Tests/Ai/AssistantToolsCatalogTests.cs tests/Rpom.Application.Tests/Ai/AgentVisualizationTests.cs
git commit -m "test(ai): enforce report parity and routing"
```

### Task 10: Run final regression and boundary verification

**Files:**
- Verify only; if a command fails, modify the file belonging to the task that introduced the defect and repeat that task's focused test.

**Interfaces:**
- Consumes: all completed report-tool tasks.
- Produces: build/test evidence and proof that ERP reports and frontend contracts were untouched.

- [ ] **Step 1: Verify no forbidden report subsystem changed**

```bash
git diff --exit-code origin/main -- src/Rpom.Application/Reports src/Rpom.Api/Endpoints/Erp/Reports
git status --short
```

Expected: no report-handler or report-endpoint diff and no unexpected working-tree files.

- [ ] **Step 2: Run focused AI and report tests**

```bash
dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --no-restore --filter "FullyQualifiedName~Rpom.Application.Tests.Ai|FullyQualifiedName~Rpom.Application.Tests.Reports"
```

Expected: PASS with zero failures.

- [ ] **Step 3: Run the complete backend test project**

```bash
dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --no-restore
```

Expected: PASS with zero failures.

- [ ] **Step 4: Build the solution**

```bash
dotnet build --no-restore
```

Expected: build succeeds with zero errors.

- [ ] **Step 5: Inspect final history and working tree**

```bash
git log --oneline -12
git status --short
```

Expected: each implementation task has a focused commit and the working tree is clean. Do not push or merge unless the user explicitly requests it.
