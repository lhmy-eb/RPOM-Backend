# Kitchen Late Detection Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Detect dishes sent to the kitchen but not started for too long, stamp a sticky `IsLate` flag via a background job, and freeze a `LateMinutes` figure at MarkDone for later reporting.

**Architecture:** New nullable `Item.PrepMinutes` threshold (fallback to existing config `kitchen.late_threshold_minutes`=15). A Quartz job runs a MediatR command (`MarkLateOrderItems`) every 30s that marks overdue PENDING lines/components `IsLate=true` (idempotent, sticky). `LateMinutes` (signed, anchored on `DoneAt − SentAt`) is written inside the existing MarkDone handlers. `IsLate`/`LateMinutes` are surfaced on the KDS and cashier read models. Rush is out of scope (another dev).

**Tech Stack:** ASP.NET Core 10, EF Core + Postgres (snake_case), MediatR CQRS, Quartz, xUnit + Testcontainers.PostgreSql + FluentAssertions + NSubstitute.

**Spec:** `docs/superpowers/specs/2026-07-05-kitchen-late-rush-design.md` (Part A only).

**Branch:** `feature/kitchen-late-rush` (already checked out).

---

### Task 1: Domain columns + migration

**Files:**
- Modify: `src/Rpom.Domain/Menu/Item.cs`
- Modify: `src/Rpom.Domain/Sales/OrderItem.cs`
- Modify: `src/Rpom.Domain/Sales/OrderItemDetail.cs`
- Create (generated): `src/Rpom.Infrastructure/Database/Migrations/*_AddKitchenLateDetection.cs`

Columns are mapped by EF convention (bool/int?), no EF configuration change needed. snake_case naming is automatic.

- [ ] **Step 1: Add `PrepMinutes` to `Item`**

In `src/Rpom.Domain/Menu/Item.cs`, after the `LowStockThreshold` property (line 43), add:

```csharp
    /// <summary>Expected prep time in minutes for the KDS "late" alert.
    /// NULL → global fallback ConfigCodes.KitchenLateThresholdMinutes (15).</summary>
    public int? PrepMinutes { get; set; }
```

- [ ] **Step 2: Add `IsLate` + `LateMinutes` to `OrderItem`**

In `src/Rpom.Domain/Sales/OrderItem.cs`, after the `Status` property (line 80), add:

```csharp
    /// <summary>Stamped true by MarkLateOrderItemsJob when this PENDING kitchen-routed line
    /// exceeds its prep threshold. Sticky — never cleared. Live "late" display source.</summary>
    public bool IsLate { get; set; }

    /// <summary>Frozen at MarkDone: round((DoneAt − SentAt) minutes) − (Item.PrepMinutes ?? 15).
    /// Signed (negative = ahead of budget). NULL until DONE; stays NULL for CANCELLED.</summary>
    public int? LateMinutes { get; set; }
```

- [ ] **Step 3: Add `IsLate` + `LateMinutes` to `OrderItemDetail`**

In `src/Rpom.Domain/Sales/OrderItemDetail.cs`, after the `UpdatedAt` property (line 47), add:

```csharp
    /// <summary>Stamped true by MarkLateOrderItemsJob when this PENDING kitchen-routed component
    /// exceeds its prep threshold. Sticky — never cleared.</summary>
    public bool IsLate { get; set; }

    /// <summary>Frozen at MarkDoneComponent: round((DoneAt − parent.SentAt) minutes)
    /// − (component Item.PrepMinutes ?? 15). Signed. NULL until DONE.</summary>
    public int? LateMinutes { get; set; }
```

- [ ] **Step 4: Generate the migration**

Run:
```bash
cd /Users/tuyetlangsa/CapstoneProject/Rpom-backend
dotnet ef migrations add AddKitchenLateDetection --project src/Rpom.Infrastructure --startup-project src/Rpom.Api
```
Expected: a new migration file under `src/Rpom.Infrastructure/Database/Migrations/`.

- [ ] **Step 5: Review the generated migration**

Open the generated `*_AddKitchenLateDetection.cs`. Verify `Up()` adds 5 columns: `prep_minutes` (integer, nullable) on `items`; `is_late` (boolean, NOT NULL, `defaultValue: false`) + `late_minutes` (integer, nullable) on `order_items` and on `order_item_details`. If `is_late` was generated without `defaultValue: false`, edit the `AddColumn<bool>(... nullable: false ...)` calls to include `defaultValue: false` so existing rows backfill correctly.

- [ ] **Step 6: Build**

Run: `dotnet build`
Expected: Build succeeded, 0 errors.

- [ ] **Step 7: Commit**

```bash
git add src/Rpom.Domain/Menu/Item.cs src/Rpom.Domain/Sales/OrderItem.cs src/Rpom.Domain/Sales/OrderItemDetail.cs src/Rpom.Infrastructure/Database/Migrations
git commit -m "feat(kitchen): add PrepMinutes + IsLate/LateMinutes columns"
```

