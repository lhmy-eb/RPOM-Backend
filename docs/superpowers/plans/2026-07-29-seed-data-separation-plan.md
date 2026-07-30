# Seed Data Separation Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Split the six seeders into two clearly separated layers — ESSENTIAL data the system cannot boot without, and DEMO data that exists only to demonstrate features — gated by an explicit config flag, with each database table owned by exactly one seeder.

**Architecture:** `Seeding/Essential/` always runs. `Seeding/Demo/` runs only when `Seed:Demo=true`, driven by a `SeedOptions` bound from configuration. Demo seeders are consolidated so no two seeders ever write the same table, which removes the run-order coupling that caused three separate data bugs in July 2026.

**Tech Stack:** ASP.NET Core 10, EF Core (Npgsql), xUnit + FluentAssertions + Testcontainers, BCrypt for password hashing.

---

## Context: why this work exists

Today all six seeders run unconditionally at startup (`src/Rpom.Api/Program.cs:51-70`). There is no environment or flag guard — the only `IsDevelopment()` check wraps Swagger. Demo data (38 staff accounts with password `"123"`, 74 fake invoices) is therefore seeded into every environment.

Three tables are written by three different seeders, and six more by two:

| Table | Written by |
|---|---|
| `Items`, `PaymentMethods` | LookupSeeder + CashierDemoSeeder + ReportDemoSeeder |
| `Counters`, `Areas`, `Tables`, `Categories`, `Uoms`, `Shifts` | LookupSeeder + ReportDemoSeeder |
| `StaffAccounts` | AccessSeeder + CashierDemoSeeder + ReportDemoSeeder |

Because behaviour depends on run order, fixing one seeder broke another. Three bugs traced to exactly this in July 2026: report areas had no menu (mapping ran before those areas existed), a duplicate `Món chính` category (`MON_CHINH` vs `MONCHINH`), and demo staff all seeded with the MANAGER role.

`LookupSeeder` (725 lines) is also misnamed: half of it seeds genuine system lookups, the other half builds one specific restaurant's floor plan and menu.

**Production is out of scope** — the team has no production environment. The flag still exists because it is the mechanism that keeps the two layers apart; it is not a production-safety feature here.

---

## Layer definitions (decided with the product owner, 2026-07-29)

### ESSENTIAL — always seeded

| Data | Why it cannot be demo |
|---|---|
| `Modules`, `Pages`, `PermissionGroups`, `Permissions`, `Roles` | Authorization resolves against these catalogs; empty ⇒ every endpoint 403 |
| Bootstrap Owner `StaffAccount` + all permissions | Nobody could log in to configure anything |
| `ConfigValues` | Handlers read config keys with defaults, but the ERP config screen needs rows to edit |
| `RoundingConfigs` (14 keys) | `Money.Round` resolves precision per key; missing ⇒ falls back to defaults, but the Owner cannot tune |
| `PaymentMethods` (CASH, QR) | `CreateCashPayment.cs:132` / `CreateQrPayment.cs:129` look up these exact codes and fail with `PaymentMethodMissing` |
| `Denominations` | `OpenCashDrawer` validator requires a non-empty `openingCashCounts`, each referencing a denomination |
| `DocumentTypes` | Cash receive/payment vouchers reference them |

### DEMO — only when `Seed:Demo=true`

Restaurant layout (`Counters`, `Areas`, `Tables`), `KitchenStations`, `Shifts`, `Uoms`, `CancellationReasons`, the whole menu (`Categories`, `Items`, `ItemCategories`, `ItemUomConversions`, `ChoiceCategories`, `Modifiers`, `SetMenus`, `SetMenuDetails`, `AreaMenuCategories`), pricing (`PriceTables`, `PriceVariants`, `PriceVariantAreas`, `PriceEntries`, `DiscountPolicies`), the staff roster, and operational history (`Tickets`, `TicketInvoices`, `TicketPaymentDetails`, `CashDrawerSessions`, `AuditLogs`).

> **⚠️ Accepted consequence of putting `Uoms` / `CancellationReasons` in DEMO.** With `Seed:Demo=false` the database has no units and no cancellation reasons. An Owner then **cannot create any item** (`CreateItem` requires `BaseUomId`) and **cannot cancel a ticket or an order item** (both require a valid, active `CancellationReasonId`) until they create those rows through the ERP screens. This was chosen deliberately — every restaurant configures its own. Do not "helpfully" move them back to ESSENTIAL.

---

## File structure

```
src/Rpom.Infrastructure/Database/Seeding/
├── SeedOptions.cs                     CREATE  — { bool Demo }
├── BootstrapOptions.cs                keep as-is
├── Essential/
│   ├── AccessSeeder.cs                MOVE (namespace change only)
│   ├── SystemLookupSeeder.cs          CREATE — PaymentMethods, Denominations, DocumentTypes
│   ├── ConfigValueSeeder.cs           MOVE
│   └── RoundingConfigSeeder.cs        MOVE
└── Demo/
    ├── DemoDataSeeder.cs              CREATE — orchestrator, owns run order
    ├── DemoRestaurantSeeder.cs        CREATE — Counters, Areas, Tables, KitchenStations, Shifts, Uoms, CancellationReasons
    ├── DemoMenuSeeder.cs              CREATE — Categories, Items, ItemCategories, UomConversions, Choice*, SetMenu*, AreaMenuCategories
    ├── DemoPricingSeeder.cs           CREATE — PriceTables, PriceVariants, PriceVariantAreas, PriceEntries, DiscountPolicies
    ├── DemoStaffSeeder.cs             CREATE — StaffAccounts + permissions + page access
    └── DemoOperationsSeeder.cs        CREATE — 7 days of tickets/invoices/drawers (from ReportDemoSeeder)

DELETE after content is migrated: LookupSeeder.cs, CashierDemoSeeder.cs, ReportDemoSeeder.cs
```

**Ownership rule (non-negotiable):** every table appears under exactly one seeder above. If a task needs a row another seeder owns, it **reads** it (`FirstOrDefaultAsync`) and never inserts it.

---

## DATA RULES — every rule seeded data must satisfy

These are extracted from the actual validators and helpers. Seeders bypass FluentValidation (they write straight to `DbContext`), so **nothing enforces these at seed time** — violating them produces data the API will later reject or mis-handle. Cite these when writing seed rows.

### R1. Category tree — `Path` / `Level` / `ParentId`
Source: `src/Rpom.Application/Categories/CategoryTreeHelpers.cs:18-24`

- `Path` = `"<parentPath><selfId>;"`; a root is `"<selfId>;"`. **Trailing `;` is mandatory** — it makes `LIKE 'parentPath%'` select descendants.
- `Level` = `parent.Level + 1`; a root is `0`.
- `Path` needs the generated `Id`, so: insert with `Path = ""` → `SaveChangesAsync` → set `Path` → `SaveChangesAsync` again.
- **Failure mode if violated:** `GetMenu` resolves an area's menu by `Path` prefix. A malformed path such as `"1"` prefix-matches `"1;3;"`, `"1;7;"`… so one area mapped to one category silently resolves to the **entire catalog**. This is a real bug that shipped (fixed 2026-07-28).
- Two seeded roots exist by convention: `HANG_BAN` (sellable) and `NGUYEN_VAT_LIEU` (raw materials). Sellable categories must descend from `HANG_BAN`.

### R2. Item
Source: `src/Rpom.Application/Items/CreateItem/CreateItem.cs:61-70`

- `Code` ≤ 50, `Name` ≤ 200, `Description` ≤ 500, `ImageUrl` ≤ 500.
- `BaseUomId` required (> 0) — so `Uoms` must be seeded before items.
- `VatPercent` ∈ `[0, 100]`.
- `LowStockThreshold` ≥ 0 when present.
- **`PrepMinutes` ∈ `[1, 600]` and is REQUIRED** — the KDS late-detection job (`MarkLateOrderItems`) uses it; missing/zero breaks late flagging.
- Must belong to **at least one** category, with **exactly one** `IsMain = true` (`ItemCategories`).
- `IsSetMenu` is **derived** — an item is a set menu iff a `SetMenu` row exists. Never seed a boolean column for it.

### R3. Item UoM conversion
Source: `src/Rpom.Application/Items/CreateUomConversion/CreateUomConversion.cs:39`

- `FactorToBase` > 0, expressed as *how many base units one alternative unit equals*.
- The item's own base UoM does **not** need a conversion row.

