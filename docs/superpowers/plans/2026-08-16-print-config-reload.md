# Print Configuration Reload Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Restore each cashier and kitchen print-type-to-printer mapping after a page reload while keeping unavailable configured printers visible.

**Architecture:** Extend the existing scope-specific printer-list query responses with `configs`, loaded directly from `PrintConfigs` without joining active printers. Keep the React panel on one request per open, transform the returned mappings into controlled-select state through tested pure helpers, and render a disabled warning option for a configured printer that is no longer active.

**Tech Stack:** ASP.NET Core 10, EF Core, PostgreSQL/Testcontainers, xUnit/FluentAssertions, React 19, TypeScript 6, Vite 8, Node built-in assertions.

## Global Constraints

- Keep the existing `GET /api/cashier/printers` and `GET /api/kitchen/printers` routes; do not add a new route.
- Preserve the current `PUT /api/cashier/print-config` request and save behavior.
- Keep counter and kitchen-station mappings isolated by their scope id.
- Return saved mappings even when the matching registered printer is inactive.
- Do not change printer registration, print-job enqueueing, permissions, migrations, or domain versions.
- Backend query/response records remain nested inside each use-case file; do not create shared DTOs.
- UI strings are Vietnamese; identifiers and comments are English.
- Preserve the user's untracked `Rpom-backend/database.dbml` file and all unrelated worktree changes.

---

## File Structure

### Rpom-backend

- Create `tests/Rpom.Application.Tests/Operations/GetCounterPrintersTests.cs`: counter-scope response regression tests.
- Modify `tests/Rpom.Application.Tests/Operations/GetKitchenStationPrintersTests.cs`: kitchen-scope configuration regression tests.
- Modify `src/Rpom.Application/Printing/GetCounterPrinters/GetCounterPrinters.cs`: return active printers plus counter mappings.
- Modify `src/Rpom.Application/Printing/GetKitchenStationPrinters/GetKitchenStationPrinters.cs`: return active printers plus station mappings.

### Operations-Management-System-FE

- Modify `src/services/printService.ts`: declare the expanded API response contract.
- Create `src/components/PrintConfigPanel/printConfigState.ts`: pure mapping and unavailable-printer helpers.
- Create `src/components/PrintConfigPanel/printConfigState.test.ts`: framework-free regression tests for those helpers.
- Modify `src/components/PrintConfigPanel/PrintConfigPanel.tsx`: hydrate selects and display inactive mappings.

---

### Task 1: Return counter print mappings

**Files:**

- Create: `tests/Rpom.Application.Tests/Operations/GetCounterPrintersTests.cs`
- Modify: `src/Rpom.Application/Printing/GetCounterPrinters/GetCounterPrinters.cs`

**Interfaces:**

- Consumes: `GetCounterPrinters.Query(int CounterId)` and `IDbContext.Printers` / `IDbContext.PrintConfigs`.
- Produces: `GetCounterPrinters.Response(Printers, Configs)` where `Configs` is `IReadOnlyList<PrintConfigItem>` and `PrintConfigItem` is `(string PrintType, string PrinterName)`.

- [ ] **Step 1: Write the failing counter-scope test**

Create the complete test file:

```csharp
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Rpom.Application.Printing.GetCounterPrinters;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Operations;

public sealed class GetCounterPrintersTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private int _counterId;
    private int _otherCounterId;
    private static readonly DateTime Now = new(2026, 8, 16, 10, 0, 0, DateTimeKind.Utc);

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(_db.GetConnectionString(),
                o => o.MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default)
                    .UseVector())
            .UseSnakeCaseNamingConvention()
            .Options;
        _ctx = new ApplicationDbContext(options);
        await _ctx.Database.MigrateAsync();

        var requestedCounter = new Counter
        {
            Name = "Quay 1", DisplayOrder = 1, IsActive = true,
            CreatedAt = Now, UpdatedAt = Now
        };
        var otherCounter = new Counter
        {
            Name = "Quay 2", DisplayOrder = 2, IsActive = true,
            CreatedAt = Now, UpdatedAt = Now
        };
        _ctx.Counters.AddRange(requestedCounter, otherCounter);
        await _ctx.SaveChangesAsync();
        _counterId = requestedCounter.Id;
        _otherCounterId = otherCounter.Id;

        _ctx.Printers.AddRange(
            new Printer
            {
                Code = "ACTIVE", Name = "Active", Type = PrinterType.Cashier,
                CounterId = _counterId, PrinterName = "EPSON_ACTIVE", IsActive = true,
                CreatedAt = Now, UpdatedAt = Now
            },
            new Printer
            {
                Code = "INACTIVE", Name = "Inactive", Type = PrinterType.Cashier,
                CounterId = _counterId, PrinterName = "EPSON_INACTIVE", IsActive = false,
                CreatedAt = Now, UpdatedAt = Now
            });
        _ctx.PrintConfigs.AddRange(
            new PrintConfig
            {
                CounterId = _counterId, PrintType = PrintType.TamTinh,
                PrinterName = "EPSON_ACTIVE", UpdatedAt = Now
            },
            new PrintConfig
            {
                CounterId = _counterId, PrintType = PrintType.KetThuc,
                PrinterName = "EPSON_INACTIVE", UpdatedAt = Now
            },
            new PrintConfig
            {
                CounterId = _otherCounterId, PrintType = PrintType.KiemMon,
                PrinterName = "OTHER_PRINTER", UpdatedAt = Now
            });
        await _ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

[Fact]
public async Task Returns_configs_only_for_requested_counter_including_inactive_printer_mapping()
{
    var handler = new GetCounterPrinters.Handler(_ctx);

    var result = await handler.Handle(
        new GetCounterPrinters.Query(_counterId), CancellationToken.None);

    result.IsSuccess.Should().BeTrue();
    result.Value.Printers.Select(p => p.PrinterName)
        .Should().BeEquivalentTo("EPSON_ACTIVE");
    result.Value.Configs.Should().BeEquivalentTo(new[]
    {
        new GetCounterPrinters.PrintConfigItem(PrintType.TamTinh, "EPSON_ACTIVE"),
        new GetCounterPrinters.PrintConfigItem(PrintType.KetThuc, "EPSON_INACTIVE")
    });
}
}
```

- [ ] **Step 2: Run the focused test and verify RED**

Run:

```bash
dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj \
  --filter FullyQualifiedName~GetCounterPrintersTests
```

Expected: FAIL at compile time because `GetCounterPrinters.Response` has no `Configs` property and `PrintConfigItem` does not exist.

- [ ] **Step 3: Implement the minimal counter query change**

Update the nested records and handler:

```csharp
public sealed record Response(
    IReadOnlyList<PrinterItem> Printers,
    IReadOnlyList<PrintConfigItem> Configs);
public sealed record PrinterItem(string PrinterName, string? IpAddress);
public sealed record PrintConfigItem(string PrintType, string PrinterName);

internal sealed class Handler(IDbContext db) : IQueryHandler<Query, Response>
{
    public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
    {
        var printers = await db.Printers.AsNoTracking()
            .Where(p => p.CounterId == request.CounterId && p.IsActive && p.PrinterName != null)
            .Select(p => new PrinterItem(p.PrinterName!, p.IpAddress))
            .ToListAsync(ct);

        var configs = await db.PrintConfigs.AsNoTracking()
            .Where(c => c.CounterId == request.CounterId)
            .Select(c => new PrintConfigItem(c.PrintType, c.PrinterName))
            .ToListAsync(ct);

        return Result.Success(new Response(printers, configs));
    }
}
```

- [ ] **Step 4: Run the focused test and verify GREEN**

Run the command from Step 2.

Expected: PASS; the inactive registered printer is excluded from `Printers`, both requested-counter mappings are present in `Configs`, and the other counter mapping is absent.

- [ ] **Step 5: Commit the counter contract**

```bash
git add tests/Rpom.Application.Tests/Operations/GetCounterPrintersTests.cs \
  src/Rpom.Application/Printing/GetCounterPrinters/GetCounterPrinters.cs
git commit -m "feat(print): return counter printer mappings"
```

