# Print Backend Alignment Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Bring the printing backend in line with `docs/superpowers/specs/2026-08-06-print-decisions-design.md` — add the `KIEM_MON` print type, repoint the final bill at the immutable invoice snapshot, add a kitchen-scope printer query, remove the DB-side template subsystem, and seed the Print Service account.

**Architecture:** No structural change. The queue (`PrintJob`), the printer registry (`Printer`) and the per-type mapping (`PrintConfig`) all stay exactly as built in July. This plan only closes the gaps the spec identified.

**Tech Stack:** ASP.NET Core 10, EF Core + Postgres, MediatR CQRS, xUnit + FluentAssertions + Testcontainers.

**Scope note:** This is plan 1 of 3. Plan 2 covers the Operations FE (print buttons, cashier and KDS printer-configuration screens). Plan 3 amends `2026-07-01-print-service-windows-plan.md` for the Windows service. Neither is blocked until this plan lands.

---

## File Structure

| File | Responsibility | Action |
|---|---|---|
| `src/Rpom.Domain/Operations/PrintType.cs` | The four print-type constants | Modify |
| `src/Rpom.Infrastructure/Database/Configurations/Operations/PrintJobConfiguration.cs` | `print_jobs` schema + check constraints | Modify |
| `src/Rpom.Infrastructure/Database/Configurations/Operations/PrintConfigConfiguration.cs` | `print_configs` schema + check constraints | Modify |
| `src/Rpom.Application/Printing/EnqueuePrintJob/EnqueuePrintJob.cs` | Cashier-facing enqueue | Modify |
| `src/Rpom.Application/Printing/GetPrintData/GetPrintData.cs` | Render payload per print type | Modify |
| `src/Rpom.Application/Printing/GetKitchenStationPrinters/GetKitchenStationPrinters.cs` | List a station's registered printers | Create |
| `src/Rpom.Api/Endpoints/Kitchen/Printing/GetKitchenStationPrintersEndpoint.cs` | Route for the above | Create |
| `src/Rpom.Infrastructure/Database/Seeding/Essential/AccessSeeder.cs` | Seed the print-service account | Modify |
| `src/Rpom.Infrastructure/Database/Seeding/BootstrapOptions.cs` | Print-service credentials | Modify |
| `PrintTemplate` entity, config, DbSet, errors, 4 use cases, 4 endpoints, 1 test file | DB-side template storage | Delete |

`GetPrintData.cs` grows a fourth branch in this plan. It is already ~250 lines with three branch methods; the shape holds and the branches stay independent, so no split is warranted yet. If Task 4 pushes it past roughly 350 lines, extract the three `Handle*Async` methods into sibling files under the same folder.

---

## Task 1: Add the `KIEM_MON` print type

**Files:**
- Modify: `src/Rpom.Domain/Operations/PrintType.cs`
- Modify: `src/Rpom.Infrastructure/Database/Configurations/Operations/PrintJobConfiguration.cs:23-24`
- Modify: `src/Rpom.Infrastructure/Database/Configurations/Operations/PrintConfigConfiguration.cs:19-20`

- [ ] **Step 1: Add the constant**

`src/Rpom.Domain/Operations/PrintType.cs` — add below `Bep`:

```csharp
    /// <summary>Item-check slip (phiếu kiểm món) — cashier-triggered, no money on it.</summary>
    public const string KiemMon = "KIEM_MON";
```

- [ ] **Step 2: Widen the `print_jobs` check constraint**

In `PrintJobConfiguration.cs`, replace the `ck_print_job_type` constraint:

```csharp
            t.HasCheckConstraint("ck_print_job_type",
                "print_type IN ('TAM_TINH', 'KET_THUC', 'BEP', 'KIEM_MON')");
```

- [ ] **Step 3: Widen the `print_configs` check constraint**

In `PrintConfigConfiguration.cs`, replace the `ck_print_config_type` constraint:

```csharp
            t.HasCheckConstraint("ck_print_config_type",
                "print_type IN ('TAM_TINH', 'KET_THUC', 'BEP', 'KIEM_MON')");
```

- [ ] **Step 4: Generate the migration**

```bash
dotnet ef migrations add AddKiemMonPrintType \
  --project src/Rpom.Infrastructure --startup-project src/Rpom.Api
```

- [ ] **Step 5: Review the migration**

Open the generated `*_AddKiemMonPrintType.cs`. It must drop and re-add exactly two check constraints — `ck_print_job_type` and `ck_print_config_type` — and touch nothing else. `ck_print_template_type` is left alone; Task 6 drops that table wholesale.

- [ ] **Step 6: Build**

Run: `dotnet build`
Expected: `Build succeeded`, 0 errors.

- [ ] **Step 7: Commit**

```bash
git add src/Rpom.Domain/Operations/PrintType.cs \
        src/Rpom.Infrastructure/Database/Configurations/Operations/PrintJobConfiguration.cs \
        src/Rpom.Infrastructure/Database/Configurations/Operations/PrintConfigConfiguration.cs \
        src/Rpom.Infrastructure/Database/Migrations/
git commit -m "feat(print): add KIEM_MON print type"
```

---

## Task 2: Let the cashier enqueue a `KIEM_MON` job