---

### Task 2: Shared test fixture for late seeding

**Files:**
- Create: `tests/Rpom.Application.Tests/Kitchen/LateTestSeed.cs`

This helper spins up a Postgres container, migrates, and seeds the minimal graph (Uom → Item → KitchenStation → Area → Counter → Table → Ticket → Order) so each late test only adds OrderItems. Modeled on `ProcessReturnTests.cs:38-49`.

- [ ] **Step 1: Write the fixture**

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Rpom.Domain.Menu;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Kitchen;

/// <summary>Postgres-backed fixture seeding the minimal graph for late-detection tests.</summary>
public sealed class LateTestSeed : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();

    public ApplicationDbContext Ctx { get; private set; } = null!;
    public int StationId { get; private set; }
    public int ItemFastId { get; private set; }   // PrepMinutes = 5
    public int ItemSlowId { get; private set; }   // PrepMinutes = null → fallback 15
    public long TicketId { get; private set; }
    public long OrderId { get; private set; }
    public int TableId { get; private set; }

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(_db.GetConnectionString(),
                o => o.MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default).UseVector())
            .UseSnakeCaseNamingConvention()
            .Options;
        Ctx = new ApplicationDbContext(options);
        await Ctx.Database.MigrateAsync();

        var uom = new Uom { Code = "PLATE", Name = "Đĩa", IsActive = true };
        Ctx.Uoms.Add(uom);
        var station = new KitchenStation { Code = "BN", Name = "Bếp Nóng", IsActive = true };
        Ctx.KitchenStations.Add(station);
        await Ctx.SaveChangesAsync();
        StationId = station.Id;

        var fast = new Item { Code = "FAST", Name = "Món nhanh", BaseUomId = uom.Id, VatPercent = 0,
            KitchenStationId = station.Id, PrepMinutes = 5, IsActive = true };
        var slow = new Item { Code = "SLOW", Name = "Món chậm", BaseUomId = uom.Id, VatPercent = 0,
            KitchenStationId = station.Id, PrepMinutes = null, IsActive = true };
        Ctx.Items.AddRange(fast, slow);

        var area = new Area { Code = "A1", Name = "Tầng 1", IsActive = true };
        Ctx.Areas.Add(area);
        await Ctx.SaveChangesAsync();
        ItemFastId = fast.Id; ItemSlowId = slow.Id;

        var table = new RestaurantTable { Code = "B01", AreaId = area.Id, Capacity = 4, IsActive = true };
        Ctx.RestaurantTables.Add(table);
        await Ctx.SaveChangesAsync();
        TableId = table.Id;

        var ticket = new Ticket { Code = "T001", TableId = table.Id, AreaId = area.Id,
            Status = TicketStatus.Open, OpenedAt = new DateTime(2026, 7, 5, 10, 0, 0, DateTimeKind.Utc) };
        Ctx.Tickets.Add(ticket);
        await Ctx.SaveChangesAsync();
        TicketId = ticket.Id;

        var order = new Order { TicketId = ticket.Id, OrderNumber = 1, Status = OrderStatus.Sent,
            SentAt = new DateTime(2026, 7, 5, 10, 0, 0, DateTimeKind.Utc) };
        Ctx.Orders.Add(order);
        await Ctx.SaveChangesAsync();
        OrderId = order.Id;
    }

    public async Task DisposeAsync()
    {
        await Ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    /// <summary>Add a PENDING kitchen line sent <paramref name="minutesAgo"/> before <paramref name="now"/>.</summary>
    public async Task<long> AddPendingLineAsync(int itemId, DateTime now, int minutesAgo, int? stationOverride = null)
    {
        var item = await Ctx.Items.FindAsync(itemId);
        var oi = new OrderItem
        {
            OrderId = OrderId, TicketId = TicketId, ItemId = itemId,
            ItemCode = item!.Code, ItemName = item.Name, UomId = item.BaseUomId,
            UomCode = "PLATE", UomName = "Đĩa", Quantity = 1,
            KitchenStationId = stationOverride ?? item.KitchenStationId,
            Status = OrderItemStatus.Pending,
            SentAt = now.AddMinutes(-minutesAgo), CreatedAt = now.AddMinutes(-minutesAgo),
            UpdatedAt = now.AddMinutes(-minutesAgo)
        };
        Ctx.OrderItems.Add(oi);
        await Ctx.SaveChangesAsync();
        return oi.Id;
    }
}
```

> If any property name above does not compile (e.g. `RestaurantTable`, `Uoms`, `Areas`), open the corresponding entity in `src/Rpom.Domain/` and the `DbSet` in `IDbContext.cs` to correct the exact name — do not guess. `ProcessReturnTests.cs` seeds the same entities and is the reference.

- [ ] **Step 2: Build the test project**

Run: `dotnet build tests/Rpom.Application.Tests`
Expected: Build succeeded (fixture compiles; entity/DbSet names correct).

- [ ] **Step 3: Commit**

```bash
git add tests/Rpom.Application.Tests/Kitchen/LateTestSeed.cs
git commit -m "test(kitchen): add late-detection Postgres seed fixture"
```

---

### Task 3: `MarkLateOrderItems` command + handler

**Files:**
- Create: `src/Rpom.Application/Kitchen/MarkLateOrderItems/MarkLateOrderItems.cs`
- Test: `tests/Rpom.Application.Tests/Kitchen/MarkLateOrderItemsTests.cs`

- [ ] **Step 1: Write the failing test**

```csharp
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Kitchen.MarkLateOrderItems;
using Rpom.Domain.Sales;