---

### Task 2: Return kitchen-station print mappings

**Files:**

- Modify: `tests/Rpom.Application.Tests/Operations/GetKitchenStationPrintersTests.cs`
- Modify: `src/Rpom.Application/Printing/GetKitchenStationPrinters/GetKitchenStationPrinters.cs`

**Interfaces:**

- Consumes: `GetKitchenStationPrinters.Query(int KitchenStationId)` and the same scoped tables as Task 1.
- Produces: `GetKitchenStationPrinters.Response(Printers, Configs)` with a use-case-local `PrintConfigItem` record matching the counter response JSON shape.

- [ ] **Step 1: Write the failing kitchen-scope test**

After the existing printer seed, add one requested-station mapping to the inactive printer and one mapping for the other station:

```csharp
_ctx.PrintConfigs.AddRange(
    new PrintConfig
    {
        KitchenStationId = hot.Id, PrintType = PrintType.Bep,
        PrinterName = "EPSON_HOT_OLD", UpdatedAt = Now
    },
    new PrintConfig
    {
        KitchenStationId = bar.Id, PrintType = PrintType.Bep,
        PrinterName = "EPSON_BAR_A", UpdatedAt = Now
    });
```

Add this test:

```csharp
[Fact]
public async Task Returns_configs_only_for_requested_station_including_inactive_printer_mapping()
{
    var handler = new GetKitchenStationPrinters.Handler(_ctx);

    var result = await handler.Handle(
        new GetKitchenStationPrinters.Query(_stationId), CancellationToken.None);

    result.IsSuccess.Should().BeTrue();
    result.Value.Configs.Should().BeEquivalentTo(new[]
    {
        new GetKitchenStationPrinters.PrintConfigItem(PrintType.Bep, "EPSON_HOT_OLD")
    });
}
```

- [ ] **Step 2: Run the focused test and verify RED**

```bash
dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj \
  --filter FullyQualifiedName~GetKitchenStationPrintersTests
```

Expected: FAIL at compile time because the kitchen response does not expose `Configs` or `PrintConfigItem`.

- [ ] **Step 3: Implement the parallel kitchen query change**

Keep the use case independent per backend CQRS rules:

```csharp
public sealed record Response(
    IReadOnlyList<PrinterItem> Printers,
    IReadOnlyList<PrintConfigItem> Configs);
public sealed record PrinterItem(string PrinterName, string? IpAddress);
public sealed record PrintConfigItem(string PrintType, string PrinterName);
```

After loading active printers, query mappings and construct the expanded response:

```csharp
var configs = await db.PrintConfigs.AsNoTracking()
    .Where(c => c.KitchenStationId == request.KitchenStationId)
    .Select(c => new PrintConfigItem(c.PrintType, c.PrinterName))
    .ToListAsync(ct);

return Result.Success(new Response(printers, configs));
```

- [ ] **Step 4: Run both scoped backend tests and verify GREEN**

```bash
dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj \
  --filter "FullyQualifiedName~GetCounterPrintersTests|FullyQualifiedName~GetKitchenStationPrintersTests"
```

Expected: PASS for both counter and kitchen-station response behavior.

- [ ] **Step 5: Commit the kitchen contract**

```bash
git add tests/Rpom.Application.Tests/Operations/GetKitchenStationPrintersTests.cs \
  src/Rpom.Application/Printing/GetKitchenStationPrinters/GetKitchenStationPrinters.cs
git commit -m "feat(print): return kitchen printer mappings"
```

---

### Task 3: Build tested frontend mapping state

**Files:**

- Modify: `src/services/printService.ts`
- Create: `src/components/PrintConfigPanel/printConfigState.ts`
- Create: `src/components/PrintConfigPanel/printConfigState.test.ts`

**Interfaces:**

- Consumes: API `configs` items with `printType: PrintType` and `printerName: string`.
- Produces: `buildPrintConfigSelection(configs): Record<string, string>` and `getUnavailablePrinterName(selectedPrinterName, printers): string | null`.