### R4. Price table / variant / entry
Source: `src/Rpom.Domain/Menu/PriceVariant.cs`, `src/Rpom.Infrastructure/Pricing/MenuPriceResolver.cs:18-80`

- `DayMask` is a bitmask where **bit0 = Monday … bit6 = Sunday** (`1 << (((int)DayOfWeek + 6) % 7)`). `null` = every day.
- `BeginTime` / `EndTime` are optional; `null` = all day.
- Area scope: either `AppliesToAllAreas = true`, **or** `false` plus explicit `PriceVariantAreas` rows.
- Resolution picks the **most specific** variant (a time-bounded variant outranks an all-day one). Seed at most one unbounded "standard" variant per table, or prices become ambiguous.
- `PriceEntry.IsVatIncluded` is where VAT-inclusive pricing is configured. **`UnitPrice` on cart/order lines is always pre-VAT and pre-service-charge** — `GetMenu` normalises. Never seed a VAT-inclusive number into a line.

### R5. Discount policy
Source: `src/Rpom.Application/DiscountPolicies/DiscountConditionRules.cs:50-59`, `CreateDiscountPolicy.cs:47-71`

- `DiscountType` ∈ `TICKET_THRESHOLD` | `QUANTITY_ITEM`. At least one condition.
- **Discriminator (strict):**
  - `TICKET_THRESHOLD` → `ThresholdAmount > 0`, `ItemId = null`, `QuantityThreshold = null`
  - `QUANTITY_ITEM` → `ItemId` set, `QuantityThreshold > 0`, `ThresholdAmount = null`
- `ApplyType` ∈ `PERCENT` | `FIXED`. `PERCENT` value ∈ `[0, 100]`; `FIXED` has no ceiling.
- No two conditions may share a trigger key — `TICKET_THRESHOLD` key = `(ThresholdAmount, AreaId)`; `QUANTITY_ITEM` key = `(ItemId, QuantityThreshold, AreaId)`. Tiered rules with *different* thresholds are fine.
- Every referenced `ItemId` / `AreaId` must exist.
- Discount is **single-level**: line vs ticket compete and the larger percentage wins. Do not seed data expecting them to stack.

### R6. Choice category & modifiers
Source: `src/Rpom.Application/ChoiceCategories/SetModifiers/SetModifiers.cs:51-83`

- `MinPerModifier` ≥ 0; `MaxPerModifier` ≥ 1; `MinPerModifier ≤ MaxPerModifier`.
- `MaxPerModifier ≤ ChoiceCategory.MaxChoice` (otherwise the modifier can never be fully selected).
- `Σ MinPerModifier ≤ MaxChoice`.
- `MinChoice ≤ MaxChoice`.
- A modifier **is an Item** — there is no separate modifier master table.

### R7. Shift
Source: `src/Rpom.Application/Shifts/CreateShift/CreateShift.cs:71-81`

- Shifts must **not overlap** in time (`ShiftSchedule.Overlaps`), including across midnight.
- `IsNextDay = true` when `EndTime < BeginTime` (e.g. 22:00 → 06:00).

### R8. Restaurant layout
- `Area.ServiceChargePercent` / `ServiceChargeVatPercent`: `decimal(5,2)`, ∈ `[0, 100]`. Snapshotted onto the ticket at open — changing later does not affect open tickets.
- `Table.Code` ≤ 50 and unique in practice; `SeatCount` > 0.
- An `Area` belongs to exactly one `Counter`; areas are a flat list (no nesting).
- `AreaMenuCategory` maps an area to a category; `GetMenu` expands the subtree via R1's path prefix. Mapping the sellable root gives the whole catalog.

### R9. Access / staff
Source: `src/Rpom.Application/Access/Permissions.cs`, `Pages.cs`, `Roles.cs`, `CLAUDE.md §6`

- Every seeded permission code must exist as a `const` in `Permissions.cs`; every page code in `Pages.cs`.
- **The permission list must contain no duplicate codes** — `permissions.code` has a unique index, and a duplicate makes seeding a fresh database crash on startup. This shipped once (`rounding_config:update` listed twice, fixed 2026-07-28).
- `Role` is a **label only** — it carries no permissions. Permissions are per-account rows in `StaffAccountPermission`. Role is used as a *template* when creating an account.
- System roles (`OWNER`, `MANAGER`, `CASHIER`, `ORDER_STAFF`, `KITCHEN_STAFF`, `ADMIN_VENDOR`) must have `IsSystemRole = true` and are immutable.
- Each demo account must carry **the role its name implies**. Seeding a waiter as MANAGER makes them appear in `GET /api/lookups/managers` and skips role-gated UI. This shipped once (fixed 2026-07-28).
- `PasswordHash` must be a **real BCrypt hash** for any account intended to log in. A placeholder string is acceptable only for pure data fixtures — and the comment must say so.

### R10. Config & rounding
- `ConfigValue.ValueType` ∈ `BOOL` | `TEXT` | `NUMBER` | `TIME` (`ConfigValueType.cs`). The stored `Value` is a string that must parse as that type.
- `RoundingConfig` seeds exactly the **14 keys** in `RoundingKeys.Defaults`. `Digits` = decimal places (0 = whole VND). Rounding *mode* is hardcoded `AwayFromZero` and is not configurable.

### R11. Audit / snapshot conventions
Source: `CLAUDE.md §5, §8, §11`

- No `CreatedById` / `UpdatedById` columns anywhere — the actor lives in `AuditLog`.
- Master tables: `CreatedAt`, `UpdatedAt`, `IsActive`. Junctions: `CreatedAt` only.
- Transactional lines (`OrderItem`, `CartItem`, `TicketItemSum`) snapshot `ItemCode`, `ItemName`, `UomCode`, `UomName`, `UnitPrice`, `VatPercent`, `ServiceChargePercent`, `ServiceChargeVatPercent` at write time. Seeded historical tickets must carry consistent snapshots, not just FKs.

### R12. Idempotency contract (new, uniform)
Every seeder method must be safe to run repeatedly:
- Guard **per row** (`FirstOrDefaultAsync` on the natural key), never with a table-level `if (await db.X.AnyAsync()) return;` — that short-circuits an entire block when one unrelated row exists. `CashierDemoSeeder.cs:247` does this today; do not carry the pattern forward.
- Never `Update` or `Delete` existing rows — a seeder must not clobber data the Owner has edited.

---

## AUDIT of the current demo data (run 2026-07-30, before any refactor)

Every rule above was checked with SQL against a freshly seeded database. **Nine rule groups are
clean** (R1 category paths, R3 UoM conversion, R4 pricing, R5 discounts, R6 modifiers, R8 layout,
R9 access, R10 config, R11 snapshots). Three violations exist and are **pre-existing** — the
engineer executing this plan will see them as red tests in Tasks 3, 4 and 6 and must fix the seed
data, not the tests.

### V1 — Every item is missing `PrepMinutes` (299 of 299) · violates R2

```
prep_minutes: NULL = 299 | valid = 0
```

`CreateItem` requires 1..600, but seeders bypass validation. Consequence: `MarkLateOrderItems`
falls back to the global `kitchen.late_threshold_minutes` (15 min) for every dish, so late
detection is uniform instead of per-dish, and the KDS ATC cook-suggestion feature — which ranks by
preparation time — has no signal to rank on.

**Fix during Task 4:** give every seeded item a realistic `PrepMinutes`. Suggested bands: drinks
1-3, appetisers 5-10, main dishes 10-25, hotpot/grill 20-30. Never leave it null.

### V2 — Eight items have no main category · violates R2

```
PHO_BO, COM_GA, BUN_CHA, NEM_RAN, TRA_DA, COCA, BIA_SAIGON, CHE_BA_MAU  → main category count = 0
```

These are the `ReportDemoSeeder` items; it writes `ItemCategories` rows without ever setting
`IsMain = true`. `CreateItem` requires exactly one.

**Fix during Task 4:** when merging menu seeding, set `IsMain = true` on exactly one category row
per item.

### V3 — Five shifts with three overlapping pairs · violates R7

```
MORN     06:00→14:00   (LookupSeeder)
CA_SANG  07:00→15:00   (ReportDemoSeeder)   overlaps MORN and AFTER
AFTER    14:00→22:00   (LookupSeeder)
CA_CHIEU 15:00→23:00   (ReportDemoSeeder)   overlaps AFTER
NIGHT    22:00→06:00   (LookupSeeder, next-day)
```

Two seeders each seed their own shift set. `CreateShift` rejects overlapping shifts, so the seeded
state is one the API itself would refuse to produce. It also makes "which shift does this sale
belong to" ambiguous in shift reports.

