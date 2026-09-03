# Merge Hot-Kitchen and Restaurant-Mode Seed Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan.

**Goal:** Make a fresh Presentation seed create one hot kitchen (`BN`), keep cold/drink routing at `BL`, select Restaurant mode, and stop the default reset runbook from applying ATC demo data.

**Architecture:** Keep `PresentationSeedCatalog` as the routing source of truth. The restaurant/menu seeders consume the revised catalog, postflight validation checks persisted catalog routing, and `PresentationBaselineSeeder` updates the existing ticket-mode configuration within its current database transaction. Historical report data remains synthetic and never creates kitchen orders.

**Tech Stack:** .NET, C#, Entity Framework Core, PostgreSQL/Testcontainers, xUnit, FluentAssertions.

## Global Constraints

- Work only in branch `feat/merge-hot-kitchen-seed` and its existing isolated worktree.
- Follow red-green TDD for every behavior change.
- Do not change the Essential seed default (`true` / Quick Service).
- Do not delete ATC runtime code or optional SQL files.
- Do not reset or modify the production database as part of this code change.

---

## Task 1: Make the presentation catalog use one hot kitchen

**Files:**

- Modify: `tests/Rpom.Application.Tests/Seeding/PresentationSeedContractTests.cs`
- Modify: `src/Rpom.Infrastructure/Database/Seeding/Presentation/PresentationSeedCatalog.cs`

### Step 1: Write the failing catalog contract

Replace the old `BN`-is-ATC-only assertion in `Catalog_HasApprovedShape` and add a focused routing test with literal expectations:

```csharp
[Fact]
public void Catalog_UsesOneHotKitchenAndKeepsColdRouting()
{
    PresentationSeedCatalog.Stations.Select(x => x.Code)
        .Should().Equal("BN", "BL");
    PresentationSeedCatalog.SellableItems
        .Should().NotContain(x => x.StationCode == "BN2");
    PresentationSeedCatalog.SellableItems
        .Where(x => x.CategoryCode == "DOUONG_NGOT")
        .Should().OnlyContain(x => x.StationCode == "BL");
    PresentationSeedCatalog.SellableItems.Single(x => x.Code == "CB_TRUA_VAN_PHONG")
        .StationCode.Should().BeNull();
}
```

### Step 2: Run the focused test and confirm RED

Run:

```bash
dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --filter FullyQualifiedName~PresentationSeedContractTests.Catalog_UsesOneHotKitchenAndKeepsColdRouting --no-restore
```

Expected: failure because `BN2` still exists and is referenced.

### Step 3: Implement the catalog change

In `PresentationSeedCatalog.Stations`, retain only:

```csharp
new("BN", "Bếp Nóng", "Bếp xử lý các món nóng", 1),
new("BL", "Bếp Lạnh", "Bếp xử lý món nguội, tráng miệng và đồ uống", 2)
```

Change every sellable-item `StationCode` value of `"BN2"` to `"BN"`. Do not alter `BL` or `null` assignments.

### Step 4: Run contract tests and confirm GREEN

Run:

```bash
dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --filter FullyQualifiedName~PresentationSeedContractTests --no-restore
```

Expected: all catalog contract tests pass.

### Step 5: Commit

```bash
git add tests/Rpom.Application.Tests/Seeding/PresentationSeedContractTests.cs src/Rpom.Infrastructure/Database/Seeding/Presentation/PresentationSeedCatalog.cs
git commit -m "feat: merge presentation hot kitchen seed"
```

---

## Task 2: Validate and generate reports against unified routing

**Files:**

- Modify: `tests/Rpom.Application.Tests/Seeding/PresentationSeedRulesTests.cs`
- Modify: `src/Rpom.Infrastructure/Database/Seeding/Presentation/PresentationValidationSeeder.cs`
- Modify: `src/Rpom.Infrastructure/Database/Seeding/Presentation/PresentationReportHistorySeeder.cs`