`EnqueuePrintJob.cs:29-33` currently rejects every type that is not `TAM_TINH` or `KET_THUC`.

**Files:**
- Modify: `src/Rpom.Application/Printing/EnqueuePrintJob/EnqueuePrintJob.cs:29-33`
- Test: `tests/Rpom.Application.Tests/Operations/EnqueuePrintJobTests.cs`

- [ ] **Step 1: Write the failing test**

Append to `EnqueuePrintJobTests.cs`, inside the existing class. It follows the file's established shape: the `InitializeAsync` fixture already seeds a Counter, Area, Table, Shift, Role, StaffAccount, CashDrawerSession and Ticket, exposing `_counterId` and `_ticketId`.

```csharp
    [Fact]
    public async Task Enqueues_KiemMon_job_for_the_tickets_counter()
    {
        _ctx.PrintConfigs.Add(new PrintConfig
        {
            CounterId = _counterId,
            PrintType = PrintType.KiemMon,
            PrinterName = "EPSON_CHECK",
            UpdatedAt = Now
        });
        await _ctx.SaveChangesAsync();

        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(Now);
        var handler = new EnqueuePrintJob.Handler(_ctx, clock);

        var result = await handler.Handle(
            new EnqueuePrintJob.Command(PrintType.KiemMon, PrintEntityType.Ticket, _ticketId),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        PrintJob job = await _ctx.PrintJobs.SingleAsync(j => j.PrintType == PrintType.KiemMon);
        job.CounterId.Should().Be(_counterId);
        job.KitchenStationId.Should().BeNull();
        job.PrinterName.Should().Be("EPSON_CHECK");
        job.Status.Should().Be(PrintJobStatus.Pending);
        job.EntityId.Should().Be(_ticketId);
    }
```

- [ ] **Step 2: Run the test — verify it fails**

Run: `dotnet test --filter FullyQualifiedName~EnqueuePrintJobTests.Enqueues_KiemMon_job_for_the_tickets_counter`
Expected: FAIL. The handler returns `PrintJob.InvalidPrintType`, so `result.IsSuccess` is `false`.

- [ ] **Step 3: Accept the type in the handler**

In `EnqueuePrintJob.cs`, replace the guard at lines 29-33:

```csharp
            if (request.PrintType != Domain.Operations.PrintType.TamTinh &&
                request.PrintType != Domain.Operations.PrintType.KetThuc &&
                request.PrintType != Domain.Operations.PrintType.KiemMon)
            {
                return Result.Failure<Response>(PrintJobErrors.InvalidPrintType);
            }
```

`BEP` stays excluded here on purpose — kitchen jobs are enqueued by `PrintJobEnqueuer` from `SendOrder`, never by a cashier request.

- [ ] **Step 4: Run the test — verify it passes**

Run: `dotnet test --filter FullyQualifiedName~EnqueuePrintJobTests`
Expected: PASS, including the pre-existing tests in the class.

- [ ] **Step 5: Commit**

```bash
git add src/Rpom.Application/Printing/EnqueuePrintJob/EnqueuePrintJob.cs \
        tests/Rpom.Application.Tests/Operations/EnqueuePrintJobTests.cs
git commit -m "feat(print): allow cashier to enqueue KIEM_MON jobs"
```

---

## Task 3: Serve the `KIEM_MON` payload

An item-check slip lists what is on the ticket with quantities and no money. `GetPrintData.Handle` currently routes only `BEP` and the two bill types (`:46-52`).

**Files:**
- Modify: `src/Rpom.Application/Printing/GetPrintData/GetPrintData.cs:46-52`
- Test: `tests/Rpom.Application.Tests/Operations/GetPrintDataTests.cs`

- [ ] **Step 1: Write the failing test**

Append to `GetPrintDataTests.cs`. The fixture (`InitializeAsync`) already seeds one `TicketItemSum` —
item `BIA01` / "Bia Saigon", uom `cai`, quantity 3, unit price 50000, total 166420 — so this test seeds
nothing and asserts against that row. The fixture's clock constant is `BaseTime`, not `Now`.

```csharp
    [Fact]
    public async Task KiemMon_returns_items_and_quantities_without_money()
    {
        var handler = new GetPrintData.Handler(_ctx);

        var result = await handler.Handle(
            new GetPrintData.Query(PrintType.KiemMon, PrintEntityType.Ticket, _ticketId),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        GetPrintData.Response payload = result.Value;

        payload.Ticket.Should().NotBeNull();
        payload.Ticket!.Code.Should().NotBeNullOrEmpty();
        payload.Ticket.TableCode.Should().Be("B01");
        payload.Items.Should().ContainSingle();

        GetPrintData.ItemLine line = payload.Items!.Single();
        line.ItemName.Should().Be("Bia Saigon");
        line.Quantity.Should().Be(3m);
        line.UomCode.Should().Be("cai");

        // An item-check slip carries no money anywhere — not on the lines,
        // not in the header, and no payment block.
        line.UnitPrice.Should().Be(0m);
        line.TotalAmount.Should().Be(0m);
        payload.Ticket.TotalAmount.Should().Be(0m);
        payload.Ticket.VatAmount.Should().Be(0m);
        payload.Payments.Should().BeNull();
    }
```

If the fixture's seeded table code is not `B01`, read it off `InitializeAsync` and use the real value.