**Fix during Task 3:** keep only the `LookupSeeder` set (`MORN` / `AFTER` / `NIGHT` — a clean,
non-overlapping 24h day). Drop `CA_SANG` / `CA_CHIEU`, and re-point the operational history in
Task 7 at the surviving shift codes.

### Caveat on the R9 password check

A SQL prefix test (`password_hash LIKE '$2%'`) reports zero violations, but that is a false
negative: the fixture hash `$2a$11$dummyhashfordemoseederonly` has the right prefix and is still
not a valid BCrypt hash — those four accounts genuinely cannot log in. The Task 6 test therefore
uses `BCrypt.Net.BCrypt.Verify` rather than a string check. Keep it that way.

---

## Task 1: Add the `Seed:Demo` flag

**Files:**
- Create: `src/Rpom.Infrastructure/Database/Seeding/SeedOptions.cs`
- Modify: `src/Rpom.Infrastructure/DependencyInjection.cs`
- Modify: `src/Rpom.Api/Program.cs`
- Modify: `compose.yaml`
- Modify: `src/Rpom.Api/appsettings.json`

- [ ] **Step 1: Create the options type**

```csharp
namespace Rpom.Infrastructure.Database.Seeding;

/// <summary>
///     Controls whether demonstration data is seeded. Essential data (access catalog, system
///     lookups, config, rounding) always seeds; demo data (restaurant layout, menu, pricing,
///     staff roster, operational history) seeds only when <see cref="Demo" /> is true.
/// </summary>
public sealed class SeedOptions
{
    public const string SectionName = "Seed";

    /// <summary>Seed demonstration data. Default false — opt in explicitly.</summary>
    public bool Demo { get; set; }
}
```

- [ ] **Step 2: Bind it in DI**

In `src/Rpom.Infrastructure/DependencyInjection.cs`, next to the existing `BootstrapOptions` binding, add:

```csharp
services.Configure<SeedOptions>(configuration.GetSection(SeedOptions.SectionName));
```

- [ ] **Step 3: Declare the default in appsettings**

In `src/Rpom.Api/appsettings.json`, add a top-level section:

```json
  "Seed": {
    "Demo": false
  }
```

- [ ] **Step 4: Turn it on for local dev**

In `compose.yaml`, under `services.api.environment`, add:

```yaml
      Seed__Demo: "true"
```

- [ ] **Step 5: Gate the demo seeders in Program.cs**

Replace the two demo seeder calls (currently `CashierDemoSeeder` and `ReportDemoSeeder`, `Program.cs:65-69`) with:

```csharp
    var seedOptions = scope.ServiceProvider.GetRequiredService<IOptions<SeedOptions>>().Value;
    if (seedOptions.Demo)
    {
        CashierDemoSeeder cashierDemoSeeder = scope.ServiceProvider.GetRequiredService<CashierDemoSeeder>();
        await cashierDemoSeeder.SeedAsync();

        ReportDemoSeeder reportDemoSeeder = scope.ServiceProvider.GetRequiredService<ReportDemoSeeder>();
        await reportDemoSeeder.SeedAsync();
    }
```

Add `using Microsoft.Extensions.Options;` to `Program.cs` if absent.

- [ ] **Step 6: Verify demo OFF produces a clean database**

```bash
docker compose up -d postgres
docker exec rpom-postgres psql -U postgres -d postgres -c "DROP DATABASE IF EXISTS rpom;" -c "CREATE DATABASE rpom;"
cd src/Rpom.Api && ASPNETCORE_ENVIRONMENT=Development ASPNETCORE_URLS=http://localhost:5080 Seed__Demo=false dotnet run --no-launch-profile
```

In a second shell, once `/health` returns 200:

```bash
docker exec rpom-postgres psql -U postgres -d rpom -c \
  "SELECT (SELECT count(*) FROM staff_accounts) staff, (SELECT count(*) FROM items) items, (SELECT count(*) FROM tickets) tickets, (SELECT count(*) FROM permissions) perms;"
```

Expected: `staff = 1` (bootstrap Owner only), `items = 0`, `tickets = 0`, `perms = 69`.

- [ ] **Step 7: Verify demo ON still produces the full dataset**

Repeat Step 6 with `Seed__Demo=true`.

Expected: `staff = 39`, `items = 299`, `tickets = 74`, `perms = 69`.

- [ ] **Step 8: Commit**

```bash
git add src/Rpom.Infrastructure/Database/Seeding/SeedOptions.cs \
        src/Rpom.Infrastructure/DependencyInjection.cs \
        src/Rpom.Api/Program.cs src/Rpom.Api/appsettings.json compose.yaml
git commit -m "Gate demo data behind a Seed:Demo flag"
```

---

## Task 2: Extract `SystemLookupSeeder` from `LookupSeeder`

`LookupSeeder` currently seeds both system lookups and one restaurant's layout/menu. This task moves **only the three essential lookups** out; the rest stays in `LookupSeeder` until Task 3 relocates it.

**Files:**
- Create: `src/Rpom.Infrastructure/Database/Seeding/Essential/SystemLookupSeeder.cs`
- Move: `AccessSeeder.cs`, `ConfigValueSeeder.cs`, `RoundingConfigSeeder.cs` → `Essential/`
- Modify: `src/Rpom.Infrastructure/Database/Seeding/LookupSeeder.cs` (delete the three moved methods)
- Modify: `src/Rpom.Infrastructure/DependencyInjection.cs`, `src/Rpom.Api/Program.cs`
- Test: `tests/Rpom.Application.Tests/Seeding/SystemLookupSeederTests.cs`

- [ ] **Step 0: Move the three existing essential seeders into `Essential/`**

```bash
mkdir -p src/Rpom.Infrastructure/Database/Seeding/Essential
git mv src/Rpom.Infrastructure/Database/Seeding/AccessSeeder.cs \
       src/Rpom.Infrastructure/Database/Seeding/ConfigValueSeeder.cs \
       src/Rpom.Infrastructure/Database/Seeding/RoundingConfigSeeder.cs \
       src/Rpom.Infrastructure/Database/Seeding/Essential/
```

In each moved file change the namespace to `Rpom.Infrastructure.Database.Seeding.Essential`. Then fix every referencing file — `DependencyInjection.cs`, `Program.cs`, and any test — by adding `using Rpom.Infrastructure.Database.Seeding.Essential;`.

Verify nothing else still refers to the old namespace:

```bash
grep -rn "Seeding.AccessSeeder\|Seeding.ConfigValueSeeder\|Seeding.RoundingConfigSeeder" src/ tests/ | grep -v "Seeding.Essential"
```

Expected: no output.

Run: `dotnet build Rpom.slnx`
Expected: `0 Error(s)`

- [ ] **Step 1: Write the failing test**

```csharp
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Rpom.Domain.Sales;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Seeding;

public sealed class SystemLookupSeederTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(_db.GetConnectionString(),
                o => o.MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default).UseVector())
            .UseSnakeCaseNamingConvention()
            .Options;
        _ctx = new ApplicationDbContext(options);
        await _ctx.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    [Fact]
    public async Task Seeds_TheTwoPaymentMethodsThePaymentFlowLooksUp()
    {
        await SystemLookupSeeder.SeedCoreLookupsAsync(_ctx, DateTime.UtcNow, CancellationToken.None);

        var codes = await _ctx.PaymentMethods.Select(p => p.Code).ToListAsync();
        codes.Should().Contain(PaymentMethodCodes.Cash).And.Contain(PaymentMethodCodes.Qr);
    }

    [Fact]
    public async Task IsIdempotent_RunningTwiceDoesNotDuplicate()
    {
        var now = DateTime.UtcNow;
        await SystemLookupSeeder.SeedCoreLookupsAsync(_ctx, now, CancellationToken.None);
        await SystemLookupSeeder.SeedCoreLookupsAsync(_ctx, now, CancellationToken.None);

        int cash = await _ctx.PaymentMethods.CountAsync(p => p.Code == PaymentMethodCodes.Cash);
        cash.Should().Be(1);
    }

    [Fact]
    public async Task Seeds_DenominationsAndDocumentTypes()
    {
        await SystemLookupSeeder.SeedCoreLookupsAsync(_ctx, DateTime.UtcNow, CancellationToken.None);

        (await _ctx.Denominations.CountAsync()).Should().BeGreaterThan(0);
        (await _ctx.DocumentTypes.CountAsync()).Should().BeGreaterThan(0);
    }
}
```