### Step 1: Write the failing persisted-routing tests

Change `OperationalLookups_ContainExactRequiredRows` to expect exactly `BN` and `BL`. Replace `Menu_PreservesAtcAndOperationsRouting` with a test that queries persisted items and verifies:

```csharp
string[] hotCodes = PresentationSeedCatalog.SellableItems
    .Where(x => x.StationCode == "BN")
    .Select(x => x.Code)
    .ToArray();
var hotItems = await _host.Db.Items
    .Where(x => hotCodes.Contains(x.Code))
    .Select(x => new { x.Code, Station = x.KitchenStation!.Code })
    .ToListAsync();
hotItems.Should().HaveCount(hotCodes.Length)
    .And.OnlyContain(x => x.Station == "BN");

string[] drinkCodes =
[
    "DOUONG_NGOT_131", "DOUONG_NGOT_132", "DOUONG_NGOT_133",
    "DOUONG_NGOT_134", "DOUONG_NGOT_135", "DOUONG_NGOT_141",
    "DOUONG_NGOT_142"
];
(await _host.Db.Items.Where(x => drinkCodes.Contains(x.Code))
        .Select(x => x.KitchenStation!.Code).ToListAsync())
    .Should().HaveCount(drinkCodes.Length).And.OnlyContain(x => x == "BL");
```

Also assert the persisted station list contains no `BN2` and the Set Menu container has no station.

### Step 2: Run routing and report tests and confirm RED

Run:

```bash
dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --filter "FullyQualifiedName~PresentationSeedRulesTests|FullyQualifiedName~PresentationReportHistorySeederTests" --no-restore
```

Expected: report-history setup fails because its guard still requires `BN2`, and/or the old postflight ATC-exclusivity guard rejects unified routing.

### Step 3: Replace ATC-exclusive postflight validation

In `PresentationValidationSeeder.ValidatePostflightAsync`, remove the `AtcItemIds`/non-ATC-at-`BN` checks. Query every catalog item with a non-null station and verify its persisted station matches the catalog:

```csharp
var routedItems = await db.Items
    .Where(x => sellableCodes.Contains(x.Code))
    .Select(x => new { x.Code, StationCode = x.KitchenStation == null ? null : x.KitchenStation.Code })
    .ToDictionaryAsync(x => x.Code, ct);

List<string> routingConflicts = PresentationSeedCatalog.SellableItems
    .Where(x => routedItems[x.Code].StationCode != x.StationCode)
    .Select(x => $"{x.Code}: expected {x.StationCode ?? "none"}, found {routedItems[x.Code].StationCode ?? "none"}")
    .ToList();
if (routingConflicts.Count > 0)
{
    throw PresentationSeedGuard.Conflict(
        $"Sellable item routing conflicts: {string.Join(", ", routingConflicts)}.");
}
```

Update the class comment to describe catalog boundaries, not ATC isolation.

### Step 4: Update report-history station guard

In `PresentationReportHistorySeeder`, change the five operational items’ required station from `BN2` to `BN`. Keep the non-ATC item-ID guard and keep the prohibition on `Order`/`OrderItem` generation.

### Step 5: Run focused tests and confirm GREEN

Run:

```bash
dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --filter "FullyQualifiedName~PresentationSeedRulesTests|FullyQualifiedName~PresentationReportHistorySeederTests|FullyQualifiedName~AtcDemoSqlScriptTests" --no-restore
```

Expected: unified-routing, report-history, and optional ATC SQL compatibility tests pass.

### Step 6: Commit

```bash
git add tests/Rpom.Application.Tests/Seeding/PresentationSeedRulesTests.cs src/Rpom.Infrastructure/Database/Seeding/Presentation/PresentationValidationSeeder.cs src/Rpom.Infrastructure/Database/Seeding/Presentation/PresentationReportHistorySeeder.cs
git commit -m "fix: validate unified presentation kitchen routing"
```