- [ ] **Step 2: Run the test — verify it fails**

Run: `dotnet test --filter FullyQualifiedName~GetPrintDataTests.KiemMon_returns_items_and_quantities_without_money`
Expected: FAIL. `Handle` falls through to `PrintJobErrors.InvalidPrintType`, so `IsSuccess` is `false`.

- [ ] **Step 3: Route the new type**

In `GetPrintData.cs`, add a branch in `Handle` immediately after the `BEP` branch:

```csharp
            if (q.PrintType == PrintType.KiemMon)
                return await HandleKiemMonAsync(q.EntityType, q.EntityId, shop, ct);
```

- [ ] **Step 4: Implement the branch**

Add this method to the `Handler` class, next to `HandleBepAsync`:

```csharp
        private async Task<Result<Response>> HandleKiemMonAsync(
            string entityType, long entityId, Shop shop, CancellationToken ct)
        {
            if (entityType != PrintEntityType.Ticket)
                return Result.Failure<Response>(PrintJobErrors.EntityNotFound);

            var ticket = await db.Tickets
                .Include(t => t.Table)
                .Include(t => t.Area)
                .Include(t => t.WaiterStaff)
                .FirstOrDefaultAsync(t => t.Id == entityId, ct);

            if (ticket is null)
                return Result.Failure<Response>(PrintJobErrors.EntityNotFound);

            // Header only — an item-check slip shows no money, so every amount is zero.
            var ticketInfo = new TicketInfo(
                Code: ticket.Code,
                TableCode: ticket.Table.Code,
                AreaName: ticket.Area.Name,
                GuestCount: ticket.GuestCount,
                OpenedAt: ticket.OpenedAt,
                WaiterName: ticket.WaiterStaff?.FullName,
                Subtotal: 0m,
                DiscountAmount: 0m,
                ServiceChargeAmount: 0m,
                VatAmount: 0m,
                TotalAmount: 0m,
                RoundingAdjustment: 0m,
                PaidAmount: 0m,
                ChangeAmount: 0m
            );

            var items = await db.TicketItemSums
                .Where(s => s.TicketId == ticket.Id)
                .OrderBy(s => s.DisplayOrder)
                .Select(s => new ItemLine(
                    ItemName: s.ItemName,
                    Quantity: s.TotalQuantity,
                    UomCode: s.UomCode,
                    UnitPrice: 0m,
                    TotalAmount: 0m,
                    DisplayOrder: s.DisplayOrder,
                    SetMenuName: (string?)null,
                    Notes: (string?)null
                ))
                .ToListAsync(ct);

            return Result.Success(new Response(
                Shop: shop,
                Order: null,
                Ticket: ticketInfo,
                Items: items,
                Payments: null
            ));
        }
```

- [ ] **Step 5: Run the test — verify it passes**

Run: `dotnet test --filter FullyQualifiedName~GetPrintDataTests`
Expected: PASS, including the pre-existing tests.

- [ ] **Step 6: Commit**

```bash
git add src/Rpom.Application/Printing/GetPrintData/GetPrintData.cs \
        tests/Rpom.Application.Tests/Operations/GetPrintDataTests.cs
git commit -m "feat(print): serve KIEM_MON payload (items and quantities, no money)"
```

---

## Task 4: Render `KET_THUC` from the invoice snapshot

Per spec §2.4, the final receipt must read `TicketInvoice` + `TicketInvoiceLine`, not the live `TicketItemSum` (`GetPrintData.cs:205`). `TicketInvoice` stores `TableCode` directly but only `AreaId`, so the area name needs a join.

**Files:**
- Modify: `src/Rpom.Application/Printing/GetPrintData/GetPrintData.cs:173-243`
- Test: `tests/Rpom.Application.Tests/Operations/GetPrintDataTests.cs`

- [ ] **Step 1: Write the failing test**

The point of this test is that the receipt follows the frozen snapshot even when the live rows
disagree. The fixture already seeds a live `TicketItemSum` for "Bia Saigon" at 50000 — this test seeds
only a contradicting invoice snapshot and proves the receipt renders the snapshot. Append to
`GetPrintDataTests.cs`:

```csharp
    [Fact]
    public async Task KetThuc_reads_the_invoice_snapshot_not_the_live_rows()
    {
        // The fixture's live TicketItemSum says "Bia Saigon" @ 50000 x3.
        // The frozen snapshot says otherwise — the receipt must follow the snapshot.
        var invoice = new TicketInvoice
        {
            TicketId = _ticketId,
            TicketCode = "T-0001",
            CounterId = _counterId,
            AreaId = _areaId,
            ShiftId = _shiftId,
            TableId = _tableId,
            TableCode = "B01",
            GuestCount = 4,
            WaiterName = "Nguyen Van A",
            Subtotal = 130000m,
            DiscountAmount = 0m,
            DiscountPercent = 0m,
            ServiceChargeAmount = 6500m,
            ServiceChargePercent = 5m,
            VatAmount = 10920m,
            TotalAmount = 147420m,
            RoundingAdjustment = 0m,
            PaidAmount = 150000m,
            RefundAmount = 0m,
            ChangeAmount = 2580m,
            OpenedAt = BaseTime,
            ClosedAt = BaseTime,
            CreatedAt = BaseTime
        };
        invoice.Lines.Add(new TicketInvoiceLine
        {
            ItemId = _itemId,
            ItemCode = "BIA01",
            ItemName = "SNAPSHOT NAME",
            UomCode = "cai",
            UomName = "Cai",
            UnitPrice = 65000m,
            Quantity = 2m,
            TotalAmount = 130000m,
            DisplayOrder = 1,
            CreatedAt = BaseTime
        });
        _ctx.Add(invoice);
        await _ctx.SaveChangesAsync();

        var handler = new GetPrintData.Handler(_ctx);

        var result = await handler.Handle(
            new GetPrintData.Query(PrintType.KetThuc, PrintEntityType.Ticket, _ticketId),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        GetPrintData.Response payload = result.Value;

        payload.Ticket!.Code.Should().Be("T-0001");
        payload.Ticket.TableCode.Should().Be("B01");
        payload.Ticket.AreaName.Should().NotBeNullOrEmpty();
        payload.Ticket.TotalAmount.Should().Be(147420m);
        payload.Ticket.ChangeAmount.Should().Be(2580m);

        payload.Items.Should().ContainSingle();
        payload.Items!.Single().ItemName.Should().Be("SNAPSHOT NAME");
        payload.Items!.Single().UnitPrice.Should().Be(65000m);
    }
```

- [ ] **Step 2: Run the test — verify it fails**

Run: `dotnet test --filter FullyQualifiedName~GetPrintDataTests.KetThuc_reads_the_invoice_snapshot_not_the_live_rows`
Expected: FAIL with `Expected payload.Items[0].ItemName to be "SNAPSHOT NAME", but found "LIVE NAME"`.

- [ ] **Step 3: Split the bill branch by type**

In `Handle`, replace the combined bill branch:

```csharp
            if (q.PrintType == PrintType.TamTinh)
                return await HandleProvisionalBillAsync(q.EntityType, q.EntityId, shop, ct);

            if (q.PrintType == PrintType.KetThuc)
                return await HandleFinalBillAsync(q.EntityType, q.EntityId, shop, ct);
```

- [ ] **Step 4: Rename the existing method to the provisional path**

The existing `HandleFinalBillAsync` already implements the live-rows read that `TAM_TINH` still needs. Rename it to `HandleProvisionalBillAsync`, drop its now-unused `printType` parameter, and delete its trailing payments block (payments only ever applied to `KET_THUC`):

```csharp
        private async Task<Result<Response>> HandleProvisionalBillAsync(
            string entityType, long entityId, Shop shop, CancellationToken ct)
```

Inside it, delete this block entirely:

```csharp
            IReadOnlyList<PaymentLine>? payments = null;

            if (printType == PrintType.KetThuc)
            {
                payments = await db.TicketPaymentDetails
                    ...
                    .ToListAsync(ct);
            }
```

and change its return to pass `Payments: null`.

- [ ] **Step 5: Write the new final-bill method**

Add alongside it:

```csharp
        private async Task<Result<Response>> HandleFinalBillAsync(
            string entityType, long entityId, Shop shop, CancellationToken ct)
        {
            if (entityType != PrintEntityType.Ticket)
                return Result.Failure<Response>(PrintJobErrors.EntityNotFound);

            // The receipt renders the immutable close-time snapshot, never the live
            // rows — so a reprint always matches what the reports show.
            var invoice = await db.TicketInvoices
                .AsNoTracking()
                .FirstOrDefaultAsync(i => i.TicketId == entityId, ct);

            if (invoice is null)
                return Result.Failure<Response>(PrintJobErrors.EntityNotFound);

            // TicketInvoice snapshots TableCode but only AreaId.
            string areaName = await db.Areas
                .Where(a => a.Id == invoice.AreaId)
                .Select(a => a.Name)
                .FirstOrDefaultAsync(ct) ?? "";

            var ticketInfo = new TicketInfo(
                Code: invoice.TicketCode,
                TableCode: invoice.TableCode,
                AreaName: areaName,
                GuestCount: invoice.GuestCount,
                OpenedAt: invoice.OpenedAt,
                WaiterName: invoice.WaiterName,
                Subtotal: invoice.Subtotal,
                DiscountAmount: invoice.DiscountAmount,
                ServiceChargeAmount: invoice.ServiceChargeAmount,
                VatAmount: invoice.VatAmount,
                TotalAmount: invoice.TotalAmount,
                RoundingAdjustment: invoice.RoundingAdjustment,
                PaidAmount: invoice.PaidAmount,
                ChangeAmount: invoice.ChangeAmount
            );

            var items = await db.TicketInvoiceLines
                .AsNoTracking()
                .Where(l => l.TicketInvoiceId == invoice.Id)
                .OrderBy(l => l.DisplayOrder)
                .Select(l => new ItemLine(
                    ItemName: l.ItemName,
                    Quantity: l.Quantity,
                    UomCode: l.UomCode,
                    UnitPrice: l.UnitPrice,
                    TotalAmount: l.TotalAmount,
                    DisplayOrder: l.DisplayOrder,
                    SetMenuName: (string?)null,
                    Notes: (string?)null
                ))
                .ToListAsync(ct);

            var payments = await db.TicketPaymentDetails
                .AsNoTracking()
                .Where(p => p.TicketId == entityId && p.Status == TicketPaymentStatus.Success)
                .Include(p => p.PaymentMethod)
                .OrderBy(p => p.CreatedAt)
                .Select(p => new PaymentLine(
                    MethodName: p.PaymentMethod.Name,
                    Amount: p.Amount
                ))
                .ToListAsync(ct);

            return Result.Success(new Response(
                Shop: shop,
                Order: null,
                Ticket: ticketInfo,
                Items: items,
                Payments: payments
            ));
        }
```