- [ ] **Step 2: Run it to confirm it fails**

Run: `dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --filter "FullyQualifiedName~SystemLookupSeederTests"`
Expected: FAIL — `SystemLookupSeeder` does not exist.

- [ ] **Step 3: Create `SystemLookupSeeder`**

Move `SeedPaymentMethodsAsync`, `SeedDenominationsAsync`, and `SeedDocumentTypesAsync` verbatim out of `LookupSeeder.cs` (lines ~292-416) into the new file. Keep the row data byte-for-byte identical. Expose a static entry point so tests can call it without DI:

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Rpom.Domain.Sales;

namespace Rpom.Infrastructure.Database.Seeding.Essential;

/// <summary>
///     ESSENTIAL lookups — the system cannot operate without these regardless of environment.
///     PaymentMethods: CreateCashPayment/CreateQrPayment resolve CASH/QR by code and fail with
///     PaymentMethodMissing when absent. Denominations: OpenCashDrawer requires a non-empty cash
///     count. DocumentTypes: cash receive/payment vouchers reference them.
///     Per-row idempotent (see plan rule R12).
/// </summary>
public sealed class SystemLookupSeeder(
    IServiceScopeFactory serviceScopeFactory,
    ILogger<SystemLookupSeeder> logger)
{
    public async Task SeedAsync(CancellationToken ct = default)
    {
        using IServiceScope scope = serviceScopeFactory.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await SeedCoreLookupsAsync(db, DateTime.UtcNow, ct);
        logger.LogInformation("SystemLookupSeeder finished.");
    }

    public static async Task SeedCoreLookupsAsync(
        ApplicationDbContext db, DateTime now, CancellationToken ct)
    {
        await SeedPaymentMethodsAsync(db, now, ct);
        await SeedDenominationsAsync(db, now, ct);
        await SeedDocumentTypesAsync(db, now, ct);
    }

    // ... the three moved private static methods, unchanged ...
}
```

- [ ] **Step 4: Run the test to confirm it passes**

Run: `dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --filter "FullyQualifiedName~SystemLookupSeederTests"`
Expected: PASS — 3 tests.

- [ ] **Step 5: Register it and call it before the demo seeders**

In `DependencyInjection.cs` register `SystemLookupSeeder` alongside the others. In `Program.cs`, call it immediately after `AccessSeeder` and **remove** the three moved calls from `LookupSeeder.SeedAsync`.

- [ ] **Step 6: Verify a demo-off database still has payment methods**

```bash
docker exec rpom-postgres psql -U postgres -d postgres -c "DROP DATABASE IF EXISTS rpom;" -c "CREATE DATABASE rpom;"
# start the API with Seed__Demo=false, wait for /health, then:
docker exec rpom-postgres psql -U postgres -d rpom -c "SELECT code FROM payment_methods ORDER BY code;"
```

Expected: rows `CASH` and `QR`.

- [ ] **Step 7: Commit**

```bash
git add src/Rpom.Infrastructure/Database/Seeding/Essential/SystemLookupSeeder.cs \
        src/Rpom.Infrastructure/Database/Seeding/LookupSeeder.cs \
        src/Rpom.Infrastructure/DependencyInjection.cs src/Rpom.Api/Program.cs \
        tests/Rpom.Application.Tests/Seeding/SystemLookupSeederTests.cs
git commit -m "Extract essential system lookups from LookupSeeder"
```

---

## Task 3: Move the remaining `LookupSeeder` content into `DemoRestaurantSeeder`

Everything left in `LookupSeeder` — `Counters`, `Areas`, `Tables`, `Uoms`, `Shifts`, `CancellationReasons`, `KitchenStations` — is demo data per the layer decision. `Categories` and `Items` also remain there and move in Task 4.

**Files:**
- Create: `src/Rpom.Infrastructure/Database/Seeding/Demo/DemoRestaurantSeeder.cs`
- Modify: `src/Rpom.Infrastructure/Database/Seeding/LookupSeeder.cs`
- Test: `tests/Rpom.Application.Tests/Seeding/DemoRestaurantSeederTests.cs`

- [ ] **Step 1: Write the failing test — the rules that matter here are R7 (shift overlap) and R8 (layout)**

```csharp
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Seeding;

public sealed class DemoRestaurantSeederTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(_db.GetConnectionString(),
                o => o.MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default).UseVector())
            .UseSnakeCaseNamingConvention()
            .Options;
        _ctx = new ApplicationDbContext(options);
        await _ctx.Database.MigrateAsync();
        await DemoRestaurantSeeder.SeedLayoutAsync(_ctx, DateTime.UtcNow, CancellationToken.None);
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    [Fact] // R7 — shifts must not overlap, including across midnight
    public async Task Shifts_DoNotOverlap()
    {
        var shifts = await _ctx.Shifts.OrderBy(s => s.BeginTime).ToListAsync();
        shifts.Should().NotBeEmpty();

        foreach (var a in shifts)
        {
            foreach (var b in shifts.Where(x => x.Id != a.Id))
            {
                // Overlaps takes SIX args — each side needs its IsNextDay flag so a
                // midnight-wrapping shift is compared as two arcs.
                bool overlap = Rpom.Domain.Operations.ShiftSchedule.Overlaps(
                    a.BeginTime, a.EndTime, a.IsNextDay,
                    b.BeginTime, b.EndTime, b.IsNextDay);
                overlap.Should().BeFalse($"shift {a.Code} must not overlap {b.Code}");
            }
        }
    }

    [Fact] // R7 — IsNextDay must be set whenever the shift wraps past midnight
    public async Task Shifts_FlagNextDayWhenTheyWrap()
    {
        var shifts = await _ctx.Shifts.ToListAsync();
        shifts.Should().OnlyContain(s => s.EndTime >= s.BeginTime || s.IsNextDay);
    }

    [Fact] // R8 — service charge percentages stay inside decimal(5,2) business range
    public async Task Areas_HaveValidServiceChargePercents()
    {
        var areas = await _ctx.Areas.ToListAsync();
        areas.Should().NotBeEmpty();
        areas.Should().OnlyContain(a => a.ServiceChargePercent >= 0m && a.ServiceChargePercent <= 100m);
        areas.Should().OnlyContain(a => a.ServiceChargeVatPercent >= 0m && a.ServiceChargeVatPercent <= 100m);
    }

    [Fact] // R8 — every table belongs to a seeded area, codes are unique, seats > 0
    public async Task Tables_AreWellFormed()
    {
        var tables = await _ctx.Tables.ToListAsync();
        var areaIds = await _ctx.Areas.Select(a => a.Id).ToListAsync();

        tables.Should().NotBeEmpty();
        tables.Should().OnlyContain(t => t.SeatCount > 0);
        tables.Should().OnlyContain(t => areaIds.Contains(t.AreaId));
        tables.Select(t => t.Code).Should().OnlyHaveUniqueItems();
    }
}
```

- [ ] **Step 2: Run it to confirm it fails**

Run: `dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --filter "FullyQualifiedName~DemoRestaurantSeederTests"`
Expected: FAIL — `DemoRestaurantSeeder` does not exist.

- [ ] **Step 3: Create `DemoRestaurantSeeder`**

Move `SeedCountersAsync`, `SeedAreasAsync`, `SeedTablesAsync`, `SeedUomsAsync`, `SeedShiftsAsync`, `SeedCancellationReasonsAsync`, `SeedKitchenStationsAsync` from `LookupSeeder` into this file, unchanged, under namespace `Rpom.Infrastructure.Database.Seeding.Demo`. Expose:

```csharp
public static async Task SeedLayoutAsync(ApplicationDbContext db, DateTime now, CancellationToken ct)
{
    await SeedUomsAsync(db, now, ct);
    await SeedShiftsAsync(db, now, ct);
    await SeedCancellationReasonsAsync(db, now, ct);
    await SeedKitchenStationsAsync(db, now, ct);
    await SeedCountersAsync(db, now, ct);
    await SeedAreasAsync(db, now, ct);
    await SeedTablesAsync(db, now, ct);
}
```

Order matters: areas need counters, tables need areas.

- [ ] **Step 4: Run the test to confirm it passes**

Run: `dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --filter "FullyQualifiedName~DemoRestaurantSeederTests"`
Expected: PASS — 4 tests.

- [ ] **Step 5: Commit**

```bash
git add src/Rpom.Infrastructure/Database/Seeding/Demo/DemoRestaurantSeeder.cs \
        src/Rpom.Infrastructure/Database/Seeding/LookupSeeder.cs \
        tests/Rpom.Application.Tests/Seeding/DemoRestaurantSeederTests.cs