namespace Rpom.Application.Tests.Kitchen;

public sealed class MarkLateOrderItemsTests(LateTestSeed seed) : IClassFixture<LateTestSeed>
{
    private static readonly DateTime Now = new(2026, 7, 5, 10, 20, 0, DateTimeKind.Utc);

    private MarkLateOrderItems.Handler Handler()
    {
        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(Now);
        var config = Substitute.For<IConfigValueService>();
        config.GetAsync("kitchen.late_threshold_minutes", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<string?>("15"));
        return new MarkLateOrderItems.Handler(seed.Ctx, clock, config);
    }

    [Fact]
    public async Task MarksPendingLine_PastItemThreshold_AsLate()
    {
        // FAST item threshold = 5 min; sent 20 min ago → late.
        long lateId = await seed.AddPendingLineAsync(seed.ItemFastId, Now, minutesAgo: 20);
        // SLOW item threshold = fallback 15 min; sent 3 min ago → NOT late.
        long freshId = await seed.AddPendingLineAsync(seed.ItemSlowId, Now, minutesAgo: 3);

        var res = await Handler().Handle(new MarkLateOrderItems.Command(), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        (await seed.Ctx.OrderItems.AsNoTracking().FirstAsync(o => o.Id == lateId)).IsLate.Should().BeTrue();
        (await seed.Ctx.OrderItems.AsNoTracking().FirstAsync(o => o.Id == freshId)).IsLate.Should().BeFalse();
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/Rpom.Application.Tests --filter MarkLateOrderItemsTests`
Expected: FAIL — `MarkLateOrderItems` does not exist (compile error).

- [ ] **Step 3: Write the handler**

Create `src/Rpom.Application/Kitchen/MarkLateOrderItems/MarkLateOrderItems.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Configuration;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.Kitchen.MarkLateOrderItems;

/// <summary>
///     Background scan (invoked by MarkLateOrderItemsJob). Stamps IsLate=true on PENDING,
///     kitchen-routed OrderItems / OrderItemDetails whose elapsed time since send exceeds the
///     item's PrepMinutes (fallback: kitchen.late_threshold_minutes). Sticky + idempotent
///     (only false→true). Components clock from their parent's SentAt. No permission — system job.
/// </summary>
public static class MarkLateOrderItems
{
    public sealed record Command : ICommand<Response>;

    public sealed record Response(int LineCount, int ComponentCount);

    internal sealed class Handler(
        IDbContext db,
        IDateTimeProvider clock,
        IConfigValueService config) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            DateTime now = clock.UtcNow;
            int fallback = await config.GetIntAsync(ConfigCodes.KitchenLateThresholdMinutes, 15, ct);

            var lines = await db.OrderItems
                .Include(oi => oi.Item)
                .Where(oi => oi.Status == OrderItemStatus.Pending
                             && !oi.IsLate
                             && oi.KitchenStationId != null)
                .ToListAsync(ct);

            var lateLines = lines
                .Where(oi => (now - oi.SentAt).TotalMinutes > (oi.Item.PrepMinutes ?? fallback))
                .ToList();
            foreach (var oi in lateLines)
            {
                oi.IsLate = true;
                oi.UpdatedAt = now;   // poll cursor: surface the row on next KDS delta
            }

            var comps = await db.OrderItemDetails
                .Include(d => d.Item)
                .Include(d => d.OrderItem)
                .Where(d => d.Status == OrderItemStatus.Pending
                            && !d.IsLate
                            && d.KitchenStationId != null)
                .ToListAsync(ct);

            var lateComps = comps
                .Where(d => (now - d.OrderItem.SentAt).TotalMinutes > (d.Item.PrepMinutes ?? fallback))
                .ToList();
            foreach (var d in lateComps)
            {
                d.IsLate = true;
                d.UpdatedAt = now;
            }

            await db.SaveChangesAsync(ct);
            return Result.Success(new Response(lateLines.Count, lateComps.Count));
        }
    }
}
```

- [ ] **Step 4: Run test to verify it passes**

Run: `dotnet test tests/Rpom.Application.Tests --filter MarkLateOrderItemsTests`
Expected: PASS.

- [ ] **Step 5: Add the idempotency + component test**

Append to `MarkLateOrderItemsTests.cs`:

```csharp
    [Fact]
    public async Task IsIdempotent_DoesNotRestampAlreadyLate()
    {
        long id = await seed.AddPendingLineAsync(seed.ItemFastId, Now, minutesAgo: 30);

        await Handler().Handle(new MarkLateOrderItems.Command(), CancellationToken.None);
        var afterFirst = await seed.Ctx.OrderItems.AsNoTracking().FirstAsync(o => o.Id == id);
        afterFirst.IsLate.Should().BeTrue();

        // Second run must not throw and must leave the flag set.
        var res2 = await Handler().Handle(new MarkLateOrderItems.Command(), CancellationToken.None);
        res2.IsSuccess.Should().BeTrue();
        (await seed.Ctx.OrderItems.AsNoTracking().FirstAsync(o => o.Id == id)).IsLate.Should().BeTrue();
    }
```

- [ ] **Step 6: Run tests**

Run: `dotnet test tests/Rpom.Application.Tests --filter MarkLateOrderItemsTests`
Expected: PASS (2 tests).

- [ ] **Step 7: Commit**

```bash
git add src/Rpom.Application/Kitchen/MarkLateOrderItems tests/Rpom.Application.Tests/Kitchen/MarkLateOrderItemsTests.cs
git commit -m "feat(kitchen): MarkLateOrderItems command marks overdue PENDING dishes"
```

---

### Task 4: Quartz job + registration

**Files:**
- Create: `src/Rpom.Infrastructure/Kitchen/MarkLateOrderItemsJob.cs`
- Create: `src/Rpom.Infrastructure/Kitchen/ConfigureMarkLateOrderItemsJob.cs`
- Modify: `src/Rpom.Infrastructure/DependencyInjection.cs:98`

Wiring only; the logic is covered by Task 3. No unit test (Quartz scheduling verified by build + smoke run).

- [ ] **Step 1: Write the job**

Create `src/Rpom.Infrastructure/Kitchen/MarkLateOrderItemsJob.cs`:

```csharp
using MediatR;
using Microsoft.Extensions.Logging;
using Quartz;
using Rpom.Application.Kitchen.MarkLateOrderItems;

namespace Rpom.Infrastructure.Kitchen;

/// <summary>Runs the late-dish scan on a fixed interval (see ConfigureMarkLateOrderItemsJob).</summary>
[DisallowConcurrentExecution]
internal sealed class MarkLateOrderItemsJob(ISender sender, ILogger<MarkLateOrderItemsJob> logger) : IJob
{
    public async Task Execute(IJobExecutionContext context)
    {
        var result = await sender.Send(new MarkLateOrderItems.Command(), context.CancellationToken);
        if (result.IsSuccess)
            logger.LogInformation("MarkLate: {Lines} lines, {Comps} components stamped late",
                result.Value.LineCount, result.Value.ComponentCount);
        else
            logger.LogWarning("MarkLate failed: {Error}", result.Error.Code);
    }
}
```

- [ ] **Step 2: Write the trigger config**

Create `src/Rpom.Infrastructure/Kitchen/ConfigureMarkLateOrderItemsJob.cs`:

```csharp
using Quartz;

namespace Rpom.Infrastructure.Kitchen;

/// <summary>Schedules MarkLateOrderItemsJob every 30 seconds.</summary>
internal sealed class ConfigureMarkLateOrderItemsJob : IConfigureOptions<Quartz.QuartzOptions>
{
    public void Configure(QuartzOptions options)
    {
        string jobName = typeof(MarkLateOrderItemsJob).FullName!;

        options
            .AddJob<MarkLateOrderItemsJob>(configure => configure.WithIdentity(jobName))
            .AddTrigger(configure =>
                configure
                    .ForJob(jobName)
                    .WithSimpleSchedule(schedule =>
                        schedule.WithIntervalInSeconds(30).RepeatForever()));
    }
}
```

> Note: `IConfigureOptions<T>` lives in `Microsoft.Extensions.Options`; add `using Microsoft.Extensions.Options;` if the build complains. Mirror the exact using-set of `ConfigureProcessOutboxJob.cs`.

- [ ] **Step 3: Register the config**

In `src/Rpom.Infrastructure/DependencyInjection.cs`, immediately after line 98 (`services.ConfigureOptions<ConfigureProcessOutboxJob>();`), add:

```csharp
        services.ConfigureOptions<Kitchen.ConfigureMarkLateOrderItemsJob>();
```

- [ ] **Step 4: Build**

Run: `dotnet build`
Expected: Build succeeded, 0 errors.

- [ ] **Step 5: Commit**

```bash
git add src/Rpom.Infrastructure/Kitchen src/Rpom.Infrastructure/DependencyInjection.cs
git commit -m "feat(kitchen): schedule MarkLateOrderItems job every 30s"
```

---

### Task 5: `LateMinutes` at MarkDoneOrderItem

**Files:**
- Modify: `src/Rpom.Application/Cashier/MarkDoneOrderItem/MarkDoneOrderItem.cs`
- Test: `tests/Rpom.Application.Tests/Cashier/MarkDoneLateMinutesTests.cs`

- [ ] **Step 1: Write the failing test**

```csharp
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Tables;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Cashier.MarkDoneOrderItem;
using Rpom.Application.Tests.Kitchen;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.Tests.Cashier;

public sealed class MarkDoneLateMinutesTests(LateTestSeed seed) : IClassFixture<LateTestSeed>
{
    private static readonly DateTime Now = new(2026, 7, 5, 10, 18, 0, DateTimeKind.Utc);