Every set this method needs is already on `IDbContext`: `TicketInvoices` (`:92`),
`TicketInvoiceLines` (`:93`), `TicketPaymentDetails` (`:89`) and `Areas` (`:39`). No interface change.

- [ ] **Step 6: Run the tests — verify they pass**

Run: `dotnet test --filter FullyQualifiedName~GetPrintDataTests`
Expected: PASS — all five tests. The file's three pre-existing tests
(`TamTinh_returns_ticket_header_and_items`, `Bep_order_item_returns_shop_order_and_item`,
`EntityNotFound_returns_404`) are unaffected: none of them exercises `KET_THUC`, and `TAM_TINH` keeps
reading the live rows through the renamed method.

- [ ] **Step 7: Commit**

```bash
git add src/Rpom.Application/Printing/GetPrintData/GetPrintData.cs \
        src/Rpom.Application/Abstraction/Data/IDbContext.cs \
        tests/Rpom.Application.Tests/Operations/GetPrintDataTests.cs
git commit -m "feat(print): render KET_THUC from the TicketInvoice snapshot"
```

---

## Task 5: Query a kitchen station's registered printers

`GetCounterPrinters.cs:18` filters on `CounterId` only, so the KDS printer picker has nothing to call. Per CLAUDE.md §2 this is a **new use case with its own `Response`** — do not generalise the existing one.

**Files:**
- Create: `src/Rpom.Application/Printing/GetKitchenStationPrinters/GetKitchenStationPrinters.cs`
- Create: `src/Rpom.Api/Endpoints/Kitchen/Printing/GetKitchenStationPrintersEndpoint.cs`
- Test: `tests/Rpom.Application.Tests/Operations/GetKitchenStationPrintersTests.cs`

- [ ] **Step 1: Write the failing test**

Create `tests/Rpom.Application.Tests/Operations/GetKitchenStationPrintersTests.cs`:

```csharp
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Rpom.Application.Printing.GetKitchenStationPrinters;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Operations;

public sealed class GetKitchenStationPrintersTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private int _stationId;
    private int _otherStationId;
    private static readonly DateTime Now = new(2026, 8, 6, 10, 0, 0, DateTimeKind.Utc);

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

        var hot = new KitchenStation { Code = "HOT", Name = "Bếp Nóng", IsActive = true,
            CreatedAt = Now, UpdatedAt = Now };
        var bar = new KitchenStation { Code = "BAR", Name = "Bar", IsActive = true,
            CreatedAt = Now, UpdatedAt = Now };
        _ctx.AddRange(hot, bar);
        await _ctx.SaveChangesAsync();
        _stationId = hot.Id;
        _otherStationId = bar.Id;

        _ctx.Printers.AddRange(
            new Printer { Code = "HOT_A", Name = "Hot A", Type = PrinterType.Kitchen,
                KitchenStationId = hot.Id, PrinterName = "EPSON_HOT_A",
                IpAddress = "192.168.1.50", PrintCopy = 1, IsActive = true,
                CreatedAt = Now, UpdatedAt = Now },
            new Printer { Code = "HOT_OLD", Name = "Hot Old", Type = PrinterType.Kitchen,
                KitchenStationId = hot.Id, PrinterName = "EPSON_HOT_OLD",
                PrintCopy = 1, IsActive = false,
                CreatedAt = Now, UpdatedAt = Now },
            new Printer { Code = "BAR_A", Name = "Bar A", Type = PrinterType.Kitchen,
                KitchenStationId = bar.Id, PrinterName = "EPSON_BAR_A",
                PrintCopy = 1, IsActive = true,
                CreatedAt = Now, UpdatedAt = Now });
        await _ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    [Fact]
    public async Task Returns_only_active_printers_of_the_requested_station()
    {
        var handler = new GetKitchenStationPrinters.Handler(_ctx);

        var result = await handler.Handle(
            new GetKitchenStationPrinters.Query(_stationId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Printers.Should().ContainSingle();
        result.Value.Printers[0].PrinterName.Should().Be("EPSON_HOT_A");
        result.Value.Printers[0].IpAddress.Should().Be("192.168.1.50");
    }

    [Fact]
    public async Task Returns_empty_for_a_station_with_no_registered_printer()
    {
        var handler = new GetKitchenStationPrinters.Handler(_ctx);
        int unusedStationId = _otherStationId + 1000;

        var result = await handler.Handle(
            new GetKitchenStationPrinters.Query(unusedStationId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Printers.Should().BeEmpty();
    }
}
```

- [ ] **Step 2: Run the test — verify it fails**

Run: `dotnet test --filter FullyQualifiedName~GetKitchenStationPrintersTests`
Expected: FAIL to compile — `GetKitchenStationPrinters` does not exist.