git commit -m "Move restaurant layout seeding into the demo layer"
```

---

## Task 4: Consolidate the menu into `DemoMenuSeeder`

Menu data is currently split across `LookupSeeder` (`Categories`, `Items`), `CashierDemoSeeder` (`Items`, `ChoiceCategories`, `SetMenus`, `AreaMenuCategories`) and `ReportDemoSeeder` (`Categories`, `Items`). This is the duplication that produced two `Món chính` categories. **One seeder owns all of it after this task.**

**Files:**
- Create: `src/Rpom.Infrastructure/Database/Seeding/Demo/DemoMenuSeeder.cs`
- Modify: `LookupSeeder.cs`, `CashierDemoSeeder.cs`, `ReportDemoSeeder.cs` (remove their menu methods)
- Test: `tests/Rpom.Application.Tests/Seeding/DemoMenuSeederTests.cs`

- [ ] **Step 1: Write the failing test — enforces R1, R2, R6**

```csharp
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Seeding;

public sealed class DemoMenuSeederTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(_db.GetConnectionString(),
                o => o.MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default).UseVector())
            .UseSnakeCaseNamingConvention()
            .Options;
        _ctx = new ApplicationDbContext(options);
        await _ctx.Database.MigrateAsync();
        var now = DateTime.UtcNow;
        await DemoRestaurantSeeder.SeedLayoutAsync(_ctx, now, CancellationToken.None);
        await DemoMenuSeeder.SeedMenuAsync(_ctx, now, CancellationToken.None);
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    [Fact] // R1 — every path ends with ';' and a child path extends its parent's
    public async Task Categories_HaveWellFormedPaths()
    {
        var cats = await _ctx.Categories.ToListAsync();
        cats.Should().NotBeEmpty();
        cats.Should().OnlyContain(c => c.Path.EndsWith(";"));
        cats.Should().OnlyContain(c => c.Path.EndsWith($"{c.Id};"));

        var byId = cats.ToDictionary(c => c.Id);
        foreach (var c in cats.Where(x => x.ParentId != null))
        {
            var parent = byId[c.ParentId!.Value];
            c.Path.Should().Be($"{parent.Path}{c.Id};");
            c.Level.Should().Be((short)(parent.Level + 1));
        }
        foreach (var c in cats.Where(x => x.ParentId == null))
        {
            c.Level.Should().Be((short)0);
        }
    }

    [Fact] // R1 — no category code appears twice
    public async Task Categories_HaveUniqueCodes()
    {
        var codes = await _ctx.Categories.Select(c => c.Code).ToListAsync();
        codes.Should().OnlyHaveUniqueItems();
    }

    [Fact] // R2 — PrepMinutes required 1..600, VAT 0..100, base UoM set
    public async Task Items_SatisfyCreateItemRules()
    {
        var items = await _ctx.Items.ToListAsync();
        items.Should().NotBeEmpty();
        items.Should().OnlyContain(i => i.VatPercent >= 0m && i.VatPercent <= 100m);
        items.Should().OnlyContain(i => i.BaseUomId > 0);
        items.Should().OnlyContain(i => i.PrepMinutes != null && i.PrepMinutes >= 1 && i.PrepMinutes <= 600);
        items.Select(i => i.Code).Should().OnlyHaveUniqueItems();
    }

    [Fact] // R2 — exactly one main category per item
    public async Task Items_HaveExactlyOneMainCategory()
    {
        var grouped = await _ctx.ItemCategories
            .GroupBy(ic => ic.ItemId)
            .Select(g => new { ItemId = g.Key, Main = g.Count(x => x.IsMain) })
            .ToListAsync();

        grouped.Should().NotBeEmpty();
        grouped.Should().OnlyContain(x => x.Main == 1);
    }

    [Fact] // R6 — modifier bounds must be satisfiable inside their choice category
    public async Task ChoiceCategories_HaveSatisfiableModifierBounds()
    {
        var ccs = await _ctx.ChoiceCategories.ToListAsync();
        foreach (var cc in ccs)
        {
            var mods = await _ctx.Modifiers.Where(m => m.ChoiceCategoryId == cc.Id).ToListAsync();
            if (mods.Count == 0) continue;

            mods.Should().OnlyContain(m => m.MinPerModifier >= 0);
            mods.Should().OnlyContain(m => m.MaxPerModifier >= 1);
            mods.Should().OnlyContain(m => m.MinPerModifier <= m.MaxPerModifier);

            if (cc.MaxChoice != null)
            {
                mods.Should().OnlyContain(m => m.MaxPerModifier <= cc.MaxChoice!.Value);
                mods.Sum(m => m.MinPerModifier).Should().BeLessThanOrEqualTo(cc.MaxChoice!.Value);
            }
            if (cc.MinChoice != null && cc.MaxChoice != null)
            {
                cc.MinChoice!.Value.Should().BeLessThanOrEqualTo(cc.MaxChoice!.Value);
            }
        }
    }

    [Fact] // R8 — every area can actually serve a menu
    public async Task EveryArea_ResolvesANonEmptyMenu()
    {
        var areaIds = await _ctx.Areas.Select(a => a.Id).ToListAsync();
        foreach (int areaId in areaIds)
        {
            var paths = await _ctx.AreaMenuCategories
                .Where(amc => amc.AreaId == areaId)
                .Select(amc => amc.Category.Path)
                .ToListAsync();
            paths.Should().NotBeEmpty($"area {areaId} must map to at least one category");
        }
    }
}
```

- [ ] **Step 2: Run it to confirm it fails**

Run: `dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --filter "FullyQualifiedName~DemoMenuSeederTests"`
Expected: FAIL — `DemoMenuSeeder` does not exist.

- [ ] **Step 3: Build `DemoMenuSeeder` as the single owner**

Merge the menu content from all three old seeders. Resolve the two known collisions:
- `Món chính` exists as both `MON_CHINH` (ReportDemoSeeder) and `MONCHINH` (CashierDemoSeeder). **Keep `MONCHINH`** — it is the one the larger 288-item catalog uses — and delete `MON_CHINH`. Same for `DO_UONG` vs `DOUONG`, `KHAI_VI` vs `KHAIVI`, `TRANG_MIENG` vs `TRANGMIENG`.
- Report demo's five items (`PHO_BO`, `COM_GA`, `BIA_TIGER`, `TRA_DA`, `CHE_BA_MAU`) must be re-pointed at the surviving category codes.

Categories must be written with the two-phase save from R1:

```csharp
private static async Task<Category> UpsertCategoryAsync(
    ApplicationDbContext db, string code, string name, Category? parent, short displayOrder,
    DateTime now, CancellationToken ct)
{
    var existing = await db.Categories.FirstOrDefaultAsync(c => c.Code == code, ct);
    if (existing is not null) return existing;

    var cat = db.Categories.Add(new Category
    {
        Code = code,
        Name = name,
        ParentId = parent?.Id,
        Path = "",                                     // needs the generated Id
        Level = (short)(parent is null ? 0 : parent.Level + 1),
        DisplayOrder = displayOrder,
        CreatedAt = now,
        UpdatedAt = now,
    }).Entity;
    await db.SaveChangesAsync(ct);

    // R1: "<parentPath><id>;" — mirrors CategoryTreeHelpers.ComputePath.
    cat.Path = parent is null ? $"{cat.Id};" : $"{parent.Path}{cat.Id};";
    await db.SaveChangesAsync(ct);
    return cat;
}
```

Map every area to the sellable root so the whole catalog resolves by subtree (R8):

```csharp
private static async Task SeedAreaMenuCategoriesAsync(
    ApplicationDbContext db, DateTime now, CancellationToken ct)
{
    Category? root = await db.Categories.FirstOrDefaultAsync(c => c.Code == "HANG_BAN", ct);
    if (root is null) return;

    var areaIds = await db.Areas.Select(a => a.Id).ToListAsync(ct);
    foreach (int areaId in areaIds)
    {
        bool exists = await db.AreaMenuCategories
            .AnyAsync(x => x.AreaId == areaId && x.CategoryId == root.Id, ct);
        if (!exists)
        {
            db.AreaMenuCategories.Add(new AreaMenuCategory
            {
                AreaId = areaId, CategoryId = root.Id, CreatedAt = now,
            });
        }
    }
    await db.SaveChangesAsync(ct);
}
```

Expose `public static async Task SeedMenuAsync(ApplicationDbContext db, DateTime now, CancellationToken ct)` running: categories → items + item-categories → uom conversions → choice categories + modifiers → set menus → area-menu-categories.

- [ ] **Step 4: Run the test to confirm it passes**

Run: `dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --filter "FullyQualifiedName~DemoMenuSeederTests"`
Expected: PASS — 6 tests.

- [ ] **Step 5: Commit**

```bash
git add src/Rpom.Infrastructure/Database/Seeding/Demo/DemoMenuSeeder.cs \
        src/Rpom.Infrastructure/Database/Seeding/LookupSeeder.cs \
        src/Rpom.Infrastructure/Database/Seeding/CashierDemoSeeder.cs \
        src/Rpom.Infrastructure/Database/Seeding/ReportDemoSeeder.cs \
        tests/Rpom.Application.Tests/Seeding/DemoMenuSeederTests.cs