    [Fact]
    public async Task MarkDone_FreezesLateMinutes_FromSentAtToDoneAt_MinusPrep()
    {
        // FAST item PrepMinutes=5; sent 18 min before Now → LateMinutes = 18 - 5 = 13.
        long id = await seed.AddPendingLineAsync(seed.ItemFastId, Now, minutesAgo: 18);
        var oi = await seed.Ctx.OrderItems.FirstAsync(o => o.Id == id);
        oi.Status = OrderItemStatus.Ready;
        await seed.Ctx.SaveChangesAsync();

        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(Now);
        var staff = Substitute.For<ICurrentStaff>();
        staff.StaffAccountId.Returns(1);
        var guard = Substitute.For<ITableOperationGuard>();
        guard.EnsureHeldAsync(seed.TableId, 1, Arg.Any<CancellationToken>()).Returns(Result.Success());
        var version = Substitute.For<IVersionService>();
        var config = Substitute.For<IConfigValueService>();
        config.GetAsync("kitchen.late_threshold_minutes", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<string?>("15"));

        var handler = new MarkDoneOrderItem.Handler(seed.Ctx, staff, clock, guard, version, config);
        var res = await handler.Handle(new MarkDoneOrderItem.Command(seed.TicketId, [id]), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        (await seed.Ctx.OrderItems.AsNoTracking().FirstAsync(o => o.Id == id)).LateMinutes.Should().Be(13);
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/Rpom.Application.Tests --filter MarkDoneLateMinutesTests`
Expected: FAIL — `Handler` constructor has no `IConfigValueService` parameter (compile error).

- [ ] **Step 3: Add config + LateMinutes to the handler**

In `src/Rpom.Application/Cashier/MarkDoneOrderItem/MarkDoneOrderItem.cs`:

Add the using at the top:
```csharp
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Configuration;
```

Change the handler constructor (line 33-38) to inject config:
```csharp
    internal sealed class Handler(
        IDbContext db,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock,
        ITableOperationGuard guard,
        IVersionService versionService,
        IConfigValueService config) : ICommandHandler<Command, Response>
```

Change the item load (line 53-55) to include the Item:
```csharp
            var items = await db.OrderItems
                .Include(oi => oi.Item)
                .Where(oi => ids.Contains(oi.Id) && oi.TicketId == request.TicketId)
                .ToListAsync(ct);
```

Replace the DONE loop (line 67-73) with:
```csharp
            DateTime now = clock.UtcNow;
            int fallback = await config.GetIntAsync(ConfigCodes.KitchenLateThresholdMinutes, 15, ct);
            foreach (var oi in items)
            {
                oi.Status = OrderItemStatus.Done;
                oi.DoneAt = now;
                oi.UpdatedAt = now;
                // Freeze lateness at completion (total customer wait − prep budget).
                oi.LateMinutes = (int)Math.Round((now - oi.SentAt).TotalMinutes)
                                 - (oi.Item.PrepMinutes ?? fallback);
            }
```

- [ ] **Step 4: Run test to verify it passes**

Run: `dotnet test tests/Rpom.Application.Tests --filter MarkDoneLateMinutesTests`
Expected: PASS.

- [ ] **Step 5: Build (all callers still compile)**

Run: `dotnet build`
Expected: Build succeeded — DI resolves the new `IConfigValueService` parameter (already registered).

- [ ] **Step 6: Commit**

```bash
git add src/Rpom.Application/Cashier/MarkDoneOrderItem/MarkDoneOrderItem.cs tests/Rpom.Application.Tests/Cashier/MarkDoneLateMinutesTests.cs
git commit -m "feat(kitchen): freeze OrderItem.LateMinutes at MarkDone"
```

---

### Task 6: `LateMinutes` at MarkDoneComponent

**Files:**
- Modify: `src/Rpom.Application/Cashier/MarkDoneComponent/MarkDoneComponent.cs`
- Test: `tests/Rpom.Application.Tests/Cashier/MarkDoneComponentLateMinutesTests.cs`

- [ ] **Step 1: Write the failing test**

```csharp
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Tables;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Cashier.MarkDoneComponent;
using Rpom.Application.Tests.Kitchen;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.Tests.Cashier;

public sealed class MarkDoneComponentLateMinutesTests(LateTestSeed seed) : IClassFixture<LateTestSeed>
{
    private static readonly DateTime Now = new(2026, 7, 5, 10, 30, 0, DateTimeKind.Utc);

    [Fact]
    public async Task MarkDoneComponent_FreezesLateMinutes_FromParentSentAt()
    {
        // Parent set container sent 30 min ago; component item PrepMinutes=5 → 30 - 5 = 25.
        var parent = new OrderItem
        {
            OrderId = seed.OrderId, TicketId = seed.TicketId, ItemId = seed.ItemSlowId,
            ItemCode = "SET", ItemName = "Combo", UomId = 1, UomCode = "PLATE", UomName = "Đĩa",
            Quantity = 1, KitchenStationId = null, Status = OrderItemStatus.Processing,
            SentAt = Now.AddMinutes(-30), CreatedAt = Now.AddMinutes(-30), UpdatedAt = Now.AddMinutes(-30)
        };
        seed.Ctx.OrderItems.Add(parent);
        await seed.Ctx.SaveChangesAsync();

        var comp = new OrderItemDetail
        {
            OrderItemId = parent.Id, ItemId = seed.ItemFastId, ItemName = "Món nhanh",
            ComponentType = "MAIN_COMPONENT", Quantity = 1,
            KitchenStationId = seed.StationId, Status = OrderItemStatus.Ready,
            UpdatedAt = Now.AddMinutes(-30)
        };
        seed.Ctx.OrderItemDetails.Add(comp);
        await seed.Ctx.SaveChangesAsync();

        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(Now);
        var staff = Substitute.For<ICurrentStaff>();
        staff.StaffAccountId.Returns(1);
        var guard = Substitute.For<ITableOperationGuard>();
        guard.EnsureHeldAsync(seed.TableId, 1, Arg.Any<CancellationToken>()).Returns(Result.Success());
        var version = Substitute.For<IVersionService>();
        var config = Substitute.For<IConfigValueService>();
        config.GetAsync("kitchen.late_threshold_minutes", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<string?>("15"));

        var handler = new MarkDoneComponent.Handler(seed.Ctx, staff, clock, guard, version, config);
        var res = await handler.Handle(new MarkDoneComponent.Command(seed.TicketId, [comp.Id]), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        (await seed.Ctx.OrderItemDetails.AsNoTracking().FirstAsync(d => d.Id == comp.Id)).LateMinutes.Should().Be(25);
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/Rpom.Application.Tests --filter MarkDoneComponentLateMinutesTests`
Expected: FAIL — `Handler` has no `IConfigValueService` parameter.

- [ ] **Step 3: Add config + LateMinutes to the handler**

In `src/Rpom.Application/Cashier/MarkDoneComponent/MarkDoneComponent.cs`:

Add usings:
```csharp
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Configuration;
```

Change the handler constructor (line 29-34) to inject config:
```csharp
    internal sealed class Handler(
        IDbContext db,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock,
        ITableOperationGuard guard,
        IVersionService versionService,
        IConfigValueService config) : ICommandHandler<Command, Response>
```

Change the component load (line 49-51) to include Item + parent OrderItem:
```csharp
            var comps = await db.OrderItemDetails
                .Include(d => d.Item)
                .Include(d => d.OrderItem)
                .Where(d => ids.Contains(d.Id))
                .ToListAsync(ct);
```

Replace the DONE loop (line 64-70) with:
```csharp
            DateTime now = clock.UtcNow;
            int fallback = await config.GetIntAsync(ConfigCodes.KitchenLateThresholdMinutes, 15, ct);
            foreach (var d in comps)
            {
                d.Status = OrderItemStatus.Done;
                d.DoneAt = now;
                d.UpdatedAt = now;
                // Component clock anchored on the parent's SentAt (components have no own send time).
                d.LateMinutes = (int)Math.Round((now - d.OrderItem.SentAt).TotalMinutes)
                                - (d.Item.PrepMinutes ?? fallback);
            }
```

- [ ] **Step 4: Run test to verify it passes**

Run: `dotnet test tests/Rpom.Application.Tests --filter MarkDoneComponentLateMinutesTests`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add src/Rpom.Application/Cashier/MarkDoneComponent/MarkDoneComponent.cs tests/Rpom.Application.Tests/Cashier/MarkDoneComponentLateMinutesTests.cs
git commit -m "feat(kitchen): freeze OrderItemDetail.LateMinutes at MarkDoneComponent"
```

---

### Task 7: Surface `IsLate` on the KDS board

**Files:**
- Modify: `src/Rpom.Application/Kitchen/GetKitchenOrders/GetKitchenOrders.cs`
- Test: `tests/Rpom.Application.Tests/Kitchen/GetKitchenOrdersLateTests.cs`

- [ ] **Step 1: Write the failing test**

```csharp
using FluentAssertions;
using NSubstitute;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Kitchen.GetKitchenOrders;

namespace Rpom.Application.Tests.Kitchen;

public sealed class GetKitchenOrdersLateTests(LateTestSeed seed) : IClassFixture<LateTestSeed>
{
    private static readonly DateTime Now = new(2026, 7, 5, 11, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Board_ExposesIsLate_OnItemAndOrder()
    {
        long id = await seed.AddPendingLineAsync(seed.ItemFastId, Now, minutesAgo: 40);
        var oi = await seed.Ctx.OrderItems.FindAsync(id);
        oi!.IsLate = true;
        await seed.Ctx.SaveChangesAsync();

        var staff = Substitute.For<ICurrentStaff>();
        staff.KitchenStationId.Returns(seed.StationId);

        var res = await new GetKitchenOrders.Handler(seed.Ctx, staff)
            .Handle(new GetKitchenOrders.Query(), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        var order = res.Value.Areas.SelectMany(a => a.Orders).First(o => o.OrderId == seed.OrderId);
        order.IsLate.Should().BeTrue();
        order.Items.Should().Contain(i => i.Id == id && i.IsLate);
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/Rpom.Application.Tests --filter GetKitchenOrdersLateTests`
Expected: FAIL — `KitchenItem` / `KitchenOrder` have no `IsLate` member (compile error).

- [ ] **Step 3: Add `IsLate` to the records + projections**

In `src/Rpom.Application/Kitchen/GetKitchenOrders/GetKitchenOrders.cs`:

Add `bool IsLate` as the last field of `KitchenOrder` (after `Items`, line 38) — put it before `Items` so the positional list stays readable:
```csharp
    public sealed record KitchenOrder(
        long OrderId,
        short OrderNumber,
        string OrderStatus,
        DateTime? SentAt,
        long TicketId,
        string TicketCode,
        int TableId,
        string TableCode,
        bool IsPinned,
        DateTime? PinnedAt,
        bool IsLate,
        IReadOnlyList<KitchenItem> Items);
```

Add `bool IsLate` as the last field of `KitchenItem` (after `ParentIsReturn`, line 56):
```csharp
        bool? ParentIsReturn,
        bool IsLate);
```

Add `bool IsLate` as the last field of `Flat` (after `ParentIsReturn`, line 65):
```csharp
        bool IsReturn, bool? ParentIsReturn, bool IsLate);
```

In the `lineRows` projection (line 90-97), add `oi.IsLate` as the final argument:
```csharp
                    oi.OriginalOrderItemId != null, null, oi.IsLate))
```

In the `compRows` projection (line 107-114), add `d.IsLate` as the final argument:
```csharp
                    d.OrderItem.OriginalOrderItemId != null, d.OrderItem.OriginalOrderItemId != null, d.IsLate))
```

In the `KitchenOrder` construction (line 137-141), add the order-level `IsLate` before the items list:
```csharp
                        .Select(go => new KitchenOrder(
                            go.Key.OrderId, go.Key.OrderNo, go.Key.OrderStatus, go.Key.OrderSentAt,
                            go.Key.TicketId, go.Key.TicketCode, go.Key.TableId, go.Key.TableCode,
                            pins.ContainsKey(go.Key.OrderId),
                            pins.TryGetValue(go.Key.OrderId, out var pa) ? pa : null,
                            go.Any(x => x.IsLate),
```

In the `KitchenItem` construction (line 143-147), add `x.IsLate` as the final argument:
```csharp
                                    x.IsReturn, x.ParentIsReturn, x.IsLate))
```

- [ ] **Step 4: Run test to verify it passes**

Run: `dotnet test tests/Rpom.Application.Tests --filter GetKitchenOrdersLateTests`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add src/Rpom.Application/Kitchen/GetKitchenOrders/GetKitchenOrders.cs tests/Rpom.Application.Tests/Kitchen/GetKitchenOrdersLateTests.cs
git commit -m "feat(kitchen): surface IsLate on KDS board (item + order)"
```

---

### Task 8: Surface `IsLate` + `LateMinutes` on cashier ticket details

**Files:**
- Modify: `src/Rpom.Application/Cashier/GetTicketDetails/GetTicketDetails.cs`
- Test: `tests/Rpom.Application.Tests/Cashier/GetTicketDetailsLateTests.cs`

- [ ] **Step 1: Write the failing test**

```csharp
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Cashier.GetTicketDetails;
using Rpom.Application.Tests.Kitchen;
using Rpom.Domain.Sales;

namespace Rpom.Application.Tests.Cashier;

public sealed class GetTicketDetailsLateTests(LateTestSeed seed) : IClassFixture<LateTestSeed>
{
    private static readonly DateTime Now = new(2026, 7, 5, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task TicketDetails_ExposeIsLate_AndLateMinutes()
    {
        long id = await seed.AddPendingLineAsync(seed.ItemFastId, Now, minutesAgo: 40);
        var oi = await seed.Ctx.OrderItems.FirstAsync(o => o.Id == id);
        oi.IsLate = true;
        oi.LateMinutes = 35;
        await seed.Ctx.SaveChangesAsync();

        var res = await new GetTicketDetails.Handler(seed.Ctx)
            .Handle(new GetTicketDetails.Query(seed.TicketId), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        var batch = res.Value.OrderedItems.First(b => b.OrderId == seed.OrderId);
        batch.IsLate.Should().BeTrue();
        var line = batch.Items.First(i => i.OrderItemId == id);
        line.IsLate.Should().BeTrue();
        line.LateMinutes.Should().Be(35);
    }
}
```

> Confirm the `GetTicketDetails.Handler` constructor signature before writing the test — if it takes more than `IDbContext`, match it. (Per CLAUDE.md it is `Handler(IDbContext db)`.)

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/Rpom.Application.Tests --filter GetTicketDetailsLateTests`
Expected: FAIL — `OrderedItem`/`OrderBatch` have no `IsLate`/`LateMinutes` (compile error).

- [ ] **Step 3: Add fields to the records**

In `src/Rpom.Application/Cashier/GetTicketDetails/GetTicketDetails.cs`:

`OrderBatch` (line 84-92) — add `bool IsLate` before `Items`:
```csharp
    public sealed record OrderBatch(
        long OrderId,
        short OrderNumber,
        string Status,
        DateTime? SentAt,
        int? CreatedByStaffId,
        string? CreatedByStaffName,
        string? Notes,
        bool IsLate,
        IReadOnlyList<OrderedItem> Items);
```

`OrderedItem` (line 94-119) — add `bool IsLate, int? LateMinutes` before `Components`:
```csharp
        long? OriginalOrderItemId,
        string? Notes,
        bool IsLate,
        int? LateMinutes,
        IReadOnlyList<OrderedComponent> Components);
```

`OrderedComponent` (line 121-134) — add `bool IsLate, int? LateMinutes` at the end:
```csharp
        DateTime? StartCookAt,
        DateTime? ReadyAt,
        DateTime? DoneAt,
        bool IsLate,
        int? LateMinutes);
```

- [ ] **Step 4: Update the projections**

Locate the OrderItem projection (around line 305-325, the `db.OrderItems.Where(...).Select(...)`). Add `oi.IsLate` and `oi.LateMinutes` to the anonymous projection, then thread them into the `OrderedItem` construction (around line 353-360) before the components list, and into `OrderedComponent` construction (around line 358-362) at the end using `d.IsLate`, `d.LateMinutes`. Add the batch-level value in the `OrderBatch` construction (around line 365) as `orderItemsOfThisOrder.Any(x => x.IsLate)`.

Because the exact intermediate variable names in this handler must match what is already there, open the file and make these edits precisely:
1. In the OrderItems `.Select` anonymous type, add `oi.IsLate`, `oi.LateMinutes`.
2. In the OrderItemDetails `.Select` (the `d => ...` projection, around line 340-345), add `d.IsLate`, `d.LateMinutes`.
3. In the `OrderedComponent(...)` constructor call, append `<detailProjection>.IsLate, <detailProjection>.LateMinutes`.
4. In the `OrderedItem(...)` constructor call, insert `<itemProjection>.IsLate, <itemProjection>.LateMinutes` before the `Components` argument.
5. In the `OrderBatch(...)` constructor call, insert the `IsLate` argument before the `Items` argument, computed as `oi.Any(x => x.IsLate)` over that order's grouped items (matching the existing grouping variable).

- [ ] **Step 5: Run test to verify it passes**

Run: `dotnet test tests/Rpom.Application.Tests --filter GetTicketDetailsLateTests`
Expected: PASS.

- [ ] **Step 6: Full test run + build**

Run: `dotnet build && dotnet test tests/Rpom.Application.Tests`
Expected: Build succeeded; all tests PASS.

- [ ] **Step 7: Commit**

```bash
git add src/Rpom.Application/Cashier/GetTicketDetails/GetTicketDetails.cs tests/Rpom.Application.Tests/Cashier/GetTicketDetailsLateTests.cs
git commit -m "feat(kitchen): surface IsLate + LateMinutes on cashier ticket details"
```

---

## Self-review notes

- **Spec coverage:** A.1 schema → Task 1; A.2 rule + A.3 job → Tasks 3–4; A.6 LateMinutes at MarkDone → Tasks 5–6; A.4 surfacing → Tasks 7–8. Part B intentionally excluded (out of scope).
- **Type consistency:** `MarkLateOrderItems.Command`/`Response`, `ConfigCodes.KitchenLateThresholdMinutes`, and the added record fields (`IsLate`, `LateMinutes`) are used consistently across tasks.
- **Config key:** reuses existing `kitchen.late_threshold_minutes` (15); no new seed.
- **Known follow-up (not this plan):** `ExecuteUpdateAsync` set-based optimization for the job if the PENDING backlog ever grows large; FE badge wiring in `KdsBoard.tsx` + cashier bill-review; DomainVersion `KITCHEN` bump on `Item.PrepMinutes` edit in `UpdateItem`.