---

## Task 3: Select Restaurant mode transactionally

**Files:**

- Modify: `tests/Rpom.Application.Tests/Seeding/PresentationBaselineSeederTests.cs`
- Modify: `src/Rpom.Infrastructure/Database/Seeding/Presentation/PresentationBaselineSeeder.cs`

### Step 1: Write the failing mode test

Add `using Rpom.Application.Configuration;` and:

```csharp
[Fact]
public async Task SeedAsync_SelectsRestaurantTicketMode()
{
    string value = await _host.Db.ConfigValues
        .Where(x => x.Code == ConfigCodes.TicketAllowMultipleOpenTicketsPerTable)
        .Select(x => x.Value)
        .SingleAsync();

    value.Should().Be("false");
}
```

In `SeedAsync_RollsBackAllPresentationWritesWhenPostflightFails`, additionally assert the same configuration remains `"true"` after rollback.

### Step 2: Run the mode test and confirm RED

Run:

```bash
dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --filter FullyQualifiedName~PresentationBaselineSeederTests.SeedAsync_SelectsRestaurantTicketMode --no-restore
```

Expected: failure because Essential seed still leaves the value at `"true"`.

### Step 3: Implement the transactional mode update

Inject `IDateTimeProvider` into `PresentationBaselineSeeder`, add the required configuration/domain namespaces, and after acquiring the advisory lock update the existing configuration row:

```csharp
ConfigValue ticketMode = await db.ConfigValues.SingleAsync(
    x => x.Code == ConfigCodes.TicketAllowMultipleOpenTicketsPerTable, ct);
ticketMode.Value = "false";
ticketMode.UpdatedAt = dateTimeProvider.UtcNow;
ticketMode.UpdatedByStaffAccountId = null;
await db.SaveChangesAsync(ct);
```

Keep this call before postflight validation and inside the existing transaction.

### Step 4: Run baseline tests and confirm GREEN

Run:

```bash
dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --filter FullyQualifiedName~PresentationBaselineSeederTests --no-restore
```

Expected: Restaurant-mode and rollback tests pass.

### Step 5: Commit

```bash
git add tests/Rpom.Application.Tests/Seeding/PresentationBaselineSeederTests.cs src/Rpom.Infrastructure/Database/Seeding/Presentation/PresentationBaselineSeeder.cs
git commit -m "feat: seed presentation baseline in restaurant mode"
```

---

## Task 4: Align operations documentation and verify the complete change

**Files:**

- Modify: `docs/operations/home-server-demo-database-reset.md`
- Modify: `CHANGES.md`

### Step 1: Update the reset runbook

Document that a fresh presentation reset produces two stations (`BN`, `BL`) and Restaurant mode. Remove ATC SQL from the default reset sequence; describe it as an optional legacy scenario only, without deleting the SQL files.

### Step 2: Record the change

Add a concise `CHANGES.md` entry covering unified hot-kitchen routing, retained cold/drink routing, Restaurant mode, and the one-time production volume-reset requirement.

### Step 3: Run full verification

Run:

```bash
dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --no-restore
dotnet build Rpom.sln --no-restore
git diff --check
git status --short
```

Expected: tests and build exit 0; no whitespace errors; only intended files are changed.

### Step 4: Commit documentation

```bash
git add docs/operations/home-server-demo-database-reset.md CHANGES.md
git commit -m "docs: update presentation reset topology"
```

### Step 5: Review the implementation against the approved spec

Confirm all of the following from code and test evidence:

- Presentation catalog has only `BN` and `BL`.
- No sellable item references `BN2`.
- Every seeded drink remains at `BL`.
- Set Menu container remains unrouted.
- Presentation mode ends as `false` and rolls back on seed failure.
- Report history still contains 62 tickets over 31 dates and no orders/order items.
- Default reset documentation does not execute ATC data.
- Essential default remains unchanged.