git commit -m "Consolidate menu seeding under a single owner"
```

---

## Task 5: Consolidate pricing into `DemoPricingSeeder`

**Files:**
- Create: `src/Rpom.Infrastructure/Database/Seeding/Demo/DemoPricingSeeder.cs`
- Modify: `CashierDemoSeeder.cs` (remove pricing methods)
- Test: `tests/Rpom.Application.Tests/Seeding/DemoPricingSeederTests.cs`

- [ ] **Step 1: Write the failing test — enforces R4 and R5**

```csharp
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Rpom.Domain.Operations;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Seeding;

public sealed class DemoPricingSeederTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(_db.GetConnectionString(),
                o => o.MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default).UseVector())
            .UseSnakeCaseNamingConvention()
            .Options;
        _ctx = new ApplicationDbContext(options);
        await _ctx.Database.MigrateAsync();
        var now = DateTime.UtcNow;
        await DemoRestaurantSeeder.SeedLayoutAsync(_ctx, now, CancellationToken.None);
        await DemoMenuSeeder.SeedMenuAsync(_ctx, now, CancellationToken.None);
        await DemoPricingSeeder.SeedPricingAsync(_ctx, now, CancellationToken.None);
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    [Fact] // R4 — DayMask only uses bits 0..6 (Mon..Sun)
    public async Task PriceVariants_UseValidDayMask()
    {
        var variants = await _ctx.PriceVariants.ToListAsync();
        variants.Should().NotBeEmpty();
        variants.Should().OnlyContain(v => v.DayMask == null || (v.DayMask >= 1 && v.DayMask <= 127));
    }

    [Fact] // R4 — an area-scoped variant must actually list its areas
    public async Task ScopedPriceVariants_ListTheirAreas()
    {
        var scoped = await _ctx.PriceVariants.Where(v => !v.AppliesToAllAreas).ToListAsync();
        foreach (var v in scoped)
        {
            (await _ctx.PriceVariantAreas.CountAsync(a => a.PriceVariantId == v.Id))
                .Should().BeGreaterThan(0, $"variant {v.Code} is area-scoped so it must name areas");
        }
    }

    [Fact] // R4 — at most one always-on variant per table, else prices are ambiguous
    public async Task AtMostOneUnboundedVariantPerPriceTable()
    {
        var groups = await _ctx.PriceVariants
            .Where(v => v.IsActive && v.BeginTime == null && v.EndTime == null && v.DayMask == null && v.AppliesToAllAreas)
            .GroupBy(v => v.PriceTableId)
            .Select(g => new { TableId = g.Key, Count = g.Count() })
            .ToListAsync();

        groups.Should().OnlyContain(g => g.Count <= 1);
    }

    [Fact] // R4 — prices are positive
    public async Task PriceEntries_ArePositive()
    {
        var entries = await _ctx.PriceEntries.ToListAsync();
        entries.Should().NotBeEmpty();
        entries.Should().OnlyContain(e => e.Price > 0m);
    }

    [Fact] // R5 — condition fields must match the policy discount type
    public async Task DiscountConditions_MatchTheirDiscriminator()
    {
        var policies = await _ctx.DiscountPolicies.ToListAsync();
        policies.Should().NotBeEmpty();

        foreach (var p in policies)
        {
            var conds = await _ctx.DiscountPolicyConditions.Where(c => c.DiscountPolicyId == p.Id).ToListAsync();
            conds.Should().NotBeEmpty($"policy {p.Code} needs at least one condition");

            foreach (var c in conds)
            {
                if (p.DiscountType == DiscountType.TicketThreshold)
                {
                    c.ThresholdAmount.Should().NotBeNull().And.BePositive();
                    c.ItemId.Should().BeNull();
                    c.QuantityThreshold.Should().BeNull();
                }
                else
                {
                    c.ItemId.Should().NotBeNull();
                    c.QuantityThreshold.Should().NotBeNull().And.BePositive();
                    c.ThresholdAmount.Should().BeNull();
                }

                if (c.ApplyType == DiscountApplyType.Percent)
                {
                    c.DiscountValue.Should().BeInRange(0m, 100m);
                }
                c.DiscountValue.Should().BeGreaterThanOrEqualTo(0m);
            }
        }
    }

    [Fact] // R5 — no two conditions share a trigger key
    public async Task DiscountConditions_HaveNoDuplicateTriggers()
    {
        var policies = await _ctx.DiscountPolicies.ToListAsync();
        foreach (var p in policies)
        {
            var conds = await _ctx.DiscountPolicyConditions.Where(c => c.DiscountPolicyId == p.Id).ToListAsync();
            var keys = conds.Select(c => (c.ThresholdAmount, c.ItemId, c.QuantityThreshold, c.AreaId)).ToList();
            keys.Should().OnlyHaveUniqueItems($"policy {p.Code} has ambiguous duplicate triggers");
        }
    }
}
```

- [ ] **Step 2: Run it to confirm it fails**

Run: `dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --filter "FullyQualifiedName~DemoPricingSeederTests"`
Expected: FAIL — `DemoPricingSeeder` does not exist.

- [ ] **Step 3: Create `DemoPricingSeeder`**

Move `SeedPriceTableAsync` / price-variant / price-entry / discount-policy methods out of `CashierDemoSeeder`. Replace the table-level guard `if (await db.PriceTables.AnyAsync(ct)) return;` with per-row guards (R12). Expose `public static async Task SeedPricingAsync(ApplicationDbContext db, DateTime now, CancellationToken ct)`.

- [ ] **Step 4: Run the test to confirm it passes**

Run: `dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --filter "FullyQualifiedName~DemoPricingSeederTests"`
Expected: PASS — 6 tests.

- [ ] **Step 5: Commit**

```bash
git add src/Rpom.Infrastructure/Database/Seeding/Demo/DemoPricingSeeder.cs \
        src/Rpom.Infrastructure/Database/Seeding/CashierDemoSeeder.cs \
        tests/Rpom.Application.Tests/Seeding/DemoPricingSeederTests.cs
git commit -m "Consolidate pricing and discount seeding under a single owner"
```

---

## Task 6: Consolidate staff into `DemoStaffSeeder`

**Files:**
- Create: `src/Rpom.Infrastructure/Database/Seeding/Demo/DemoStaffSeeder.cs`
- Modify: `CashierDemoSeeder.cs`, `ReportDemoSeeder.cs`
- Modify: `tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj`
- Test: `tests/Rpom.Application.Tests/Seeding/DemoStaffSeederTests.cs`

- [ ] **Step 0: Add the BCrypt package reference to the test project**

The password-hash assertion needs BCrypt, which the test project does not currently reference (the
version is already pinned centrally in `Directory.Packages.props`, so no version attribute here).
In `tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj`, inside the existing
`<ItemGroup>` of `PackageReference` entries, add:

```xml
    <PackageReference Include="BCrypt.Net-Next" />
```

Run: `dotnet build tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj`
Expected: `0 Error(s)`

- [ ] **Step 1: Write the failing test — enforces R9**

```csharp
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Rpom.Infrastructure.Database;
using Rpom.Infrastructure.Database.Seeding.Essential;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Seeding;