- [ ] **Step 3: Implement the use case**

Create `src/Rpom.Application/Printing/GetKitchenStationPrinters/GetKitchenStationPrinters.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;

namespace Rpom.Application.Printing.GetKitchenStationPrinters;

public static class GetKitchenStationPrinters
{
    public sealed record Query(int KitchenStationId) : IQuery<Response>;
    public sealed record Response(IReadOnlyList<PrinterItem> Printers);
    public sealed record PrinterItem(string PrinterName, string? IpAddress);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            var printers = await db.Printers.AsNoTracking()
                .Where(p => p.KitchenStationId == request.KitchenStationId
                            && p.IsActive && p.PrinterName != null)
                .Select(p => new PrinterItem(p.PrinterName!, p.IpAddress))
                .ToListAsync(ct);
            return Result.Success(new Response(printers));
        }
    }
}
```

- [ ] **Step 4: Run the test — verify it passes**

Run: `dotnet test --filter FullyQualifiedName~GetKitchenStationPrintersTests`
Expected: PASS, both tests.

- [ ] **Step 5: Add the endpoint**

Create `src/Rpom.Api/Endpoints/Kitchen/Printing/GetKitchenStationPrintersEndpoint.cs`:

```csharp
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Printing.GetKitchenStationPrinters;

namespace Rpom.Api.Endpoints.Kitchen.Printing;

internal sealed class GetKitchenStationPrintersEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/kitchen/printers",
                async ([FromQuery] int kitchenStationId, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(
                        new GetKitchenStationPrinters.Query(kitchenStationId), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.PrintConfigManage)
            .WithTags("Printing")
            .WithName("GetKitchenStationPrinters")
            .Produces<ApiResult<GetKitchenStationPrinters.Response>>(StatusCodes.Status200OK)
            .WithSummary("List active registered printers for a kitchen station.");
    }
}
```

No manual registration is needed — `EndpointExtensions.AddEndpoints()` scans the assembly.

- [ ] **Step 6: Grant kitchen staff the permission**

Kitchen staff must hold `print:config_manage` to reach this endpoint and to save a `BEP` mapping
through `PUT /api/cashier/print-config`. The `Roles.KitchenStaff` permission list at
`src/Rpom.Infrastructure/Database/Seeding/Demo/DemoStaffSeeder.cs:274-293` does not include it.

Add it to that list, after the `ItemToggleAvailability` entry:

```csharp
                // Printing — pick the station's BEP printer from the KDS
                Permissions.PrintConfigManage,
```

Run: `dotnet build`
Expected: `Build succeeded`.

- [ ] **Step 7: Commit**

```bash
git add src/Rpom.Application/Printing/GetKitchenStationPrinters/ \
        src/Rpom.Api/Endpoints/Kitchen/Printing/ \
        src/Rpom.Infrastructure/Database/Seeding/ \
        tests/Rpom.Application.Tests/Operations/GetKitchenStationPrintersTests.cs
git commit -m "feat(print): list a kitchen station's registered printers"
```

---

## Task 6: Remove the DB-side template subsystem

Per spec §2.8 the four `.repx` files ship with the Print Service. The `print_templates` table, its version cursor and the ERP endpoints that fed it are dead.

**Files:**
- Delete: `src/Rpom.Domain/Operations/PrintTemplate.cs`
- Delete: `src/Rpom.Domain/Operations/PrintTemplateErrors.cs`
- Delete: `src/Rpom.Infrastructure/Database/Configurations/Operations/PrintTemplateConfiguration.cs`
- Delete: `src/Rpom.Application/Printing/UploadPrintTemplate/`, `ListPrintTemplates/`, `DeletePrintTemplate/`, `GetUpdatedTemplates/`
- Delete: `src/Rpom.Api/Endpoints/Erp/PrintTemplates/` (3 files)
- Delete: `src/Rpom.Api/Endpoints/System/Printing/GetUpdatedTemplatesEndpoint.cs`
- Delete: `tests/Rpom.Application.Tests/Operations/PrintTemplateTests.cs`
- Modify: `src/Rpom.Application/Abstraction/Data/IDbContext.cs:64`
- Modify: `src/Rpom.Infrastructure/Database/ApplicationDbContext.cs:60`
- Modify: `src/Rpom.Application/Access/Permissions.cs`
- Modify: `src/Rpom.Infrastructure/Database/Seeding/Essential/AccessSeeder.cs:162`

- [ ] **Step 1: Delete the code**

```bash
git rm src/Rpom.Domain/Operations/PrintTemplate.cs \
       src/Rpom.Domain/Operations/PrintTemplateErrors.cs \
       src/Rpom.Infrastructure/Database/Configurations/Operations/PrintTemplateConfiguration.cs \
       src/Rpom.Api/Endpoints/System/Printing/GetUpdatedTemplatesEndpoint.cs \
       tests/Rpom.Application.Tests/Operations/PrintTemplateTests.cs
git rm -r src/Rpom.Application/Printing/UploadPrintTemplate \
          src/Rpom.Application/Printing/ListPrintTemplates \
          src/Rpom.Application/Printing/DeletePrintTemplate \
          src/Rpom.Application/Printing/GetUpdatedTemplates \
          src/Rpom.Api/Endpoints/Erp/PrintTemplates
```