- [ ] **Step 1: Write the failing pure-state regression test**

Create `printConfigState.test.ts`:

```ts
import assert from 'node:assert/strict'
import {
  buildPrintConfigSelection,
  getUnavailablePrinterName,
} from './printConfigState.ts'

const printers = [
  { printerName: 'EPSON_ACTIVE', ipAddress: '192.168.1.50' },
]

assert.deepEqual(
  buildPrintConfigSelection([
    { printType: 'TAM_TINH', printerName: 'EPSON_ACTIVE' },
    { printType: 'KET_THUC', printerName: 'EPSON_INACTIVE' },
  ]),
  {
    TAM_TINH: 'EPSON_ACTIVE',
    KET_THUC: 'EPSON_INACTIVE',
  },
  'saved configs must hydrate the controlled select state',
)

assert.equal(
  getUnavailablePrinterName('EPSON_ACTIVE', printers),
  null,
  'an active configured printer must not be marked unavailable',
)
assert.equal(
  getUnavailablePrinterName('EPSON_INACTIVE', printers),
  'EPSON_INACTIVE',
  'an inactive configured printer must remain visible as unavailable',
)
assert.equal(
  getUnavailablePrinterName(undefined, printers),
  null,
  'an unconfigured print type has no unavailable printer',
)

console.log('printConfigState.test.ts: all assertions passed')
```

- [ ] **Step 2: Run the test and verify RED**

```bash
node --experimental-strip-types \
  src/components/PrintConfigPanel/printConfigState.test.ts
```

Expected: FAIL because `printConfigState.ts` does not exist yet.

- [ ] **Step 3: Expand the service response type and implement minimal helpers**

In `printService.ts`, add:

```ts
export interface PrintConfigItem {
  printType: PrintType
  printerName: string
}

export interface PrinterListResponse {
  printers: PrinterItem[]
  configs: PrintConfigItem[]
}
```

Create `printConfigState.ts`:

```ts
import type { PrintConfigItem, PrinterItem } from '@/services/printService'

export function buildPrintConfigSelection(
  configs: readonly PrintConfigItem[],
): Record<string, string> {
  return Object.fromEntries(configs.map((config) => [config.printType, config.printerName]))
}

export function getUnavailablePrinterName(
  selectedPrinterName: string | undefined,
  printers: readonly PrinterItem[],
): string | null {
  if (!selectedPrinterName) return null
  return printers.some((printer) => printer.printerName === selectedPrinterName)
    ? null
    : selectedPrinterName
}
```

Because Node strips the type-only alias import before module resolution, the test remains framework-free and requires no package change.

- [ ] **Step 4: Run the pure-state test and verify GREEN**

Run the command from Step 2.

Expected output:

```text
printConfigState.test.ts: all assertions passed
```

- [ ] **Step 5: Commit the frontend state contract**

From `Operations-Management-System-FE`:

```bash
git add src/services/printService.ts \
  src/components/PrintConfigPanel/printConfigState.ts \
  src/components/PrintConfigPanel/printConfigState.test.ts
git commit -m "test(print): cover persisted printer selection state"
```

---

### Task 4: Hydrate and render saved selections

**Files:**

- Modify: `src/components/PrintConfigPanel/PrintConfigPanel.tsx`

**Interfaces:**

- Consumes: expanded `PrinterListResponse`, `buildPrintConfigSelection`, and `getUnavailablePrinterName` from Task 3.
- Produces: server-authoritative dropdown values for every cashier/kitchen print type and an unavailable-printer warning state.

- [ ] **Step 1: Re-run the state regression before wiring**

```bash
node --experimental-strip-types \
  src/components/PrintConfigPanel/printConfigState.test.ts
```

Expected: PASS, establishing the transformations the component must use.

- [ ] **Step 2: Hydrate state from every successful open request**

Import both helpers. At the start of `loadPrinters`, clear the previous scope snapshot:

```ts
setLoading(true)
setPrinters([])
setSelection({})
```

Replace the existing success assignment with:

```ts
const data = res.data
setPrinters(data?.printers ?? [])
setSelection(buildPrintConfigSelection(data?.configs ?? []))
```

Keep `data?.configs ?? []` so a rolling deployment against an older backend degrades to empty selections instead of crashing.

- [ ] **Step 3: Render inactive mappings explicitly**

Change `printTypes.map((pt) => (` to `printTypes.map((pt) => {`, insert the two declarations below, add `return (` immediately before the existing print-type card `<div>`, and change the callback's closing `))}` to `})}`:

```ts
const selectedPrinterName = selection[pt.value]
const unavailablePrinterName = getUnavailablePrinterName(selectedPrinterName, printers)
```

Keep the select controlled by `selectedPrinterName ?? ''`. Before the active printer options, render:

```tsx
{unavailablePrinterName ? (
  <option value={unavailablePrinterName} disabled>
    {unavailablePrinterName} (không hoạt động)
  </option>
) : null}
```

Below the select/button row, render the warning:

```tsx
{unavailablePrinterName ? (
  <p className="mt-2 text-xs font-semibold text-[#ba1a1a]" role="alert">
    Máy in đã cấu hình hiện không hoạt động. Vui lòng chọn một máy in khác.
  </p>
) : null}
```

Disable save until an active printer is selected:

```tsx
disabled={!selectedPrinterName || unavailablePrinterName !== null || saving === pt.value}
```

- [ ] **Step 4: Remove the obsolete known-gap comment**

Delete the paragraph claiming the backend cannot read `PrintConfig`. Keep the component comment describing that it maps each print type for one scope.

- [ ] **Step 5: Run frontend checks**

```bash
node --experimental-strip-types \
  src/components/PrintConfigPanel/printConfigState.test.ts
npm run build
```

Expected: helper assertions pass and the production Vite build completes without TypeScript errors.

- [ ] **Step 6: Commit the panel integration**

```bash
git add src/components/PrintConfigPanel/PrintConfigPanel.tsx
git commit -m "fix(print): restore printer mappings after reload"
```

---

### Task 5: Cross-repository verification

**Files:**

- Verify only; no expected production changes.

**Interfaces:**

- Consumes: the completed backend response contract and frontend hydration behavior.
- Produces: evidence that focused regressions, backend compilation, frontend clean install, lint, and production build pass.

- [ ] **Step 1: Verify backend printer behavior**

From `Rpom-backend`:

```bash
dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj \
  --filter "FullyQualifiedName~GetCounterPrintersTests|FullyQualifiedName~GetKitchenStationPrintersTests|FullyQualifiedName~SavePrintConfigTests"
dotnet build Rpom.slnx --no-restore
```

Expected: all selected tests pass and the solution builds with zero errors.

- [ ] **Step 2: Verify frontend deploy gates**

From `Operations-Management-System-FE`:

```bash
npm ci
node --experimental-strip-types \
  src/components/PrintConfigPanel/printConfigState.test.ts
npm run lint
npm run build
```

Expected: clean install succeeds, helper assertions pass, lint reports no errors, and Vite creates `dist` successfully.

- [ ] **Step 3: Inspect final diffs and preserve unrelated files**

In both repositories, run:

```bash
git diff --check
git status --short
```

Expected: no whitespace errors; only intentional task files/commits are present. `Rpom-backend/database.dbml` remains untracked and untouched.

- [ ] **Step 4: Perform manual API/UI acceptance when services are available**

Use a registered active printer and verify these exact flows:

1. Cashier: map `TAM_TINH`, `KET_THUC`, and `KIEM_MON`, reload `/so-do-ban`, reopen printer configuration, and confirm all three selections persist.
2. Kitchen: map `BEP`, reload `/kitchen`, reopen printer configuration, and confirm the selection persists.
3. Stop registering one configured printer, reload, and confirm its name remains visible with `(không hoạt động)` and the warning text.
4. Choose an active replacement, save, reload, and confirm the replacement persists.

If the local API, database, Print Service, or Windows printer is unavailable, report this manual acceptance item as not run; do not substitute a success claim for automated verification.