public sealed class DemoStaffSeederTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(_db.GetConnectionString(),
                o => o.MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default).UseVector())
            .UseSnakeCaseNamingConvention()
            .Options;
        _ctx = new ApplicationDbContext(options);
        await _ctx.Database.MigrateAsync();
        // Roles come from the essential layer; seed them first.
        await AccessSeeder.SeedRolesAndCatalogAsync(_ctx, DateTime.UtcNow, CancellationToken.None);
        await DemoStaffSeeder.SeedStaffAsync(_ctx, DateTime.UtcNow, CancellationToken.None);
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    [Fact] // R9 — a demo account's role must match what its username implies
    public async Task DemoAccounts_CarryTheRoleTheirNameImplies()
    {
        var expected = new Dictionary<string, string>
        {
            ["owner01"] = "OWNER",
            ["manager01"] = "MANAGER",
            ["cashier01"] = "CASHIER",
            ["order01"] = "ORDER_STAFF",
            ["kitchen01"] = "KITCHEN_STAFF",
        };

        foreach (var (username, roleCode) in expected)
        {
            var actual = await _ctx.StaffAccounts
                .Where(s => s.Username == username)
                .Select(s => s.Role.Code)
                .FirstOrDefaultAsync();
            actual.Should().Be(roleCode, $"{username} must be seeded as {roleCode}");
        }
    }

    [Fact] // R9 — accounts meant to log in need a real BCrypt hash
    public async Task LoginAccounts_HaveRealBcryptHashes()
    {
        var hashes = await _ctx.StaffAccounts
            .Where(s => s.Username.StartsWith("owner") || s.Username.StartsWith("manager")
                     || s.Username.StartsWith("cashier") || s.Username.StartsWith("order")
                     || s.Username.StartsWith("kitchen"))
            .Select(s => s.PasswordHash)
            .ToListAsync();

        hashes.Should().NotBeEmpty();
        hashes.Should().OnlyContain(h => BCrypt.Net.BCrypt.Verify("123", h));
    }

    [Fact] // R9 — every granted permission code exists in the catalog
    public async Task GrantedPermissions_ExistInTheCatalog()
    {
        int orphaned = await _ctx.StaffAccountPermissions
            .CountAsync(sap => !_ctx.Permissions.Any(p => p.Id == sap.PermissionId));
        orphaned.Should().Be(0);
    }

    [Fact] // R9 — no username collisions across seeders
    public async Task Usernames_AreUnique()
    {
        var names = await _ctx.StaffAccounts.Select(s => s.Username).ToListAsync();
        names.Should().OnlyHaveUniqueItems();
    }
}
```

- [ ] **Step 2: Run it to confirm it fails**

Run: `dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --filter "FullyQualifiedName~DemoStaffSeederTests"`
Expected: FAIL — `DemoStaffSeeder` does not exist.

- [ ] **Step 3: Create `DemoStaffSeeder`**

Move the roster generation, permission grants and page-access grants from `CashierDemoSeeder`. Also absorb `ReportDemoSeeder`'s four fixture accounts (`manager`, `thungan1`, `phucvu1`, `phucvu2`) so `StaffAccounts` has one owner. Keep their placeholder hash and the comment explaining they are fixtures, and keep their corrected roles (MANAGER / CASHIER / ORDER_STAFF / KITCHEN_STAFF).

If `AccessSeeder` has no static entry point for tests, add one:

```csharp
public static async Task SeedRolesAndCatalogAsync(
    ApplicationDbContext db, DateTime now, CancellationToken ct)
{
    await SeedPermissionGroupsAsync(db, ct);
    await SeedPermissionsAsync(db, ct);
    await SeedModulesAndPagesAsync(db, ct);
    await SeedRolesAsync(db, now, ct);
}
```

- [ ] **Step 4: Run the test to confirm it passes**

Run: `dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --filter "FullyQualifiedName~DemoStaffSeederTests"`
Expected: PASS — 4 tests.

- [ ] **Step 5: Commit**

```bash
git add src/Rpom.Infrastructure/Database/Seeding/Demo/DemoStaffSeeder.cs \
        src/Rpom.Infrastructure/Database/Seeding/Essential/AccessSeeder.cs \
        src/Rpom.Infrastructure/Database/Seeding/CashierDemoSeeder.cs \
        src/Rpom.Infrastructure/Database/Seeding/ReportDemoSeeder.cs \
        tests/Rpom.Application.Tests/Seeding/DemoStaffSeederTests.cs
git commit -m "Consolidate demo staff seeding under a single owner"
```

---

## Task 7: Move operational history into `DemoOperationsSeeder`

**Files:**
- Create: `src/Rpom.Infrastructure/Database/Seeding/Demo/DemoOperationsSeeder.cs`
- Modify: `ReportDemoSeeder.cs` (becomes empty and is deleted in Task 8)
- Test: `tests/Rpom.Application.Tests/Seeding/DemoOperationsSeederTests.cs`

- [ ] **Step 1: Write the failing test — enforces R11 snapshots and referential sanity**

```csharp
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Rpom.Infrastructure.Database;
using Rpom.Infrastructure.Database.Seeding.Essential;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Seeding;

public sealed class DemoOperationsSeederTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(_db.GetConnectionString(),
                o => o.MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default).UseVector())
            .UseSnakeCaseNamingConvention()
            .Options;
        _ctx = new ApplicationDbContext(options);
        await _ctx.Database.MigrateAsync();
        var now = DateTime.UtcNow;
        await AccessSeeder.SeedRolesAndCatalogAsync(_ctx, now, CancellationToken.None);
        await SystemLookupSeeder.SeedCoreLookupsAsync(_ctx, now, CancellationToken.None);
        await DemoRestaurantSeeder.SeedLayoutAsync(_ctx, now, CancellationToken.None);
        await DemoMenuSeeder.SeedMenuAsync(_ctx, now, CancellationToken.None);
        await DemoPricingSeeder.SeedPricingAsync(_ctx, now, CancellationToken.None);
        await DemoStaffSeeder.SeedStaffAsync(_ctx, now, CancellationToken.None);
        await DemoOperationsSeeder.SeedHistoryAsync(_ctx, now, CancellationToken.None);
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    [Fact] // reports need closed tickets with invoices
    public async Task Seeds_ClosedTicketsWithInvoices()
    {
        (await _ctx.Tickets.CountAsync()).Should().BeGreaterThan(0);
        (await _ctx.TicketInvoices.CountAsync()).Should().BeGreaterThan(0);
    }

    [Fact] // R11 — ticket lines carry snapshots, not just FKs
    public async Task OrderItems_CarrySnapshotFields()
    {
        var lines = await _ctx.OrderItems.Take(50).ToListAsync();
        if (lines.Count == 0) return;

        lines.Should().OnlyContain(l => !string.IsNullOrWhiteSpace(l.ItemCode));
        lines.Should().OnlyContain(l => !string.IsNullOrWhiteSpace(l.ItemName));
        lines.Should().OnlyContain(l => !string.IsNullOrWhiteSpace(l.UomCode));
        lines.Should().OnlyContain(l => l.UnitPrice >= 0m);
        lines.Should().OnlyContain(l => l.VatPercent >= 0m && l.VatPercent <= 100m);
    }

    [Fact] // a drawer session must reference a real staff account and shift
    public async Task CashDrawerSessions_ReferenceRealStaffAndShift()
    {
        var sessions = await _ctx.CashDrawerSessions.ToListAsync();
        sessions.Should().NotBeEmpty();

        var staffIds = await _ctx.StaffAccounts.Select(s => s.Id).ToListAsync();
        var shiftIds = await _ctx.Shifts.Select(s => s.Id).ToListAsync();

        sessions.Should().OnlyContain(s => staffIds.Contains(s.OpenedByStaffAccountId));
        sessions.Should().OnlyContain(s => shiftIds.Contains(s.ShiftId));
    }

    [Fact] // seeded history must not leave tables locked or tickets dangling open
    public async Task LeavesNoOpenTicketsOrTableLocks()
    {
        (await _ctx.Tickets.CountAsync(t => t.Status == "OPEN")).Should().Be(0);
        (await _ctx.TableLocks.CountAsync()).Should().Be(0);
    }
}
```

- [ ] **Step 2: Run it to confirm it fails**

Run: `dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --filter "FullyQualifiedName~DemoOperationsSeederTests"`
Expected: FAIL — `DemoOperationsSeeder` does not exist.

- [ ] **Step 3: Create `DemoOperationsSeeder`**

Move `SeedDayDataAsync` and its helpers from `ReportDemoSeeder`. It must **read** counters/areas/tables/items/staff/payment-methods rather than creating them — every `db.X.Add` for those tables is deleted, replaced with lookups. Expose `public static async Task SeedHistoryAsync(ApplicationDbContext db, DateTime now, CancellationToken ct)`.

- [ ] **Step 4: Run the test to confirm it passes**

Run: `dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --filter "FullyQualifiedName~DemoOperationsSeederTests"`
Expected: PASS — 4 tests.

- [ ] **Step 5: Commit**

```bash
git add src/Rpom.Infrastructure/Database/Seeding/Demo/DemoOperationsSeeder.cs \
        src/Rpom.Infrastructure/Database/Seeding/ReportDemoSeeder.cs \
        tests/Rpom.Application.Tests/Seeding/DemoOperationsSeederTests.cs