- [ ] **Step 2: Drop the DbSet declarations**

Remove `DbSet<PrintTemplate> PrintTemplates { get; }` from `IDbContext.cs:64` and
`public DbSet<PrintTemplate> PrintTemplates => Set<PrintTemplate>();` from `ApplicationDbContext.cs:60`.

- [ ] **Step 3: Drop the now-unused permission**

Remove `PrintTemplateManage` from `src/Rpom.Application/Access/Permissions.cs`, and remove its catalog line from `AccessSeeder.cs:162`:

```csharp
            (Permissions.PrintTemplateManage, "Manage print templates (.repx)", PermissionGroups.MasterData),
```

Existing databases keep the orphan permission row; the seeder is additive and never deletes. That is harmless — it grants access to routes that no longer exist.

- [ ] **Step 4: Build — expect failures, then fix them**

Run: `dotnet build`
Expected: errors wherever `PrintTemplate`, `PrintTemplateErrors` or `PrintTemplateManage` is still referenced. Fix each by deletion. Re-run until `Build succeeded`.

- [ ] **Step 5: Generate the drop migration**

```bash
dotnet ef migrations add DropPrintTemplates \
  --project src/Rpom.Infrastructure --startup-project src/Rpom.Api
```

- [ ] **Step 6: Review the migration**

Open the generated file. `Up` must drop exactly the `print_templates` table and nothing else. Confirm `Down` recreates it with `ck_print_template_type` and the unique index on `print_type`.

- [ ] **Step 7: Run the full suite**

Run: `dotnet test`
Expected: PASS. No test should reference `PrintTemplate` any more.

- [ ] **Step 8: Commit**

```bash
git add -A
git commit -m "refactor(print): drop DB-side templates; .repx ships with the service"
```

---

## Task 7: Seed the Print Service account

The `print:service_access` permission exists (`AccessSeeder.cs:163`) but no account holds it, so the Print Service cannot log in. Follow the bootstrap-owner pattern already in `AccessSeeder` (`:355-400`): idempotent by username, credentials from options, skipped when the password is blank.

**Files:**
- Modify: `src/Rpom.Infrastructure/Database/Seeding/BootstrapOptions.cs`
- Modify: `src/Rpom.Infrastructure/Database/Seeding/Essential/AccessSeeder.cs`

- [ ] **Step 1: Add the credential options**

Append to `BootstrapOptions.cs`, inside the class:

```csharp
    /// <summary>Print Service login. Blank password skips the seed.</summary>
    public string PrintServiceUsername { get; set; } = "print-service";

    public string? PrintServicePassword { get; set; }
```

- [ ] **Step 2: Write the seeding method**

Add to `AccessSeeder`, next to `SeedBootstrapOwnerAsync`:

```csharp
    // ----- Step 5: Print Service account (single permission) ------------------

    private async Task SeedPrintServiceAccountAsync(
        ApplicationDbContext db,
        IPasswordHasher passwordHasher,
        IDateTimeProvider clock,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_bootstrap.PrintServicePassword))
        {
            logger.LogWarning(
                "Bootstrap.PrintServicePassword is empty — skipping Print Service account seed.");
            return;
        }

        bool exists = await db.StaffAccounts
            .AnyAsync(x => x.Username == _bootstrap.PrintServiceUsername, ct);
        if (exists)
        {
            return;
        }

        Role adminRole = await db.Roles
                             .FirstOrDefaultAsync(x => x.Code == Roles.AdminVendor, ct)
                         ?? throw new InvalidOperationException(
                             "ADMIN_VENDOR role not seeded — seed order broken.");

        int permissionId = await db.Permissions
            .Where(p => p.Code == Permissions.PrintServiceAccess)
            .Select(p => p.Id)
            .FirstOrDefaultAsync(ct);
        if (permissionId == 0)
        {
            throw new InvalidOperationException(
                "print:service_access permission not seeded — seed order broken.");
        }

        DateTime now = clock.UtcNow;
        var account = new StaffAccount
        {
            Username = _bootstrap.PrintServiceUsername,
            PasswordHash = passwordHasher.Hash(_bootstrap.PrintServicePassword),
            FullName = "Print Service",
            RoleId = adminRole.Id,
            IsActive = true,
            IsLocked = false,
            CreatedAt = now,
            UpdatedAt = now
        };
        db.StaffAccounts.Add(account);
        await db.SaveChangesAsync(ct);

        // Exactly one permission — this account must never reach anything else.
        db.StaffAccountPermissions.Add(new StaffAccountPermission
        {
            StaffAccountId = account.Id,
            PermissionId = permissionId,
            CreatedAt = now
        });
        await db.SaveChangesAsync(ct);

        logger.LogInformation("Seeded Print Service account '{Username}'.",
            _bootstrap.PrintServiceUsername);
    }
```

The `StaffAccountPermission` shape above matches the existing grant loop at `AccessSeeder.cs:409-414`
(`StaffAccountId`, `PermissionId`, `CreatedAt`).

- [ ] **Step 3: Call it**

In `SeedAsync`, after the bootstrap-owner call:

```csharp
        await SeedPrintServiceAccountAsync(db, passwordHasher, clock, cancellationToken);
```