git commit -m "Move operational history into the demo layer"
```

---

## Task 8: Wire the orchestrator and delete the old seeders

**Files:**
- Create: `src/Rpom.Infrastructure/Database/Seeding/Demo/DemoDataSeeder.cs`
- Delete: `LookupSeeder.cs`, `CashierDemoSeeder.cs`, `ReportDemoSeeder.cs`
- Modify: `DependencyInjection.cs`, `Program.cs`

- [ ] **Step 1: Create the orchestrator**

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Rpom.Infrastructure.Database.Seeding.Demo;

/// <summary>
///     Owns demo-data run order. Each step owns its tables exclusively (see the seed separation
///     plan): layout → menu → pricing → staff → operational history. Only runs when Seed:Demo.
/// </summary>
public sealed class DemoDataSeeder(
    IServiceScopeFactory serviceScopeFactory,
    ILogger<DemoDataSeeder> logger)
{
    public async Task SeedAsync(CancellationToken ct = default)
    {
        using IServiceScope scope = serviceScopeFactory.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        DateTime now = DateTime.UtcNow;

        await DemoRestaurantSeeder.SeedLayoutAsync(db, now, ct);
        await DemoMenuSeeder.SeedMenuAsync(db, now, ct);
        await DemoPricingSeeder.SeedPricingAsync(db, now, ct);
        await DemoStaffSeeder.SeedStaffAsync(db, now, ct);
        await DemoOperationsSeeder.SeedHistoryAsync(db, now, ct);

        logger.LogInformation("DemoDataSeeder finished — {Tickets} tickets, {Items} items.",
            await db.Tickets.CountAsync(ct), await db.Items.CountAsync(ct));
    }
}
```

- [ ] **Step 2: Replace the seeder block in `Program.cs`**

```csharp
await using (AsyncServiceScope scope = app.Services.CreateAsyncScope())
{
    // ── ESSENTIAL — every environment ──
    await scope.ServiceProvider.GetRequiredService<AccessSeeder>().SeedAsync();
    await scope.ServiceProvider.GetRequiredService<SystemLookupSeeder>().SeedAsync();
    await scope.ServiceProvider.GetRequiredService<ConfigValueSeeder>().SeedAsync();
    await scope.ServiceProvider.GetRequiredService<RoundingConfigSeeder>().SeedAsync();

    // ── DEMO — opt in via Seed:Demo ──
    var seedOptions = scope.ServiceProvider.GetRequiredService<IOptions<SeedOptions>>().Value;
    if (seedOptions.Demo)
    {
        await scope.ServiceProvider.GetRequiredService<DemoDataSeeder>().SeedAsync();
    }
}
```

- [ ] **Step 3: Delete the three old seeders and their DI registrations**

```bash
git rm src/Rpom.Infrastructure/Database/Seeding/LookupSeeder.cs \
       src/Rpom.Infrastructure/Database/Seeding/CashierDemoSeeder.cs \
       src/Rpom.Infrastructure/Database/Seeding/ReportDemoSeeder.cs
```

Remove their `AddScoped` lines from `DependencyInjection.cs` and add `SystemLookupSeeder` + `DemoDataSeeder`.

- [ ] **Step 4: Verify the build and the whole suite**

Run: `dotnet build Rpom.slnx`
Expected: `0 Error(s)`

Run: `dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj`
Expected: all tests pass, including the five new seeding test classes.

- [ ] **Step 5: Verify a fresh demo-on database end to end**

```bash
docker exec rpom-postgres psql -U postgres -d postgres -c "DROP DATABASE IF EXISTS rpom;" -c "CREATE DATABASE rpom;"
# start the API with Seed__Demo=true, wait for /health = 200, then:
docker exec rpom-postgres psql -U postgres -d rpom -c \
  "SELECT (SELECT count(*) FROM staff_accounts) staff, (SELECT count(*) FROM items) items,
          (SELECT count(*) FROM tickets) tickets, (SELECT count(*) FROM categories) cats;"
```

Expected: `staff = 39`, `items ≈ 299`, `tickets = 74`, and **`cats` lower than before** because the four duplicate category codes were removed in Task 4.

Then confirm every area still serves a menu:

```bash
TOK=$(curl -s -X POST http://localhost:5080/api/auth/login -H 'Content-Type: application/json' \
  -d '{"username":"cashier01","password":"123"}' | python3 -c "import sys,json;print(json.load(sys.stdin)['data']['accessToken'])")
for t in 1 4 6 10 14 18; do
  echo -n "table $t: "
  curl -s "http://localhost:5080/api/cashier/menu?tableId=$t" -H "Authorization: Bearer $TOK" \
    | python3 -c "import sys,json;print(len(json.load(sys.stdin)['data']['items']),'items')"
done
```

Expected: every table reports a non-zero item count.

- [ ] **Step 6: Commit**

```bash
git add -A src/Rpom.Infrastructure/Database/Seeding src/Rpom.Api/Program.cs \
        src/Rpom.Infrastructure/DependencyInjection.cs
git commit -m "Replace the three mixed seeders with an essential/demo split"
```

---

## Task 9: Document the split

**Files:**
- Modify: `CLAUDE.md` (add a seeding section)
- Modify: `CHANGES.md`
- Modify: `~/CapstoneProject/docs/07-features/14-configuration-sync.md`

- [ ] **Step 1: Add a seeding rule to `CLAUDE.md`**

Insert a new numbered section after §17 (Migration Workflow):

```markdown
## 17.1 Seeding (BLOCKING)

Two layers, under `src/Rpom.Infrastructure/Database/Seeding/`:

- **`Essential/`** — always runs. Access catalog, bootstrap Owner, `PaymentMethods` (CASH/QR),
  `Denominations`, `DocumentTypes`, `ConfigValues`, `RoundingConfigs`. The system cannot operate
  without these.
- **`Demo/`** — runs only when `Seed:Demo=true` (set in `compose.yaml`; default false). Restaurant
  layout, `Uoms`, `Shifts`, `CancellationReasons`, `KitchenStations`, menu, pricing, staff roster,
  operational history.

**Rules:**
- **One table, one seeder.** Never write a table another seeder owns — read it instead. Cross-seeder
  writes previously caused three production-visible data bugs.
- **Per-row idempotency.** Guard with `FirstOrDefaultAsync` on the natural key. Never
  `if (await db.X.AnyAsync()) return;` — it short-circuits a whole block.
- **Never update or delete** existing rows; the Owner may have edited them.
- Seeders bypass FluentValidation, so seeded rows must satisfy the validators by hand. The full rule
  list lives in `docs/superpowers/plans/2026-07-29-seed-data-separation-plan.md` (§DATA RULES).
```

- [ ] **Step 2: Add a `CHANGES.md` entry**

```markdown
## Seed data split into essential vs demo (2026-07-29)

- `Seeding/Essential/` always runs; `Seeding/Demo/` runs only when `Seed:Demo=true` (on in `compose.yaml`, off by default).
- `LookupSeeder`, `CashierDemoSeeder` and `ReportDemoSeeder` are replaced by `SystemLookupSeeder` plus five demo seeders behind `DemoDataSeeder`; every table now has exactly one owner, removing the run-order coupling behind three earlier data bugs.
- Uoms, Shifts, CancellationReasons and KitchenStations are demo data by decision — a non-demo database has none, so the Owner must create them before items or cancellations work.
- New seeding tests assert the data rules (category paths, item PrepMinutes/VAT, modifier bounds, discount discriminators, shift overlap, staff roles).
```

- [ ] **Step 3: Commit**

```bash
git add CLAUDE.md CHANGES.md
git commit -m "Document the essential/demo seed split"
```

---

## Verification checklist (run after Task 9)

- [ ] `Seed__Demo=false` on a fresh database: API boots, `/health` 200, `staff_accounts = 1`, `items = 0`, `permissions = 69`.
- [ ] `Seed__Demo=true` on a fresh database: API boots, all six areas resolve a non-empty menu, `tickets = 74`.
- [ ] Running the API twice against the same database changes no row counts (idempotency).
- [ ] `dotnet test` fully green.
- [ ] `grep -rn "db\.\w*\.Add" src/Rpom.Infrastructure/Database/Seeding/` shows each table written in exactly one file.