- [ ] **Step 4: Set a local password**

In `src/Rpom.Api/appsettings.Development.json`, under the existing `Bootstrap` section:

```json
    "PrintServiceUsername": "print-service",
    "PrintServicePassword": "ChangeMe_PrintSvc_2026"
```

Do not commit a real password to any non-Development settings file.

- [ ] **Step 5: Verify against a real database**

```bash
dotnet run --project src/Rpom.Api
```

Expected: the log line `Seeded Print Service account 'print-service'`. Then confirm the login works and the token carries exactly one permission:

```bash
curl -s -X POST http://localhost:5000/api/auth/login \
  -H 'Content-Type: application/json' \
  -d '{"username":"print-service","password":"ChangeMe_PrintSvc_2026"}'
```

Expected: HTTP 200 with a token. Use it against a service endpoint:

```bash
curl -s 'http://localhost:5000/api/print/jobs?counterId=1&take=5' \
  -H "Authorization: Bearer <token>"
```

Expected: HTTP 200 with a (possibly empty) job list. The same token against `GET /api/items` must return 403 — the account holds only `print:service_access`.

- [ ] **Step 6: Commit**

```bash
git add src/Rpom.Infrastructure/Database/Seeding/ src/Rpom.Api/appsettings.Development.json
git commit -m "feat(print): seed the Print Service account"
```

---

## Task 8: Update the documentation

Per CLAUDE.md §21.1, docs are part of "done". The spec's §4.5 lists the drift found during design.

**Files:**
- Modify: `~/CapstoneProject/docs/07-features/12-printing-devices.md`
- Modify: `CHANGES.md`
- Modify: `~/CapstoneProject/docs/01-requirements/Features_and_Screens.md`

- [ ] **Step 1: Rewrite the printing feature doc**

In `docs/07-features/12-printing-devices.md`:

- Add `KIEM_MON` to §2.2 (PrintType), §2.4 (PrintConfig check constraint), §2.6 (PrintJob check constraint) and the §11 endpoint tables.
- Delete §2.5 (PrintTemplate), §5 (Print Templates), the `GetUpdatedTemplates` row in §6.3, §11.3 (ERP template routes), §13.2 (why templates are versioned) and the `PrintTemplateErrors` block in §14.3.
- Add a note under §6.3 that templates now ship with the Print Service.
- In §6.2.2, state that `CloseTicket` auto-enqueue is gated on `print.auto_close_after_payment`.
- In §6.3.2, record that `KET_THUC` reads `TicketInvoice` + `TicketInvoiceLine` while `TAM_TINH` and `KIEM_MON` read `TicketItemSum`.
- Add `GET /api/kitchen/printers` to the §11.2 table.
- Add a "Design decisions" pointer to `docs/superpowers/specs/2026-08-06-print-decisions-design.md`.

- [ ] **Step 2: Fix the changelog**

In `CHANGES.md:153-159`, correct the route list to the endpoints that actually exist —
`GET /api/print/jobs`, `POST /api/print/jobs/{id}/status`, `POST /api/print/printers/register`,
`GET /api/print/data`, `POST /api/print/jobs`, `PUT /api/cashier/print-config`,
`GET /api/cashier/printers`, `GET /api/kitchen/printers` — remove the ERP template rows, and
correct the `print.auto_close_after_payment` default from `true` to `false`
(`ConfigValueSeeder.cs:68`).

- [ ] **Step 3: Correct the feature inventory**

In `docs/01-requirements/Features_and_Screens.md`:

- FE-18 (`:70`) — restate: printer registration is automatic from the Print Service; printer selection per print type is done by the cashier and by the KDS; there is no NextERP printer window and none is planned.
- FE-05 (`:45`) — remove the claim of a printable shift report. No such feature exists; the shift-close screens contain no print call and no print styles.

- [ ] **Step 4: Commit**

```bash
git add CHANGES.md
git commit -m "docs: align changelog with the shipped print endpoints"
```

The `docs/` directory is a separate git repository. Commit there separately:

```bash
cd ~/CapstoneProject/docs
git add 07-features/12-printing-devices.md 01-requirements/Features_and_Screens.md
git commit -m "docs: align printing feature doc with KIEM_MON and template removal"
```

---

## Done criteria

- [ ] `dotnet build` succeeds with 0 warnings introduced by this plan.
- [ ] `dotnet test` passes in full.
- [ ] Two migrations exist and apply cleanly to a fresh database:
      `dotnet ef database update --project src/Rpom.Infrastructure --startup-project src/Rpom.Api`
- [ ] `POST /api/print/jobs` with `printType: "KIEM_MON"` returns a job id.
- [ ] `GET /api/print/data?type=KIEM_MON&entityType=TICKET&entityId=<id>` returns items with zero money.
- [ ] `GET /api/print/data?type=KET_THUC&...` on a closed ticket returns the snapshot's item names.
- [ ] `GET /api/kitchen/printers?kitchenStationId=<id>` returns that station's active printers.
- [ ] No reference to `PrintTemplate` remains: `grep -ri printtemplate src/ tests/` returns nothing.
- [ ] The `print-service` account logs in and reaches `GET /api/print/jobs` but not `GET /api/items`.
