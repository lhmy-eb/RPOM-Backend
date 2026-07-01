# Print Service — Backend (API-side) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build the API-side print infrastructure — `PrintJob`/`PrintConfig`/`PrintTemplate` data model, the HTTP contract the Windows Print Service polls, and the triggers that enqueue print jobs (SendOrder → kitchen slips, CloseTicket → final bill).

**Architecture:** Pragmatic Clean Architecture + CQRS via MediatR, exactly like the rest of RPOM. New entities live in `Rpom.Domain/Operations` (alongside the existing `Printer`). One use-case = one file under `Rpom.Application`. Convention-based endpoints under `Rpom.Api/Endpoints`. No direct DB access from the Print Service — everything goes through the endpoints built here.

**Tech Stack:** ASP.NET Core 10, EF Core + PostgreSQL, MediatR, FluentValidation, xUnit + Testcontainers (PostgreSQL) + NSubstitute + FluentAssertions.

**Scope note:** This is **Plan A of 2**. Plan B (the `Rpom.PrintService` Windows Service with DevExpress XtraReports + spooler printing) is a separate plan that consumes the HTTP contract defined here. Do not build the Windows Service in this plan.

**Spec:** `docs/superpowers/specs/2026-06-30-print-service-design.md`

---

## Conventions recap (read before starting)

- **Constants**: status/type values are `public const string` in a `static class` under `Rpom.Domain/Operations/` (mirror `PrinterType.cs`, `OrderItemStatus.cs`).
- **Errors**: `<Aggregate>Errors.cs` in domain with `Error.NotFound(...)`/`Error.Conflict(...)` (mirror `TicketErrors.cs`).
- **Use case**: one file per use case under `Rpom.Application/<Area>/<UseCase>/<UseCase>.cs`, with nested `Command`/`Query`, `Response`, `Validator?`, `Handler`. Response is per-usecase, never shared.
- **Endpoint**: `internal sealed class XxxEndpoint : IEndpoint` under `Rpom.Api/Endpoints/<Persona>/<Aggregate>/`, `.WithTags("<Aggregate>")`, `.RequireAuthorization(Permissions.X)`. Auto-discovered — no manual registration.
- **Handler writes AuditLog** inline + `versionService.BumpAsync` AFTER `SaveChangesAsync` (only for relevant scopes; print jobs do NOT need a version scope — they are polled directly).
- **Tests**: integration tests use `Testcontainers.PostgreSql` + real `MigrateAsync()` + NSubstitute fakes for `ICurrentStaff`/`IDateTimeProvider`/`IVersionService`/`ITableOperationGuard`. Place under `tests/Rpom.Application.Tests/Operations/` (new folder) or `.../Cashier/` for trigger tests.
- **EF config**: `internal sealed class XxxConfiguration : IEntityTypeConfiguration<Xxx>` under `Rpom.Infrastructure/Database/Configurations/Operations/`. Auto-applied via `ApplyConfigurationsFromAssembly`.
- **Build/test**: `dotnet build`, `dotnet test`. Migration: `dotnet ef migrations add <Name> --project src/Rpom.Infrastructure --startup-project src/Rpom.Api`.

---

## File Structure

**Domain (`src/Rpom.Domain/Operations/`)**
- `PrintJob.cs` — print job entity
- `PrintJobStatus.cs` — PENDING | PRINTED | FAILED
- `PrintType.cs` — TAM_TINH | KET_THUC | BEP
- `PrintEntityType.cs` — TICKET | ORDER_ITEM | ORDER_ITEM_DETAIL
- `PrintJobErrors.cs` — errors
- `PrintConfig.cs` — print-type→printer mapping per scope
- `PrintConfigErrors.cs`
- `PrintTemplate.cs` — uploaded .repx template
- `PrintTemplateErrors.cs`

**Infrastructure (`src/Rpom.Infrastructure/Database/Configurations/Operations/`)**
- `PrintJobConfiguration.cs`
- `PrintConfigConfiguration.cs`
- `PrintTemplateConfiguration.cs`
- migration under `Migrations/`

**Application**
- `Rpom.Application/Printing/EnqueuePrintJob/EnqueuePrintJob.cs` — generic create (TAM_TINH/KET_THUC manual + reused internally)
- `Rpom.Application/Printing/GetPrintJobs/GetPrintJobs.cs` — Print Service poll
- `Rpom.Application/Printing/UpdatePrintJobStatus/UpdatePrintJobStatus.cs`
- `Rpom.Application/Printing/GetPrintData/GetPrintData.cs` — data payload for binding
- `Rpom.Application/Printing/RegisterPrinters/RegisterPrinters.cs`
- `Rpom.Application/Printing/GetCounterPrinters/GetCounterPrinters.cs`
- `Rpom.Application/Printing/SavePrintConfig/SavePrintConfig.cs`
- `Rpom.Application/Printing/UploadPrintTemplate/UploadPrintTemplate.cs`
- `Rpom.Application/Printing/ListPrintTemplates/ListPrintTemplates.cs`
- `Rpom.Application/Printing/GetUpdatedTemplates/GetUpdatedTemplates.cs` — Print Service sync
- `Rpom.Application/Printing/DeletePrintTemplate/DeletePrintTemplate.cs`
- `Rpom.Application/Printing/PrintJobEnqueuer.cs` — shared service used by SendOrder/CloseTicket triggers
- `Rpom.Application/Abstraction/Printing/IPrintJobEnqueuer.cs` — abstraction

**Api (`src/Rpom.Api/Endpoints/`)**
- `System/Printing/GetPrintJobsEndpoint.cs`
- `System/Printing/UpdatePrintJobStatusEndpoint.cs`
- `System/Printing/GetPrintDataEndpoint.cs`
- `System/Printing/RegisterPrintersEndpoint.cs`
- `System/Printing/GetUpdatedTemplatesEndpoint.cs`
- `Cashier/Printing/EnqueuePrintJobEndpoint.cs`
- `Cashier/Printing/GetCounterPrintersEndpoint.cs`
- `Cashier/Printing/SavePrintConfigEndpoint.cs`
- `Erp/PrintTemplates/UploadPrintTemplateEndpoint.cs`
- `Erp/PrintTemplates/ListPrintTemplatesEndpoint.cs`
- `Erp/PrintTemplates/DeletePrintTemplateEndpoint.cs`

**Modified**
- `Rpom.Application/Abstraction/Data/IDbContext.cs` — add 3 DbSets
- `Rpom.Infrastructure/Database/ApplicationDbContext.cs` — add 3 DbSets
- `Rpom.Application/Access/Permissions.cs` — add print permissions
- `Rpom.Application/Configuration/ConfigCodes.cs` — add `print.auto_close_after_payment`
- `Rpom.Application/Cashier/SendOrder/SendOrder.cs` — enqueue BEP jobs
- `Rpom.Application/Cashier/CloseTicket/CloseTicket.cs` — enqueue KET_THUC job when auto-close on

---

## Phase 1 — Data Model

### Task 1: Print constants + PrintJob entity

**Files:**
- Create: `src/Rpom.Domain/Operations/PrintJobStatus.cs`
- Create: `src/Rpom.Domain/Operations/PrintType.cs`
- Create: `src/Rpom.Domain/Operations/PrintEntityType.cs`
- Create: `src/Rpom.Domain/Operations/PrintJob.cs`

> Note: there is an existing `PrinterType.cs` (KITCHEN|CASHIER). Do NOT confuse it with the new `PrintType.cs` (TAM_TINH|KET_THUC|BEP). Different concept, different file.

- [ ] **Step 1: Create the constant classes**

`src/Rpom.Domain/Operations/PrintJobStatus.cs`:
```csharp
namespace Rpom.Domain.Operations;

/// <summary>PrintJob.Status lifecycle. PENDING → PRINTED | FAILED. Reprint = new job.</summary>
public static class PrintJobStatus
{
    public const string Pending = "PENDING";
    public const string Printed = "PRINTED";
    public const string Failed = "FAILED";
}
```

`src/Rpom.Domain/Operations/PrintType.cs`:
```csharp
namespace Rpom.Domain.Operations;

/// <summary>PrintJob.PrintType / PrintConfig.PrintType / PrintTemplate.PrintType.</summary>
public static class PrintType
{
    /// <summary>Provisional bill (tạm tính) — cashier-triggered.</summary>
    public const string TamTinh = "TAM_TINH";

    /// <summary>Final paid bill (kết thúc) — auto on full payment or cashier-triggered.</summary>
    public const string KetThuc = "KET_THUC";

    /// <summary>Kitchen order slip (in bếp) — auto on SendOrder.</summary>
    public const string Bep = "BEP";
}
```

`src/Rpom.Domain/Operations/PrintEntityType.cs`:
```csharp
namespace Rpom.Domain.Operations;

/// <summary>PrintJob.EntityType — what EntityId points to.</summary>
public static class PrintEntityType
{
    public const string Ticket = "TICKET";
    public const string OrderItem = "ORDER_ITEM";
    public const string OrderItemDetail = "ORDER_ITEM_DETAIL";
}
```

- [ ] **Step 2: Create the PrintJob entity**

`src/Rpom.Domain/Operations/PrintJob.cs`:
```csharp
using Rpom.Domain.Common;
using Rpom.Domain.Restaurant;

namespace Rpom.Domain.Operations;

/// <summary>
///     A queued print request. Created by API triggers (SendOrder, CloseTicket) or
///     by the cashier (tạm tính / kết thúc). Polled by the Windows Print Service,
///     which resolves data + template, prints to PrinterName via the spooler, and
///     reports back PRINTED | FAILED. Reprint = a brand new PrintJob (no retry).
/// </summary>
public class PrintJob : Entity
{
    public long Id { get; set; }

    /// <summary>TAM_TINH | KET_THUC | BEP (see <see cref="PrintType" />).</summary>
    public string PrintType { get; set; } = null!;

    /// <summary>TICKET | ORDER_ITEM | ORDER_ITEM_DETAIL (see <see cref="PrintEntityType" />).</summary>
    public string EntityType { get; set; } = null!;

    /// <summary>The id of the entity to render (Ticket.Id, OrderItem.Id, or OrderItemDetail.Id).</summary>
    public long EntityId { get; set; }

    /// <summary>Windows printer name resolved from PrintConfig at enqueue time.</summary>
    public string PrinterName { get; set; } = null!;

    /// <summary>Cashier scope (XOR with KitchenStationId). Set for TAM_TINH/KET_THUC.</summary>
    public int? CounterId { get; set; }

    /// <summary>Kitchen scope (XOR with CounterId). Set for BEP.</summary>
    public int? KitchenStationId { get; set; }

    /// <summary>PENDING | PRINTED | FAILED (see <see cref="PrintJobStatus" />).</summary>
    public string Status { get; set; } = PrintJobStatus.Pending;

    /// <summary>Failure detail reported by the Print Service. NULL until FAILED.</summary>
    public string? ErrorMessage { get; set; }

    /// <summary>Poll cursor — Print Service orders pending jobs by CreatedAt.</summary>
    public DateTime CreatedAt { get; set; }

    public DateTime? PrintedAt { get; set; }

    public virtual Counter? Counter { get; set; }
    public virtual KitchenStation? KitchenStation { get; set; }
}
```

- [ ] **Step 3: Build**

Run: `dotnet build src/Rpom.Domain`
Expected: PASS (no consumers yet).

- [ ] **Step 4: Commit**

```bash
git add src/Rpom.Domain/Operations/PrintJobStatus.cs src/Rpom.Domain/Operations/PrintType.cs src/Rpom.Domain/Operations/PrintEntityType.cs src/Rpom.Domain/Operations/PrintJob.cs
git commit -m "feat(print): add PrintJob entity + status/type constants"
```

---

### Task 2: PrintConfig + PrintTemplate entities + error classes

**Files:**
- Create: `src/Rpom.Domain/Operations/PrintConfig.cs`
- Create: `src/Rpom.Domain/Operations/PrintTemplate.cs`
- Create: `src/Rpom.Domain/Operations/PrintJobErrors.cs`
- Create: `src/Rpom.Domain/Operations/PrintConfigErrors.cs`
- Create: `src/Rpom.Domain/Operations/PrintTemplateErrors.cs`

- [ ] **Step 1: PrintConfig entity**

`src/Rpom.Domain/Operations/PrintConfig.cs`:
```csharp
using Rpom.Domain.Common;
using Rpom.Domain.Restaurant;

namespace Rpom.Domain.Operations;

/// <summary>
///     Maps a (scope, PrintType) to the Windows printer the cashier/kitchen picked
///     once in config. Enqueue resolves PrinterName from here. Scope is Counter
///     (cashier: TAM_TINH/KET_THUC) XOR KitchenStation (kitchen: BEP).
/// </summary>
public class PrintConfig : Entity
{
    public int Id { get; set; }

    /// <summary>Cashier scope (XOR with KitchenStationId).</summary>
    public int? CounterId { get; set; }

    /// <summary>Kitchen scope (XOR with CounterId).</summary>
    public int? KitchenStationId { get; set; }

    /// <summary>TAM_TINH | KET_THUC | BEP (see <see cref="PrintType" />).</summary>
    public string PrintType { get; set; } = null!;

    /// <summary>Windows printer name selected by staff.</summary>
    public string PrinterName { get; set; } = null!;

    public DateTime UpdatedAt { get; set; }

    public virtual Counter? Counter { get; set; }
    public virtual KitchenStation? KitchenStation { get; set; }
}
```

- [ ] **Step 2: PrintTemplate entity**

`src/Rpom.Domain/Operations/PrintTemplate.cs`:
```csharp
using Rpom.Domain.Common;

namespace Rpom.Domain.Operations;

/// <summary>
///     A DevExpress .repx layout uploaded via ERP, fetched by the Print Service for
///     local caching. One active template per PrintType. Version is a monotonic
///     counter bumped on each upload so the Print Service can sync incrementally.
/// </summary>
public class PrintTemplate : Entity
{
    public int Id { get; set; }

    /// <summary>TAM_TINH | KET_THUC | BEP (see <see cref="PrintType" />).</summary>
    public string PrintType { get; set; } = null!;

    public string Name { get; set; } = null!;

    /// <summary>Raw .repx file bytes.</summary>
    public byte[] FileContent { get; set; } = null!;

    /// <summary>Monotonic version bumped each upload — Print Service incremental sync cursor.</summary>
    public int Version { get; set; }

    public DateTime UpdatedAt { get; set; }
}
```

- [ ] **Step 3: Error classes**

`src/Rpom.Domain/Operations/PrintJobErrors.cs`:
```csharp
using Rpom.Domain.Common;

namespace Rpom.Domain.Operations;

public static class PrintJobErrors
{
    public static readonly Error NotFound = Error.NotFound(
        "PrintJob.NotFound", "Lệnh in không tồn tại.");

    public static readonly Error ConfigMissing = Error.Conflict(
        "PrintJob.ConfigMissing", "Chưa cấu hình máy in cho loại in này.");

    public static readonly Error InvalidPrintType = Error.Failure(
        "PrintJob.InvalidPrintType", "Loại in không hợp lệ.");

    public static readonly Error InvalidStatus = Error.Failure(
        "PrintJob.InvalidStatus", "Trạng thái lệnh in không hợp lệ.");

    public static readonly Error EntityNotFound = Error.NotFound(
        "PrintJob.EntityNotFound", "Dữ liệu nguồn của lệnh in không tồn tại.");
}
```

`src/Rpom.Domain/Operations/PrintConfigErrors.cs`:
```csharp
using Rpom.Domain.Common;

namespace Rpom.Domain.Operations;

public static class PrintConfigErrors
{
    public static readonly Error PrinterNotRegistered = Error.Conflict(
        "PrintConfig.PrinterNotRegistered",
        "Máy in chưa được Print Service đăng ký cho quầy/bếp này.");

    public static readonly Error InvalidScope = Error.Failure(
        "PrintConfig.InvalidScope",
        "Phải chỉ định đúng một trong hai: quầy (CounterId) hoặc bếp (KitchenStationId).");
}
```

`src/Rpom.Domain/Operations/PrintTemplateErrors.cs`:
```csharp
using Rpom.Domain.Common;

namespace Rpom.Domain.Operations;

public static class PrintTemplateErrors
{
    public static readonly Error NotFound = Error.NotFound(
        "PrintTemplate.NotFound", "Mẫu in không tồn tại.");

    public static readonly Error EmptyFile = Error.Failure(
        "PrintTemplate.EmptyFile", "File mẫu in rỗng.");
}
```

- [ ] **Step 4: Build to confirm error factories resolve**

The available factories are `Error.Failure`, `Error.NotFound`, `Error.Conflict`, `Error.BadRequest`, `Error.Unauthorized` (verified in `src/Rpom.Domain/Common/Error.cs`). The files above use only `Failure`/`NotFound`/`Conflict` — all exist.

Run: `dotnet build src/Rpom.Domain`
Expected: PASS

- [ ] **Step 5: Commit**

```bash
git add src/Rpom.Domain/Operations/PrintConfig.cs src/Rpom.Domain/Operations/PrintTemplate.cs src/Rpom.Domain/Operations/PrintJobErrors.cs src/Rpom.Domain/Operations/PrintConfigErrors.cs src/Rpom.Domain/Operations/PrintTemplateErrors.cs
git commit -m "feat(print): add PrintConfig + PrintTemplate entities + errors"
```

---

### Task 3: EF configurations

**Files:**
- Create: `src/Rpom.Infrastructure/Database/Configurations/Operations/PrintJobConfiguration.cs`
- Create: `src/Rpom.Infrastructure/Database/Configurations/Operations/PrintConfigConfiguration.cs`
- Create: `src/Rpom.Infrastructure/Database/Configurations/Operations/PrintTemplateConfiguration.cs`

- [ ] **Step 1: PrintJobConfiguration**

`src/Rpom.Infrastructure/Database/Configurations/Operations/PrintJobConfiguration.cs`:
```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Rpom.Domain.Operations;

namespace Rpom.Infrastructure.Database.Configurations.Operations;

internal sealed class PrintJobConfiguration : IEntityTypeConfiguration<PrintJob>
{
    public void Configure(EntityTypeBuilder<PrintJob> builder)
    {
        builder.HasKey(x => x.Id);

        builder.Property(x => x.PrintType).IsRequired().HasMaxLength(20);
        builder.Property(x => x.EntityType).IsRequired().HasMaxLength(20);
        builder.Property(x => x.PrinterName).IsRequired().HasMaxLength(100);
        builder.Property(x => x.Status).IsRequired().HasMaxLength(20)
            .HasDefaultValue(PrintJobStatus.Pending);
        builder.Property(x => x.ErrorMessage).HasMaxLength(1000);
        builder.Property(x => x.CreatedAt).HasDefaultValueSql("now()");

        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_print_job_type",
                "print_type IN ('TAM_TINH', 'KET_THUC', 'BEP')");
            t.HasCheckConstraint("ck_print_job_status",
                "status IN ('PENDING', 'PRINTED', 'FAILED')");
            t.HasCheckConstraint("ck_print_job_scope",
                "(counter_id IS NOT NULL) <> (kitchen_station_id IS NOT NULL)");
        });

        // Poll index — Print Service filters by scope + status, orders by CreatedAt.
        builder.HasIndex(x => new { x.Status, x.CounterId, x.CreatedAt })
            .HasDatabaseName("ix_print_job_poll_counter");
        builder.HasIndex(x => new { x.Status, x.KitchenStationId, x.CreatedAt })
            .HasDatabaseName("ix_print_job_poll_kitchen");

        builder.HasOne(x => x.Counter)
            .WithMany()
            .HasForeignKey(x => x.CounterId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.KitchenStation)
            .WithMany()
            .HasForeignKey(x => x.KitchenStationId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
```

- [ ] **Step 2: PrintConfigConfiguration**

`src/Rpom.Infrastructure/Database/Configurations/Operations/PrintConfigConfiguration.cs`:
```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Rpom.Domain.Operations;

namespace Rpom.Infrastructure.Database.Configurations.Operations;

internal sealed class PrintConfigConfiguration : IEntityTypeConfiguration<PrintConfig>
{
    public void Configure(EntityTypeBuilder<PrintConfig> builder)
    {
        builder.HasKey(x => x.Id);

        builder.Property(x => x.PrintType).IsRequired().HasMaxLength(20);
        builder.Property(x => x.PrinterName).IsRequired().HasMaxLength(100);
        builder.Property(x => x.UpdatedAt).HasDefaultValueSql("now()");

        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_print_config_type",
                "print_type IN ('TAM_TINH', 'KET_THUC', 'BEP')");
            t.HasCheckConstraint("ck_print_config_scope",
                "(counter_id IS NOT NULL) <> (kitchen_station_id IS NOT NULL)");
        });

        // One printer per (scope, print type).
        builder.HasIndex(x => new { x.CounterId, x.PrintType })
            .IsUnique()
            .HasDatabaseName("ux_print_config_counter_type")
            .HasFilter("counter_id IS NOT NULL");
        builder.HasIndex(x => new { x.KitchenStationId, x.PrintType })
            .IsUnique()
            .HasDatabaseName("ux_print_config_kitchen_type")
            .HasFilter("kitchen_station_id IS NOT NULL");

        builder.HasOne(x => x.Counter)
            .WithMany()
            .HasForeignKey(x => x.CounterId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.KitchenStation)
            .WithMany()
            .HasForeignKey(x => x.KitchenStationId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
```

- [ ] **Step 3: PrintTemplateConfiguration**

`src/Rpom.Infrastructure/Database/Configurations/Operations/PrintTemplateConfiguration.cs`:
```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Rpom.Domain.Operations;

namespace Rpom.Infrastructure.Database.Configurations.Operations;

internal sealed class PrintTemplateConfiguration : IEntityTypeConfiguration<PrintTemplate>
{
    public void Configure(EntityTypeBuilder<PrintTemplate> builder)
    {
        builder.HasKey(x => x.Id);

        builder.Property(x => x.PrintType).IsRequired().HasMaxLength(20);
        builder.Property(x => x.Name).IsRequired().HasMaxLength(100);
        builder.Property(x => x.FileContent).IsRequired();
        builder.Property(x => x.UpdatedAt).HasDefaultValueSql("now()");

        builder.ToTable(t => t.HasCheckConstraint("ck_print_template_type",
            "print_type IN ('TAM_TINH', 'KET_THUC', 'BEP')"));

        // One active template per print type.
        builder.HasIndex(x => x.PrintType).IsUnique();
    }
}
```

- [ ] **Step 4: Build + commit**

Run: `dotnet build src/Rpom.Infrastructure`
Expected: FAIL — `PrintJob`/`PrintConfig`/`PrintTemplate` are not yet on `IDbContext`/`ApplicationDbContext`. That is expected; the configs compile but the DbContext needs the sets (next task). If it fails ONLY due to missing DbSets, proceed. If it fails for another reason, fix it.

Defer commit to end of Task 4.

---

### Task 4: Register DbSets

**Files:**
- Modify: `src/Rpom.Application/Abstraction/Data/IDbContext.cs:60` (after `DbSet<Printer> Printers`)
- Modify: `src/Rpom.Infrastructure/Database/ApplicationDbContext.cs`

- [ ] **Step 1: Add to IDbContext**

In `IDbContext.cs`, in the `// --- Area D: Operations Config ---` block, immediately after `DbSet<Printer> Printers { get; }`:
```csharp
    DbSet<PrintJob> PrintJobs { get; }
    DbSet<PrintConfig> PrintConfigs { get; }
    DbSet<PrintTemplate> PrintTemplates { get; }
```

- [ ] **Step 2: Add to ApplicationDbContext**

Run: `grep -n "DbSet<Printer> Printers" src/Rpom.Infrastructure/Database/ApplicationDbContext.cs`
Then add the same three `DbSet<...> ... => Set<...>();` (or property) declarations directly after it, matching the existing style in that file.

- [ ] **Step 3: Build whole solution**

Run: `dotnet build`
Expected: PASS

- [ ] **Step 4: Commit**

```bash
git add src/Rpom.Infrastructure/Database/Configurations/Operations/PrintJobConfiguration.cs src/Rpom.Infrastructure/Database/Configurations/Operations/PrintConfigConfiguration.cs src/Rpom.Infrastructure/Database/Configurations/Operations/PrintTemplateConfiguration.cs src/Rpom.Application/Abstraction/Data/IDbContext.cs src/Rpom.Infrastructure/Database/ApplicationDbContext.cs
git commit -m "feat(print): EF configs + register PrintJob/PrintConfig/PrintTemplate DbSets"
```

---

### Task 5: Migration

**Files:**
- Create: migration under `src/Rpom.Infrastructure/Database/Migrations/`

- [ ] **Step 1: Generate migration**

Run:
```bash
dotnet ef migrations add AddPrintJobConfigTemplate --project src/Rpom.Infrastructure --startup-project src/Rpom.Api
```
Expected: creates `*_AddPrintJobConfigTemplate.cs`.

- [ ] **Step 2: Review the migration**

Open the generated `*_AddPrintJobConfigTemplate.cs`. Verify:
- 3 `CreateTable` calls: `print_jobs`, `print_configs`, `print_templates` (snake_case).
- Check constraints present: `ck_print_job_type`, `ck_print_job_status`, `ck_print_job_scope`, `ck_print_config_type`, `ck_print_config_scope`, `ck_print_template_type`.
- Unique filtered indexes on print_configs + unique index on print_templates.print_type.
- No accidental changes to unrelated tables.

- [ ] **Step 3: Smoke-test migrate on a throwaway DB**

Run: `dotnet build`
Expected: PASS (migration compiles).

The full apply is verified by the Testcontainers integration tests in later tasks (they run `MigrateAsync`). No manual DB apply needed here.

- [ ] **Step 4: Commit**

```bash
git add src/Rpom.Infrastructure/Database/Migrations/
git commit -m "feat(print): migration for print_jobs/print_configs/print_templates"
```

---

## Phase 2 — Permissions, Config, Abstraction

### Task 6: Permissions + ConfigCode

**Files:**
- Modify: `src/Rpom.Application/Access/Permissions.cs`
- Modify: `src/Rpom.Application/Configuration/ConfigCodes.cs`

- [ ] **Step 1: Add permissions**

In `Permissions.cs`, add a new block (place after the Cashier read APIs block, around line 74):
```csharp
    // ============ Printing ============
    /// <summary>Cashier triggers a print (tạm tính / kết thúc) + manages print config.</summary>
    public const string PrintTrigger = "print:trigger";
    public const string PrintConfigManage = "print:config_manage";

    /// <summary>ERP manages .repx templates.</summary>
    public const string PrintTemplateManage = "print:template_manage";

    /// <summary>Print Service service-account scope (poll jobs, post status, sync, register).</summary>
    public const string PrintServiceAccess = "print:service_access";
```

- [ ] **Step 2: Add config code**

In `ConfigCodes.cs`, under the `// ============ Printing ============` section (after `KdsPrintCopiesDefault`):
```csharp
    /// <summary>BOOL — true: auto-create KET_THUC print job + close ticket once fully paid; false: cashier must click "In kết thúc".</summary>
    public const string PrintAutoCloseAfterPayment = "print.auto_close_after_payment";
```

- [ ] **Step 3: Seed the config default**

Run: `grep -rn "ConfigCodes\." src/Rpom.Infrastructure --include=*.cs -l`
Find the seeder (e.g. `ConfigValueSeeder.cs`). Add a default row for `PrintAutoCloseAfterPayment` = `"false"` matching the existing seed-entry style in that file.

- [ ] **Step 4: Build + commit**

Run: `dotnet build`
Expected: PASS

```bash
git add src/Rpom.Application/Access/Permissions.cs src/Rpom.Application/Configuration/ConfigCodes.cs src/Rpom.Infrastructure
git commit -m "feat(print): add print permissions + auto_close_after_payment config"
```

---

## Phase 3 — Core enqueue use case + endpoint

### Task 7: EnqueuePrintJob use case (TAM_TINH / KET_THUC)

This is the generic cashier-facing enqueue. It resolves the scope's counter from the open cash drawer, looks up `PrintConfig`, and (for KET_THUC) closes the ticket before enqueuing.

**Files:**
- Create: `src/Rpom.Application/Printing/EnqueuePrintJob/EnqueuePrintJob.cs`
- Test: `tests/Rpom.Application.Tests/Operations/EnqueuePrintJobTests.cs`

> KET_THUC reuses the closing logic. To avoid duplicating CloseTicket, the handler for KET_THUC calls the existing `CloseTicket` flow by sending its command via `ISender`, then enqueues. For this plan, EnqueuePrintJob handles only the enqueue + config resolution; the **manual** "In kết thúc" endpoint sends `CloseTicket.Command` first (via ISender in the endpoint) then `EnqueuePrintJob.Command`. KET_THUC enqueue itself does NOT close. This keeps each use case single-responsibility.

- [ ] **Step 1: Write the failing test**

`tests/Rpom.Application.Tests/Operations/EnqueuePrintJobTests.cs`:
```csharp
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Printing.EnqueuePrintJob;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Operations;

public sealed class EnqueuePrintJobTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private int _counterId;
    private long _ticketId;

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

        var counter = new Counter { Name = "Quầy 1", DisplayOrder = 1, IsActive = true,
            CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
        _ctx.Counters.Add(counter);
        await _ctx.SaveChangesAsync();
        _counterId = counter.Id;

        // Seed a Ticket at the counter — the handler derives CounterId from it.
        // NOTE: Ticket has several NOT NULL FKs (TableId, AreaId, CounterId,
        // CashDrawerSessionId, ShiftId). Seed the minimal graph: Area → Table, Shift,
        // CashDrawerSession, then the Ticket. Inspect Ticket.cs / OpenTicket.cs for the
        // exact required fields. Store the created id into _ticketId.
        _ticketId = await SeedTicketAsync(_counterId);

        _ctx.PrintConfigs.Add(new PrintConfig
        {
            CounterId = _counterId, PrintType = PrintType.TamTinh,
            PrinterName = "EPSON_A", UpdatedAt = DateTime.UtcNow
        });
        await _ctx.SaveChangesAsync();
    }

    /// <summary>Seeds the minimal FK graph for one OPEN ticket at the counter; returns its id.</summary>
    private async Task<long> SeedTicketAsync(int counterId)
    {
        // Implementer: build Area (CounterId), Table (AreaId), Shift, CashDrawerSession,
        // then Ticket { TableId, AreaId, CounterId, CashDrawerSessionId, ShiftId, Code,
        // Status = TicketStatus.Open, OpenedAt, CreatedAt, UpdatedAt, GuestCount }.
        // Save and return ticket.Id.
        throw new NotImplementedException("seed ticket graph");
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    private static IDateTimeProvider Clock()
    {
        var c = Substitute.For<IDateTimeProvider>();
        c.UtcNow.Returns(new DateTime(2026, 6, 30, 10, 0, 0, DateTimeKind.Utc));
        return c;
    }

    [Fact]
    public async Task TamTinh_resolves_printer_from_ticket_counter_and_enqueues_pending()
    {
        var handler = new EnqueuePrintJob.Handler(_ctx, Clock());
        var result = await handler.Handle(
            new EnqueuePrintJob.Command(PrintType.TamTinh, PrintEntityType.Ticket, _ticketId),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var job = await _ctx.PrintJobs.SingleAsync();
        job.PrinterName.Should().Be("EPSON_A");
        job.CounterId.Should().Be(_counterId);
        job.Status.Should().Be(PrintJobStatus.Pending);
        job.PrintType.Should().Be(PrintType.TamTinh);
    }

    [Fact]
    public async Task Missing_config_returns_ConfigMissing()
    {
        // Only TAM_TINH is configured; KET_THUC has no config → ConfigMissing.
        var handler = new EnqueuePrintJob.Handler(_ctx, Clock());
        var result = await handler.Handle(
            new EnqueuePrintJob.Command(PrintType.KetThuc, PrintEntityType.Ticket, _ticketId),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(PrintJobErrors.ConfigMissing);
    }

    [Fact]
    public async Task Unknown_ticket_returns_EntityNotFound()
    {
        var handler = new EnqueuePrintJob.Handler(_ctx, Clock());
        var result = await handler.Handle(
            new EnqueuePrintJob.Command(PrintType.TamTinh, PrintEntityType.Ticket, 999999),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(PrintJobErrors.EntityNotFound);
    }
}
```

> The counter is derived server-side from `Ticket.CounterId` (denormalized on the ticket) — authoritative, not FE-supplied, and needs no cash-drawer lookup. The handler therefore does NOT depend on `ICurrentStaff`. Add a `private long _ticketId;` field to the test class.

- [ ] **Step 2: Run test — verify it fails to compile**

Run: `dotnet test tests/Rpom.Application.Tests --filter EnqueuePrintJobTests`
Expected: FAIL — `EnqueuePrintJob` does not exist.

- [ ] **Step 3: Implement the handler**

`src/Rpom.Application/Printing/EnqueuePrintJob/EnqueuePrintJob.cs`:
```csharp
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Operations;

namespace Rpom.Application.Printing.EnqueuePrintJob;

/// <summary>
///     Cashier-facing enqueue for TAM_TINH / KET_THUC. Derives the counter from the
///     target Ticket (Ticket.CounterId), looks up the PrintConfig printer for the type,
///     and inserts a PENDING PrintJob. Does NOT close the ticket — the "In kết thúc"
///     endpoint runs CloseTicket first, then calls this.
/// </summary>
public static class EnqueuePrintJob
{
    public sealed record Command(string PrintType, string EntityType, long EntityId)
        : ICommand<Response>;

    public sealed record Response(long PrintJobId, string PrinterName);

    internal sealed class Handler(
        IDbContext db,
        IDateTimeProvider clock) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            if (request.PrintType != Domain.Operations.PrintType.TamTinh &&
                request.PrintType != Domain.Operations.PrintType.KetThuc)
            {
                return Result.Failure<Response>(PrintJobErrors.InvalidPrintType);
            }

            // Counter is derived server-side from the ticket itself (Ticket.CounterId is
            // denormalized). TAM_TINH/KET_THUC always target a TICKET, so EntityId == ticketId.
            // Authoritative (not FE-supplied) and needs no cash-drawer lookup.
            int? counterId = await db.Tickets
                .Where(t => t.Id == request.EntityId)
                .Select(t => (int?)t.CounterId)
                .FirstOrDefaultAsync(ct);
            if (counterId is null)
            {
                return Result.Failure<Response>(PrintJobErrors.EntityNotFound);
            }

            string? printerName = await db.PrintConfigs
                .Where(c => c.CounterId == counterId && c.PrintType == request.PrintType)
                .Select(c => c.PrinterName)
                .FirstOrDefaultAsync(ct);
            if (printerName is null)
            {
                return Result.Failure<Response>(PrintJobErrors.ConfigMissing);
            }

            DateTime now = clock.UtcNow;
            var job = new PrintJob
            {
                PrintType = request.PrintType,
                EntityType = request.EntityType,
                EntityId = request.EntityId,
                PrinterName = printerName,
                CounterId = counterId,
                Status = PrintJobStatus.Pending,
                CreatedAt = now
            };
            db.PrintJobs.Add(job);
            await db.SaveChangesAsync(ct);

            return Result.Success(new Response(job.Id, printerName));
        }
    }
}
```

- [ ] **Step 4: Run test — verify pass**

Run: `dotnet test tests/Rpom.Application.Tests --filter EnqueuePrintJobTests`
Expected: PASS (both tests).

- [ ] **Step 5: Commit**

```bash
git add src/Rpom.Application/Printing/EnqueuePrintJob/ tests/Rpom.Application.Tests/Operations/EnqueuePrintJobTests.cs
git commit -m "feat(print): EnqueuePrintJob use case (TAM_TINH/KET_THUC) + tests"
```

---

### Task 8: EnqueuePrintJob endpoint + manual KET_THUC

**Files:**
- Create: `src/Rpom.Api/Endpoints/Cashier/Printing/EnqueuePrintJobEndpoint.cs`

- [ ] **Step 1: Create the endpoint**

`src/Rpom.Api/Endpoints/Cashier/Printing/EnqueuePrintJobEndpoint.cs`:
```csharp
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Cashier.CloseTicket;
using Rpom.Application.Printing.EnqueuePrintJob;
using Rpom.Domain.Common;
using Rpom.Domain.Operations;

namespace Rpom.Api.Endpoints.Cashier.Printing;

/// <summary>
///     Generic cashier print trigger. For KET_THUC it closes the ticket first
///     (CloseTicket), then enqueues the final-bill print job. For TAM_TINH it just
///     enqueues. PrinterName is resolved server-side from PrintConfig.
/// </summary>
internal sealed class EnqueuePrintJobEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/print/jobs",
                async ([FromBody] Request request, ISender sender, CancellationToken ct) =>
                {
                    // KET_THUC: close the ticket before printing the final bill.
                    if (request.PrintType == PrintType.KetThuc &&
                        request.EntityType == PrintEntityType.Ticket)
                    {
                        Result<CloseTicket.Response> close =
                            await sender.Send(new CloseTicket.Command(request.EntityId), ct);
                        if (close.IsFailure)
                        {
                            return close.MatchOk(); // surfaces the failure as problem details
                        }
                    }

                    Result<EnqueuePrintJob.Response> result = await sender.Send(
                        new EnqueuePrintJob.Command(request.PrintType, request.EntityType, request.EntityId), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.PrintTrigger)
            .WithTags("Printing")
            .WithName("EnqueuePrintJob")
            .Produces<ApiResult<EnqueuePrintJob.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Enqueue a print job (TAM_TINH or KET_THUC). KET_THUC closes the ticket first.");
    }

    internal sealed record Request(string PrintType, string EntityType, long EntityId);
}
```

- [ ] **Step 2: Build**

Run: `dotnet build src/Rpom.Api`
Expected: PASS

- [ ] **Step 3: Commit**

```bash
git add src/Rpom.Api/Endpoints/Cashier/Printing/EnqueuePrintJobEndpoint.cs
git commit -m "feat(print): POST /api/print/jobs endpoint (close-then-print for KET_THUC)"
```

---

## Phase 4 — Triggers (BEP on SendOrder, auto KET_THUC on CloseTicket)

### Task 9: IPrintJobEnqueuer abstraction + BEP enqueuer service

A shared internal service so SendOrder and CloseTicket can enqueue without going through ISender (they already run inside a handler/transaction).

**Files:**
- Create: `src/Rpom.Application/Abstraction/Printing/IPrintJobEnqueuer.cs`
- Create: `src/Rpom.Application/Printing/PrintJobEnqueuer.cs`
- Test: `tests/Rpom.Application.Tests/Operations/KitchenPrintEnqueueTests.cs`

- [ ] **Step 1: Write the failing test**

`tests/Rpom.Application.Tests/Operations/KitchenPrintEnqueueTests.cs`:
```csharp
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Printing;
using Rpom.Domain.Menu;
using Rpom.Domain.Operations;
using Rpom.Domain.Sales;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Operations;

/// <summary>
///     BEP routing: regular kitchen item → 1 job to its station; set-menu container
///     (no station) → 1 job per detail whose Item has a station; non-kitchen detail
///     skipped.
/// </summary>
public sealed class KitchenPrintEnqueueTests : IAsyncLifetime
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

    private static IDateTimeProvider Clock()
    {
        var c = Substitute.For<IDateTimeProvider>();
        c.UtcNow.Returns(new DateTime(2026, 6, 30, 10, 0, 0, DateTimeKind.Utc));
        return c;
    }

    [Fact]
    public async Task Regular_item_enqueues_one_job_to_its_station()
    {
        // Arrange: 1 kitchen station + config printer; 1 OrderItem with that station.
        var station = new KitchenStation { Code = "BN", Name = "Bếp Nóng", IsActive = true,
            CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
        _ctx.KitchenStations.Add(station);
        await _ctx.SaveChangesAsync();
        _ctx.PrintConfigs.Add(new PrintConfig { KitchenStationId = station.Id,
            PrintType = PrintType.Bep, PrinterName = "EPSON_BN", UpdatedAt = DateTime.UtcNow });
        var oi = new OrderItem { /* minimal required fields */ KitchenStationId = station.Id };
        // NOTE: fill OrderItem required fields (OrderId, TicketId, ItemId, ItemCode, ItemName,
        // UomId, UomCode, UomName, Status, SentAt, CreatedAt, UpdatedAt) — see OrderItem.cs.
        _ctx.OrderItems.Add(oi);
        await _ctx.SaveChangesAsync();

        var sut = new PrintJobEnqueuer(_ctx, Clock());

        // Act
        await sut.EnqueueKitchenJobsAsync(new[] { oi.Id }, CancellationToken.None);
        await _ctx.SaveChangesAsync();

        // Assert
        var jobs = await _ctx.PrintJobs.ToListAsync();
        jobs.Should().HaveCount(1);
        jobs[0].PrintType.Should().Be(PrintType.Bep);
        jobs[0].EntityType.Should().Be(PrintEntityType.OrderItem);
        jobs[0].EntityId.Should().Be(oi.Id);
        jobs[0].KitchenStationId.Should().Be(station.Id);
        jobs[0].PrinterName.Should().Be("EPSON_BN");
    }
}
```

> This test intentionally seeds the minimum. When implementing, inspect `OrderItem.cs`, `OrderItemDetail.cs`, `Item.cs` for required (non-null) fields and fill them. Add a second `[Fact]` for the set-menu case: OrderItem with `KitchenStationId = null` + 2 `OrderItemDetail`s whose `Item.KitchenStationId` is set (one) and null (one) → expect exactly 1 job with `EntityType = ORDER_ITEM_DETAIL`.

- [ ] **Step 2: Run — verify fail**

Run: `dotnet test tests/Rpom.Application.Tests --filter KitchenPrintEnqueueTests`
Expected: FAIL — `PrintJobEnqueuer` does not exist.

- [ ] **Step 3: Implement the abstraction**

`src/Rpom.Application/Abstraction/Printing/IPrintJobEnqueuer.cs`:
```csharp
namespace Rpom.Application.Abstraction.Printing;

/// <summary>
///     Shared enqueue logic used by in-handler triggers (SendOrder, CloseTicket).
///     Adds PrintJob rows to the DbContext but does NOT call SaveChanges — the
///     calling handler owns the transaction and persists.
/// </summary>
public interface IPrintJobEnqueuer
{
    /// <summary>
    ///     Enqueue BEP jobs for the given sent OrderItem ids. Regular kitchen items →
    ///     1 job per item to its station. Set-menu containers (no station) → 1 job
    ///     per OrderItemDetail whose Item has a station. Items/details with no station
    ///     are skipped. Missing PrintConfig for a station → that job is skipped
    ///     (kitchen printing is best-effort; cashier print enforces config).
    /// </summary>
    Task EnqueueKitchenJobsAsync(IReadOnlyCollection<long> orderItemIds, CancellationToken ct);

    /// <summary>
    ///     Enqueue a single KET_THUC job for a ticket at the given counter, if a
    ///     PrintConfig exists. Used by CloseTicket auto-close. No-op when no config.
    /// </summary>
    Task EnqueueFinalBillAsync(long ticketId, int counterId, CancellationToken ct);
}
```

- [ ] **Step 4: Implement the service**

`src/Rpom.Application/Printing/PrintJobEnqueuer.cs`:
```csharp
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Printing;
using Rpom.Domain.Operations;
using Rpom.Domain.Sales;

namespace Rpom.Application.Printing;

internal sealed class PrintJobEnqueuer(IDbContext db, IDateTimeProvider clock) : IPrintJobEnqueuer
{
    public async Task EnqueueKitchenJobsAsync(IReadOnlyCollection<long> orderItemIds, CancellationToken ct)
    {
        if (orderItemIds.Count == 0) return;
        DateTime now = clock.UtcNow;

        var items = await db.OrderItems
            .Where(oi => orderItemIds.Contains(oi.Id))
            .Select(oi => new { oi.Id, oi.KitchenStationId })
            .ToListAsync(ct);

        // Printer per station (BEP).
        var configs = await db.PrintConfigs
            .Where(c => c.PrintType == PrintType.Bep && c.KitchenStationId != null)
            .Select(c => new { c.KitchenStationId, c.PrinterName })
            .ToListAsync(ct);
        var printerByStation = configs
            .GroupBy(c => c.KitchenStationId!.Value)
            .ToDictionary(g => g.Key, g => g.First().PrinterName);

        // Regular items (have a station).
        foreach (var oi in items.Where(i => i.KitchenStationId != null))
        {
            if (!printerByStation.TryGetValue(oi.KitchenStationId!.Value, out string? printer)) continue;
            db.PrintJobs.Add(new PrintJob
            {
                PrintType = PrintType.Bep,
                EntityType = PrintEntityType.OrderItem,
                EntityId = oi.Id,
                PrinterName = printer,
                KitchenStationId = oi.KitchenStationId,
                Status = PrintJobStatus.Pending,
                CreatedAt = now
            });
        }

        // Set-menu containers (no station) → route by each detail's Item station.
        var containerIds = items.Where(i => i.KitchenStationId == null).Select(i => i.Id).ToList();
        if (containerIds.Count > 0)
        {
            var details = await db.OrderItemDetails
                .Where(d => containerIds.Contains(d.OrderItemId))
                .Join(db.Items, d => d.ItemId, it => it.Id,
                    (d, it) => new { d.Id, it.KitchenStationId })
                .Where(x => x.KitchenStationId != null)
                .ToListAsync(ct);

            foreach (var d in details)
            {
                if (!printerByStation.TryGetValue(d.KitchenStationId!.Value, out string? printer)) continue;
                db.PrintJobs.Add(new PrintJob
                {
                    PrintType = PrintType.Bep,
                    EntityType = PrintEntityType.OrderItemDetail,
                    EntityId = d.Id,
                    PrinterName = printer,
                    KitchenStationId = d.KitchenStationId,
                    Status = PrintJobStatus.Pending,
                    CreatedAt = now
                });
            }
        }
    }

    public async Task EnqueueFinalBillAsync(long ticketId, int counterId, CancellationToken ct)
    {
        DateTime now = clock.UtcNow;
        string? printer = await db.PrintConfigs
            .Where(c => c.CounterId == counterId && c.PrintType == PrintType.KetThuc)
            .Select(c => c.PrinterName)
            .FirstOrDefaultAsync(ct);
        if (printer is null) return; // no config → skip auto print

        db.PrintJobs.Add(new PrintJob
        {
            PrintType = PrintType.KetThuc,
            EntityType = PrintEntityType.Ticket,
            EntityId = ticketId,
            PrinterName = printer,
            CounterId = counterId,
            Status = PrintJobStatus.Pending,
            CreatedAt = now
        });
    }
}
```

- [ ] **Step 5: Register the service in DI**

Run: `grep -rn "ITicketRecomputeService\|AddScoped\|AddTransient" src/Rpom.Application/DependencyInjection.cs src/Rpom.Infrastructure/DependencyInjection.cs 2>/dev/null | head`
Find where application/infra services are registered (e.g. `ITicketRecomputeService → TicketRecomputeService`). Register `IPrintJobEnqueuer → PrintJobEnqueuer` in the same place, same lifetime (Scoped).

- [ ] **Step 6: Run — verify pass**

Run: `dotnet test tests/Rpom.Application.Tests --filter KitchenPrintEnqueueTests`
Expected: PASS

- [ ] **Step 7: Commit**

```bash
git add src/Rpom.Application/Abstraction/Printing/ src/Rpom.Application/Printing/PrintJobEnqueuer.cs tests/Rpom.Application.Tests/Operations/KitchenPrintEnqueueTests.cs src/Rpom.Application/DependencyInjection.cs src/Rpom.Infrastructure/DependencyInjection.cs
git commit -m "feat(print): PrintJobEnqueuer (BEP routing + final bill) + DI + tests"
```

---

### Task 10: Wire BEP enqueue into SendOrder

**Files:**
- Modify: `src/Rpom.Application/Cashier/SendOrder/SendOrder.cs`

- [ ] **Step 1: Inject IPrintJobEnqueuer + enqueue after recompute**

In `SendOrder.cs`:
1. Add `using Rpom.Application.Abstraction.Printing;`
2. Add `IPrintJobEnqueuer printEnqueuer` to the `Handler` primary constructor parameter list (after `IVersionService versionService`).
3. After the order items are created and `await db.SaveChangesAsync(ct);` at line ~243 (the save that persists OrderItems with their generated Ids) and BEFORE/AFTER recompute — collect the created OrderItem ids and enqueue. Insert right after the audit save (line ~243), before recompute:

```csharp
            // Enqueue kitchen print jobs for the items just sent (BEP).
            var sentOrderItemIds = await db.OrderItems
                .Where(oi => oi.OrderId == order.Id)
                .Select(oi => oi.Id)
                .ToListAsync(ct);
            await printEnqueuer.EnqueueKitchenJobsAsync(sentOrderItemIds, ct);
            await db.SaveChangesAsync(ct);
```

> Place this AFTER the loop that adds OrderItems and their `SaveChangesAsync`, so the ids exist. Only items of THIS order are queried. Refund lines (negative qty) still get printed — acceptable per the kitchen flow.

- [ ] **Step 2: Update existing SendOrder tests' handler construction**

Run: `grep -rn "new SendOrder.Handler(" tests/`
Every call site must now pass an `IPrintJobEnqueuer`. For unit tests that don't care, pass `Substitute.For<IPrintJobEnqueuer>()`. For the `OrderingLoopTests` integration test, pass a real `new PrintJobEnqueuer(_ctx, Clock())`. Update all call sites.

- [ ] **Step 3: Build + run SendOrder-related tests**

Run: `dotnet test tests/Rpom.Application.Tests --filter OrderingLoop`
Expected: PASS (existing behavior intact; with no PrintConfig seeded, zero jobs created — that's fine).

- [ ] **Step 4: Commit**

```bash
git add src/Rpom.Application/Cashier/SendOrder/SendOrder.cs tests/
git commit -m "feat(print): enqueue BEP kitchen jobs on SendOrder"
```

---

### Task 11: Wire auto KET_THUC into CloseTicket

**Files:**
- Modify: `src/Rpom.Application/Cashier/CloseTicket/CloseTicket.cs`

- [ ] **Step 1: Inject IPrintJobEnqueuer + IConfig reader**

Find how config values are read at runtime. Run: `grep -rn "IConfigValue\|IConfigReader\|ConfigValues\|IRoundingConfig" src/Rpom.Application/Abstraction --include=*.cs | head`. Use the existing config-reading abstraction (e.g. an `IConfigReader.GetBool(ConfigCodes.X)`); if none exists, read `db.ConfigValues` directly by code.

In `CloseTicket.Handler`:
1. Add `using Rpom.Application.Abstraction.Printing;` and `using Rpom.Application.Configuration;`.
2. Add `IPrintJobEnqueuer printEnqueuer` (and the config reader if it's a separate service) to the constructor.
3. After `await db.SaveChangesAsync(ct);` at line 194 (the main close save) and before the version bumps, add:

```csharp
            // Auto-print final bill if configured.
            bool autoClose = await db.ConfigValues
                .Where(c => c.Code == ConfigCodes.PrintAutoCloseAfterPayment)
                .Select(c => c.Value)
                .FirstOrDefaultAsync(ct) == "true";
            if (autoClose)
            {
                await printEnqueuer.EnqueueFinalBillAsync(ticket.Id, ticket.CounterId, ct);
                await db.SaveChangesAsync(ct);
            }
```

> Verify the actual property names on `ConfigValue` (run `grep -n "" src/Rpom.Domain/Configuration/ConfigValue.cs`). Adjust `c.Code`/`c.Value` to match.

- [ ] **Step 2: Update CloseTicket test call sites**

Run: `grep -rn "new CloseTicket.Handler(" tests/`
Add `IPrintJobEnqueuer` (real `PrintJobEnqueuer` for integration tests, substitute for unit). Update all call sites.

- [ ] **Step 3: Build + test**

Run: `dotnet test tests/Rpom.Application.Tests --filter CloseTicket`
Expected: PASS. (If there is no dedicated CloseTicket test, run the broader cashier suite.)

- [ ] **Step 4: Commit**

```bash
git add src/Rpom.Application/Cashier/CloseTicket/CloseTicket.cs tests/
git commit -m "feat(print): auto-enqueue KET_THUC on CloseTicket when configured"
```

---

## Phase 5 — Print Service contract endpoints

### Task 12: GetPrintJobs (poll) query + endpoint

**Files:**
- Create: `src/Rpom.Application/Printing/GetPrintJobs/GetPrintJobs.cs`
- Create: `src/Rpom.Api/Endpoints/System/Printing/GetPrintJobsEndpoint.cs`
- Test: `tests/Rpom.Application.Tests/Operations/GetPrintJobsTests.cs`

- [ ] **Step 1: Write the failing test**

`tests/Rpom.Application.Tests/Operations/GetPrintJobsTests.cs`:
```csharp
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Rpom.Application.Printing.GetPrintJobs;
using Rpom.Domain.Operations;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Operations;

public sealed class GetPrintJobsTests : IAsyncLifetime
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

        // counter 5 with 2 pending + 1 printed; kitchen 9 with 1 pending
        _ctx.PrintJobs.AddRange(
            Job(PrintType.TamTinh, 5, null, PrintJobStatus.Pending, "EPSON_A", 1),
            Job(PrintType.KetThuc, 5, null, PrintJobStatus.Pending, "EPSON_A", 2),
            Job(PrintType.TamTinh, 5, null, PrintJobStatus.Printed, "EPSON_A", 3),
            Job(PrintType.Bep, null, 9, PrintJobStatus.Pending, "EPSON_B", 4));
        await _ctx.SaveChangesAsync();
    }

    private static PrintJob Job(string type, int? counter, int? kitchen, string status, string printer, int order)
        => new()
        {
            PrintType = type, EntityType = PrintEntityType.Ticket, EntityId = 100 + order,
            PrinterName = printer, CounterId = counter, KitchenStationId = kitchen,
            Status = status, CreatedAt = new DateTime(2026, 6, 30, 10, 0, order, DateTimeKind.Utc)
        };

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    [Fact]
    public async Task Counter_scope_returns_only_its_pending_jobs_oldest_first()
    {
        var handler = new GetPrintJobs.Handler(_ctx);
        var result = await handler.Handle(
            new GetPrintJobs.Query(CounterId: 5, KitchenStationId: null, Take: 20),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Jobs.Should().HaveCount(2);
        result.Value.Jobs[0].EntityId.Should().Be(101); // oldest first
    }

    [Fact]
    public async Task Kitchen_scope_returns_only_its_pending_jobs()
    {
        var handler = new GetPrintJobs.Handler(_ctx);
        var result = await handler.Handle(
            new GetPrintJobs.Query(CounterId: null, KitchenStationId: 9, Take: 20),
            CancellationToken.None);

        result.Value.Jobs.Should().ContainSingle();
        result.Value.Jobs[0].PrintType.Should().Be(PrintType.Bep);
    }
}
```

- [ ] **Step 2: Run — verify fail**

Run: `dotnet test tests/Rpom.Application.Tests --filter GetPrintJobsTests`
Expected: FAIL — type missing.

- [ ] **Step 3: Implement query**

`src/Rpom.Application/Printing/GetPrintJobs/GetPrintJobs.cs`:
```csharp
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Operations;

namespace Rpom.Application.Printing.GetPrintJobs;

/// <summary>Print Service poll: pending jobs for a scope, oldest first.</summary>
public static class GetPrintJobs
{
    public sealed record Query(int? CounterId, int? KitchenStationId, int Take) : IQuery<Response>;

    public sealed record Response(IReadOnlyList<Job> Jobs);

    public sealed record Job(
        long PrintJobId,
        string PrintType,
        string EntityType,
        long EntityId,
        string PrinterName,
        DateTime CreatedAt);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            int take = request.Take is > 0 and <= 100 ? request.Take : 20;

            IQueryable<PrintJob> q = db.PrintJobs
                .AsNoTracking()
                .Where(j => j.Status == PrintJobStatus.Pending);

            q = request.KitchenStationId is not null
                ? q.Where(j => j.KitchenStationId == request.KitchenStationId)
                : q.Where(j => j.CounterId == request.CounterId);

            var jobs = await q
                .OrderBy(j => j.CreatedAt).ThenBy(j => j.Id)
                .Take(take)
                .Select(j => new Job(j.Id, j.PrintType, j.EntityType, j.EntityId, j.PrinterName, j.CreatedAt))
                .ToListAsync(ct);

            return Result.Success(new Response(jobs));
        }
    }
}
```

- [ ] **Step 4: Run — verify pass**

Run: `dotnet test tests/Rpom.Application.Tests --filter GetPrintJobsTests`
Expected: PASS

- [ ] **Step 5: Create endpoint**

`src/Rpom.Api/Endpoints/System/Printing/GetPrintJobsEndpoint.cs`:
```csharp
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Printing.GetPrintJobs;

namespace Rpom.Api.Endpoints.System.Printing;

internal sealed class GetPrintJobsEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/print/jobs",
                async ([FromQuery] int? counterId, [FromQuery] int? kitchenStationId,
                       [FromQuery] int? take, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(
                        new GetPrintJobs.Query(counterId, kitchenStationId, take ?? 20), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.PrintServiceAccess)
            .WithTags("Printing")
            .WithName("GetPrintJobs")
            .Produces<ApiResult<GetPrintJobs.Response>>(StatusCodes.Status200OK)
            .WithSummary("Print Service poll: pending jobs for a counter or kitchen-station scope.");
    }
}
```

- [ ] **Step 6: Build + commit**

Run: `dotnet build src/Rpom.Api`
Expected: PASS

```bash
git add src/Rpom.Application/Printing/GetPrintJobs/ src/Rpom.Api/Endpoints/System/Printing/GetPrintJobsEndpoint.cs tests/Rpom.Application.Tests/Operations/GetPrintJobsTests.cs
git commit -m "feat(print): GET /api/print/jobs poll query + endpoint + tests"
```

---

### Task 13: UpdatePrintJobStatus command + endpoint

**Files:**
- Create: `src/Rpom.Application/Printing/UpdatePrintJobStatus/UpdatePrintJobStatus.cs`
- Create: `src/Rpom.Api/Endpoints/System/Printing/UpdatePrintJobStatusEndpoint.cs`
- Test: `tests/Rpom.Application.Tests/Operations/UpdatePrintJobStatusTests.cs`

- [ ] **Step 1: Write the failing test**

`tests/Rpom.Application.Tests/Operations/UpdatePrintJobStatusTests.cs`:
```csharp
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Printing.UpdatePrintJobStatus;
using Rpom.Domain.Operations;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Operations;

public sealed class UpdatePrintJobStatusTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private long _jobId;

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

        var job = new PrintJob { PrintType = PrintType.TamTinh, EntityType = PrintEntityType.Ticket,
            EntityId = 1, PrinterName = "EPSON_A", CounterId = 1, Status = PrintJobStatus.Pending,
            CreatedAt = DateTime.UtcNow };
        _ctx.PrintJobs.Add(job);
        await _ctx.SaveChangesAsync();
        _jobId = job.Id;
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    private static IDateTimeProvider Clock()
    {
        var c = Substitute.For<IDateTimeProvider>();
        c.UtcNow.Returns(new DateTime(2026, 6, 30, 11, 0, 0, DateTimeKind.Utc));
        return c;
    }

    [Fact]
    public async Task Printed_sets_status_and_printedAt()
    {
        var handler = new UpdatePrintJobStatus.Handler(_ctx, Clock());
        var r = await handler.Handle(
            new UpdatePrintJobStatus.Command(_jobId, PrintJobStatus.Printed, null), CancellationToken.None);

        r.IsSuccess.Should().BeTrue();
        var job = await _ctx.PrintJobs.SingleAsync();
        job.Status.Should().Be(PrintJobStatus.Printed);
        job.PrintedAt.Should().Be(new DateTime(2026, 6, 30, 11, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public async Task Failed_records_error_message()
    {
        var handler = new UpdatePrintJobStatus.Handler(_ctx, Clock());
        var r = await handler.Handle(
            new UpdatePrintJobStatus.Command(_jobId, PrintJobStatus.Failed, "Hết giấy"), CancellationToken.None);

        r.IsSuccess.Should().BeTrue();
        var job = await _ctx.PrintJobs.SingleAsync();
        job.Status.Should().Be(PrintJobStatus.Failed);
        job.ErrorMessage.Should().Be("Hết giấy");
    }

    [Fact]
    public async Task Invalid_status_rejected()
    {
        var handler = new UpdatePrintJobStatus.Handler(_ctx, Clock());
        var r = await handler.Handle(
            new UpdatePrintJobStatus.Command(_jobId, "WHATEVER", null), CancellationToken.None);

        r.IsFailure.Should().BeTrue();
        r.Error.Should().Be(PrintJobErrors.InvalidStatus);
    }
}
```

- [ ] **Step 2: Run — verify fail**

Run: `dotnet test tests/Rpom.Application.Tests --filter UpdatePrintJobStatusTests`
Expected: FAIL.

- [ ] **Step 3: Implement**

`src/Rpom.Application/Printing/UpdatePrintJobStatus/UpdatePrintJobStatus.cs`:
```csharp
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Operations;

namespace Rpom.Application.Printing.UpdatePrintJobStatus;

/// <summary>Print Service reports the outcome of a job: PRINTED or FAILED.</summary>
public static class UpdatePrintJobStatus
{
    public sealed record Command(long PrintJobId, string Status, string? ErrorMessage) : ICommand;

    internal sealed class Handler(IDbContext db, IDateTimeProvider clock) : ICommandHandler<Command>
    {
        public async Task<Result> Handle(Command request, CancellationToken ct)
        {
            if (request.Status != PrintJobStatus.Printed && request.Status != PrintJobStatus.Failed)
            {
                return Result.Failure(PrintJobErrors.InvalidStatus);
            }

            PrintJob? job = await db.PrintJobs.FirstOrDefaultAsync(j => j.Id == request.PrintJobId, ct);
            if (job is null)
            {
                return Result.Failure(PrintJobErrors.NotFound);
            }

            job.Status = request.Status;
            if (request.Status == PrintJobStatus.Printed)
            {
                job.PrintedAt = clock.UtcNow;
                job.ErrorMessage = null;
            }
            else
            {
                job.ErrorMessage = request.ErrorMessage;
            }

            await db.SaveChangesAsync(ct);
            return Result.Success();
        }
    }
}
```

> Verify the non-generic `ICommand` + `ICommandHandler<Command>` (no response) pattern exists. Run `grep -rn "interface ICommand\b\|ICommandHandler<TCommand>" src/Rpom.Application/Abstraction/Messaging/`. If only the generic `ICommand<T>` exists, return a trivial `Response(bool Ok)` instead.

- [ ] **Step 4: Run — verify pass**

Run: `dotnet test tests/Rpom.Application.Tests --filter UpdatePrintJobStatusTests`
Expected: PASS

- [ ] **Step 5: Create endpoint**

`src/Rpom.Api/Endpoints/System/Printing/UpdatePrintJobStatusEndpoint.cs`:
```csharp
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Printing.UpdatePrintJobStatus;

namespace Rpom.Api.Endpoints.System.Printing;

internal sealed class UpdatePrintJobStatusEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/print/jobs/{id:long}/status",
                async (long id, [FromBody] Request request, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(
                        new UpdatePrintJobStatus.Command(id, request.Status, request.ErrorMessage), ct);
                    return result.MatchNoContent();
                })
            .RequireAuthorization(Permissions.PrintServiceAccess)
            .WithTags("Printing")
            .WithName("UpdatePrintJobStatus")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Print Service reports job outcome (PRINTED | FAILED).");
    }

    internal sealed record Request(string Status, string? ErrorMessage);
}
```

> If the command returns a `Response` instead of non-generic Result, use `.MatchOk()` and adjust the `Produces` accordingly.

- [ ] **Step 6: Build + commit**

Run: `dotnet build src/Rpom.Api`
Expected: PASS

```bash
git add src/Rpom.Application/Printing/UpdatePrintJobStatus/ src/Rpom.Api/Endpoints/System/Printing/UpdatePrintJobStatusEndpoint.cs tests/Rpom.Application.Tests/Operations/UpdatePrintJobStatusTests.cs
git commit -m "feat(print): POST /api/print/jobs/{id}/status + tests"
```

---

### Task 14: GetPrintData query + endpoint (3 schemas)

**Files:**
- Create: `src/Rpom.Application/Printing/GetPrintData/GetPrintData.cs`
- Create: `src/Rpom.Api/Endpoints/System/Printing/GetPrintDataEndpoint.cs`
- Test: `tests/Rpom.Application.Tests/Operations/GetPrintDataTests.cs`

This is the richest use case. It returns one of three payload shapes by `printType`. To keep one Response with all branches optional is fine here (it's a read projection, not a mutation), but follow the spec's shapes: a `Shop` block always; `Order`+`Item` for BEP; `Ticket`+`Items` for TAM_TINH; `Ticket`+`Items`+`Payments` for KET_THUC.

- [ ] **Step 1: Write the failing test (TAM_TINH happy path)**

`tests/Rpom.Application.Tests/Operations/GetPrintDataTests.cs`:
```csharp
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Rpom.Application.Printing.GetPrintData;
using Rpom.Domain.Operations;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Operations;

public sealed class GetPrintDataTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private long _ticketId;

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

        // Seed a closed/open ticket with TicketItemSum rows + restaurant config.
        // Fill required fields per Ticket.cs / TicketItemSum.cs / ConfigValue.cs.
        // Set _ticketId after SaveChanges.
        // (Implementer: build minimal but valid graph — counter, area, table, ticket, 1 item sum.)
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    [Fact]
    public async Task TamTinh_returns_ticket_header_and_item_lines()
    {
        var handler = new GetPrintData.Handler(_ctx);
        var result = await handler.Handle(
            new GetPrintData.Query(PrintType.TamTinh, PrintEntityType.Ticket, _ticketId),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Ticket.Should().NotBeNull();
        result.Value.Ticket!.Code.Should().NotBeNullOrEmpty();
        result.Value.Items.Should().NotBeEmpty();
        result.Value.Shop.Should().NotBeNull();
    }

    [Fact]
    public async Task Missing_ticket_returns_EntityNotFound()
    {
        var handler = new GetPrintData.Handler(_ctx);
        var result = await handler.Handle(
            new GetPrintData.Query(PrintType.TamTinh, PrintEntityType.Ticket, 999999),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(PrintJobErrors.EntityNotFound);
    }
}
```

> The implementer must seed a complete valid object graph. Inspect `Ticket.cs`, `TicketItemSum.cs`, `ConfigValue.cs`, `Counter/Area/Table` for required fields. Add BEP + KET_THUC `[Fact]`s once the happy path compiles.

- [ ] **Step 2: Run — verify fail**

Run: `dotnet test tests/Rpom.Application.Tests --filter GetPrintDataTests`
Expected: FAIL.

- [ ] **Step 3: Implement the query**

`src/Rpom.Application/Printing/GetPrintData/GetPrintData.cs`:
```csharp
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Configuration;
using Rpom.Domain.Common;
using Rpom.Domain.Operations;
using Rpom.Domain.Sales;

namespace Rpom.Application.Printing.GetPrintData;

/// <summary>
///     Returns the bind payload for a print job. Shape depends on PrintType:
///     BEP → Shop + Order + Item; TAM_TINH → Shop + Ticket + Items;
///     KET_THUC → Shop + Ticket + Items + Payments.
/// </summary>
public static class GetPrintData
{
    public sealed record Query(string PrintType, string EntityType, long EntityId) : IQuery<Response>;

    public sealed record Response(
        Shop Shop,
        string Label,
        OrderInfo? Order,
        ItemLine? Item,
        TicketInfo? Ticket,
        IReadOnlyList<TicketItemLine> Items,
        IReadOnlyList<PaymentLine> Payments);

    public sealed record Shop(string Name, string? Address, string? Phone, string? TaxCode);

    public sealed record OrderInfo(short OrderNumber, DateTime? SentAt, string TicketCode,
        string TableCode, string AreaName);

    public sealed record ItemLine(string? SetMenuName, string ItemName, decimal Quantity,
        string? UomCode, string? Notes);

    public sealed record TicketInfo(string Code, string TableCode, string AreaName, short GuestCount,
        DateTime? OpenedAt, string? WaiterName, decimal Subtotal, decimal DiscountAmount,
        decimal ServiceChargeAmount, decimal VatAmount, decimal TotalAmount,
        decimal RoundingAdjustment, decimal PaidAmount, decimal ChangeAmount);

    public sealed record TicketItemLine(string ItemName, decimal Quantity, string UomCode,
        decimal UnitPrice, decimal TotalAmount);

    public sealed record PaymentLine(string MethodName, decimal Amount);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            Shop shop = await LoadShopAsync(ct);

            return request.PrintType switch
            {
                Domain.Operations.PrintType.Bep => await BuildKitchenAsync(request, shop, ct),
                Domain.Operations.PrintType.TamTinh => await BuildBillAsync(request, shop, "TẠM TÍNH", ct),
                Domain.Operations.PrintType.KetThuc => await BuildBillAsync(request, shop, "HÓA ĐƠN THANH TOÁN", ct),
                _ => Result.Failure<Response>(PrintJobErrors.InvalidPrintType)
            };
        }

        private async Task<Shop> LoadShopAsync(CancellationToken ct)
        {
            var configs = await db.ConfigValues
                .Where(c => c.Code == ConfigCodes.RestaurantName
                            || c.Code == ConfigCodes.RestaurantAddress
                            || c.Code == ConfigCodes.RestaurantPhone
                            || c.Code == ConfigCodes.RestaurantTaxCode)
                .ToDictionaryAsync(c => c.Code, c => c.Value, ct);
            return new Shop(
                configs.GetValueOrDefault(ConfigCodes.RestaurantName) ?? "",
                configs.GetValueOrDefault(ConfigCodes.RestaurantAddress),
                configs.GetValueOrDefault(ConfigCodes.RestaurantPhone),
                configs.GetValueOrDefault(ConfigCodes.RestaurantTaxCode));
        }

        private async Task<Result<Response>> BuildKitchenAsync(Query request, Shop shop, CancellationToken ct)
        {
            if (request.EntityType == PrintEntityType.OrderItem)
            {
                var row = await db.OrderItems
                    .Where(oi => oi.Id == request.EntityId)
                    .Select(oi => new
                    {
                        oi.ItemName, oi.Quantity, oi.UomCode, oi.Notes,
                        OrderNumber = oi.Order.OrderNumber, oi.Order.SentAt,
                        TicketCode = oi.Ticket.Code, TableCode = oi.Ticket.Table.Code,
                        AreaName = oi.Ticket.Area.Name
                    })
                    .FirstOrDefaultAsync(ct);
                if (row is null) return Result.Failure<Response>(PrintJobErrors.EntityNotFound);

                return Result.Success(new Response(shop, "BẾP",
                    new OrderInfo(row.OrderNumber, row.SentAt, row.TicketCode, row.TableCode, row.AreaName),
                    new ItemLine(null, row.ItemName, row.Quantity, row.UomCode, row.Notes),
                    null, [], []));
            }

            // ORDER_ITEM_DETAIL (set-menu component)
            var d = await db.OrderItemDetails
                .Where(x => x.Id == request.EntityId)
                .Select(x => new
                {
                    SetMenuName = x.OrderItem.ItemName, x.ItemName, x.Quantity, x.Notes,
                    OrderNumber = x.OrderItem.Order.OrderNumber, x.OrderItem.Order.SentAt,
                    TicketCode = x.OrderItem.Ticket.Code, TableCode = x.OrderItem.Ticket.Table.Code,
                    AreaName = x.OrderItem.Ticket.Area.Name
                })
                .FirstOrDefaultAsync(ct);
            if (d is null) return Result.Failure<Response>(PrintJobErrors.EntityNotFound);

            return Result.Success(new Response(shop, "BẾP",
                new OrderInfo(d.OrderNumber, d.SentAt, d.TicketCode, d.TableCode, d.AreaName),
                new ItemLine(d.SetMenuName, d.ItemName, d.Quantity, null, d.Notes),
                null, [], []));
        }

        private async Task<Result<Response>> BuildBillAsync(Query request, Shop shop, string label, CancellationToken ct)
        {
            var t = await db.Tickets
                .Where(x => x.Id == request.EntityId)
                .Select(x => new
                {
                    x.Code, TableCode = x.Table.Code, AreaName = x.Area.Name, x.GuestCount,
                    x.OpenedAt, WaiterName = x.WaiterStaff != null ? x.WaiterStaff.FullName : null,
                    x.Subtotal, x.DiscountAmount, x.ServiceChargeAmount, x.VatAmount, x.TotalAmount,
                    x.RoundingAdjustment, x.PaidAmount, x.ChangeAmount
                })
                .FirstOrDefaultAsync(ct);
            if (t is null) return Result.Failure<Response>(PrintJobErrors.EntityNotFound);

            var items = await db.TicketItemSums
                .Where(s => s.TicketId == request.EntityId)
                .OrderBy(s => s.DisplayOrder)
                .Select(s => new TicketItemLine(s.ItemName, s.TotalQuantity, s.UomCode,
                    s.UnitPrice, s.TotalAmount))
                .ToListAsync(ct);

            var payments = request.PrintType == Domain.Operations.PrintType.KetThuc
                ? await db.TicketPaymentDetails
                    .Where(p => p.TicketId == request.EntityId && p.Status == TicketPaymentStatus.Success)
                    .Select(p => new PaymentLine(p.PaymentMethod.Name, p.Amount))
                    .ToListAsync(ct)
                : [];

            return Result.Success(new Response(shop, label, null, null,
                new TicketInfo(t.Code, t.TableCode, t.AreaName, t.GuestCount, t.OpenedAt, t.WaiterName,
                    t.Subtotal, t.DiscountAmount, t.ServiceChargeAmount, t.VatAmount, t.TotalAmount,
                    t.RoundingAdjustment, t.PaidAmount, t.ChangeAmount),
                items, payments));
        }
    }
}
```

> Verify field/nav names against the real entities: `TicketPaymentDetail` payment-method nav + `Amount` + `Status` (run `grep -n "" src/Rpom.Domain/Sales/TicketPaymentDetail.cs`), `TicketPaymentStatus.Success` constant, and that `Ticket.WaiterStaff` nav exists. Adjust as needed.

- [ ] **Step 4: Run — verify pass**

Run: `dotnet test tests/Rpom.Application.Tests --filter GetPrintDataTests`
Expected: PASS

- [ ] **Step 5: Create endpoint**

`src/Rpom.Api/Endpoints/System/Printing/GetPrintDataEndpoint.cs`:
```csharp
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Printing.GetPrintData;

namespace Rpom.Api.Endpoints.System.Printing;

internal sealed class GetPrintDataEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/print/data",
                async ([FromQuery] string type, [FromQuery] string entityType,
                       [FromQuery] long entityId, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new GetPrintData.Query(type, entityType, entityId), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.PrintServiceAccess)
            .WithTags("Printing")
            .WithName("GetPrintData")
            .Produces<ApiResult<GetPrintData.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Bind payload for a print job (shape varies by print type).");
    }
}
```

- [ ] **Step 6: Build + commit**

Run: `dotnet build src/Rpom.Api`
Expected: PASS

```bash
git add src/Rpom.Application/Printing/GetPrintData/ src/Rpom.Api/Endpoints/System/Printing/GetPrintDataEndpoint.cs tests/Rpom.Application.Tests/Operations/GetPrintDataTests.cs
git commit -m "feat(print): GET /api/print/data (BEP/TAM_TINH/KET_THUC payloads) + tests"
```

---

### Task 15: RegisterPrinters command + endpoint

**Files:**
- Create: `src/Rpom.Application/Printing/RegisterPrinters/RegisterPrinters.cs`
- Create: `src/Rpom.Api/Endpoints/System/Printing/RegisterPrintersEndpoint.cs`
- Test: `tests/Rpom.Application.Tests/Operations/RegisterPrintersTests.cs`

- [ ] **Step 1: Write the failing test**

`tests/Rpom.Application.Tests/Operations/RegisterPrintersTests.cs`:
```csharp
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Printing.RegisterPrinters;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Operations;

public sealed class RegisterPrintersTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private int _counterId;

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

        var counter = new Counter { Name = "Quầy 1", DisplayOrder = 1, IsActive = true,
            CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
        _ctx.Counters.Add(counter);
        await _ctx.SaveChangesAsync();
        _counterId = counter.Id;
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    private static IDateTimeProvider Clock()
    {
        var c = Substitute.For<IDateTimeProvider>();
        c.UtcNow.Returns(new DateTime(2026, 6, 30, 9, 0, 0, DateTimeKind.Utc));
        return c;
    }

    [Fact]
    public async Task Registers_new_printers_and_deactivates_missing_ones()
    {
        // pre-existing printer that the scan no longer reports
        _ctx.Printers.Add(new Printer { Code = "OLD", Name = "Old", Type = PrinterType.Cashier,
            CounterId = _counterId, PrinterName = "OLD_PRINTER", IsActive = true,
            CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow });
        await _ctx.SaveChangesAsync();

        var handler = new RegisterPrinters.Handler(_ctx, Clock());
        var r = await handler.Handle(new RegisterPrinters.Command(
            CounterId: _counterId, KitchenStationId: null,
            Printers: new[]
            {
                new RegisterPrinters.PrinterInfo("EPSON_A", "192.168.1.50"),
                new RegisterPrinters.PrinterInfo("EPSON_B", null)
            }), CancellationToken.None);

        r.IsSuccess.Should().BeTrue();

        var active = await _ctx.Printers.Where(p => p.CounterId == _counterId && p.IsActive)
            .Select(p => p.PrinterName).ToListAsync();
        active.Should().BeEquivalentTo(new[] { "EPSON_A", "EPSON_B" });

        var old = await _ctx.Printers.SingleAsync(p => p.PrinterName == "OLD_PRINTER");
        old.IsActive.Should().BeFalse();
    }
}
```

- [ ] **Step 2: Run — verify fail**

Run: `dotnet test tests/Rpom.Application.Tests --filter RegisterPrintersTests`
Expected: FAIL.

- [ ] **Step 3: Implement**

`src/Rpom.Application/Printing/RegisterPrinters/RegisterPrinters.cs`:
```csharp
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Operations;

namespace Rpom.Application.Printing.RegisterPrinters;

/// <summary>
///     Print Service startup scan. Upserts the Windows printers it sees for its scope
///     into the Printers table, and deactivates scope printers no longer present.
/// </summary>
public static class RegisterPrinters
{
    public sealed record Command(int? CounterId, int? KitchenStationId,
        IReadOnlyList<PrinterInfo> Printers) : ICommand<Response>;

    public sealed record PrinterInfo(string PrinterName, string? IpAddress);

    public sealed record Response(int ActiveCount);

    internal sealed class Handler(IDbContext db, IDateTimeProvider clock) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            bool isCounter = request.CounterId is not null;
            if (isCounter == (request.KitchenStationId is not null))
            {
                return Result.Failure<Response>(PrintConfigErrors.InvalidScope);
            }

            DateTime now = clock.UtcNow;
            string type = isCounter ? PrinterType.Cashier : PrinterType.Kitchen;

            List<Printer> existing = isCounter
                ? await db.Printers.Where(p => p.CounterId == request.CounterId).ToListAsync(ct)
                : await db.Printers.Where(p => p.KitchenStationId == request.KitchenStationId).ToListAsync(ct);

            var incoming = request.Printers.ToDictionary(p => p.PrinterName, p => p);

            // Upsert incoming.
            foreach (var info in request.Printers)
            {
                Printer? match = existing.FirstOrDefault(e => e.PrinterName == info.PrinterName);
                if (match is null)
                {
                    db.Printers.Add(new Printer
                    {
                        Code = info.PrinterName.Length > 20 ? info.PrinterName[..20] : info.PrinterName,
                        Name = info.PrinterName,
                        Type = type,
                        CounterId = request.CounterId,
                        KitchenStationId = request.KitchenStationId,
                        PrinterName = info.PrinterName,
                        IpAddress = info.IpAddress,
                        IsActive = true,
                        CreatedAt = now,
                        UpdatedAt = now
                    });
                }
                else
                {
                    match.IpAddress = info.IpAddress;
                    match.IsActive = true;
                    match.UpdatedAt = now;
                }
            }

            // Deactivate scope printers not reported by the scan.
            foreach (Printer e in existing.Where(e => e.PrinterName != null && !incoming.ContainsKey(e.PrinterName!)))
            {
                e.IsActive = false;
                e.UpdatedAt = now;
            }

            await db.SaveChangesAsync(ct);
            return Result.Success(new Response(request.Printers.Count));
        }
    }
}
```

> The `Printer.Code` is unique + max 20 chars. Two scopes could in theory scan a same-named printer producing a Code clash. For v1 (single restaurant, distinct printer names) the truncated-name Code is acceptable; if a clash surfaces, suffix with scope id. Note this in the PR.

- [ ] **Step 4: Run — verify pass**

Run: `dotnet test tests/Rpom.Application.Tests --filter RegisterPrintersTests`
Expected: PASS

- [ ] **Step 5: Create endpoint**

`src/Rpom.Api/Endpoints/System/Printing/RegisterPrintersEndpoint.cs`:
```csharp
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Printing.RegisterPrinters;

namespace Rpom.Api.Endpoints.System.Printing;

internal sealed class RegisterPrintersEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/print/printers/register",
                async ([FromBody] Request request, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new RegisterPrinters.Command(
                        request.CounterId, request.KitchenStationId,
                        request.Printers.Select(p => new RegisterPrinters.PrinterInfo(p.PrinterName, p.IpAddress)).ToList()), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.PrintServiceAccess)
            .WithTags("Printing")
            .WithName("RegisterPrinters")
            .Produces<ApiResult<RegisterPrinters.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithSummary("Print Service registers the Windows printers it sees for its scope.");
    }

    internal sealed record Request(int? CounterId, int? KitchenStationId, IReadOnlyList<PrinterDto> Printers);
    internal sealed record PrinterDto(string PrinterName, string? IpAddress);
}
```

- [ ] **Step 6: Build + commit**

Run: `dotnet build src/Rpom.Api`
Expected: PASS

```bash
git add src/Rpom.Application/Printing/RegisterPrinters/ src/Rpom.Api/Endpoints/System/Printing/RegisterPrintersEndpoint.cs tests/Rpom.Application.Tests/Operations/RegisterPrintersTests.cs
git commit -m "feat(print): POST /api/print/printers/register + tests"
```

---

## Phase 6 — Cashier config + ERP template management

### Task 16: GetCounterPrinters + SavePrintConfig

**Files:**
- Create: `src/Rpom.Application/Printing/GetCounterPrinters/GetCounterPrinters.cs`
- Create: `src/Rpom.Application/Printing/SavePrintConfig/SavePrintConfig.cs`
- Create: `src/Rpom.Api/Endpoints/Cashier/Printing/GetCounterPrintersEndpoint.cs`
- Create: `src/Rpom.Api/Endpoints/Cashier/Printing/SavePrintConfigEndpoint.cs`
- Test: `tests/Rpom.Application.Tests/Operations/SavePrintConfigTests.cs`

- [ ] **Step 1: Write the failing test (SavePrintConfig upsert)**

`tests/Rpom.Application.Tests/Operations/SavePrintConfigTests.cs`:
```csharp
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Printing.SavePrintConfig;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Operations;

public sealed class SavePrintConfigTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private int _counterId;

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

        var counter = new Counter { Name = "Quầy 1", DisplayOrder = 1, IsActive = true,
            CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
        _ctx.Counters.Add(counter);
        await _ctx.SaveChangesAsync();
        _counterId = counter.Id;

        // a registered active printer for the counter
        _ctx.Printers.Add(new Printer { Code = "A", Name = "A", Type = PrinterType.Cashier,
            CounterId = _counterId, PrinterName = "EPSON_A", IsActive = true,
            CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow });
        await _ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    private static IDateTimeProvider Clock()
    {
        var c = Substitute.For<IDateTimeProvider>();
        c.UtcNow.Returns(new DateTime(2026, 6, 30, 9, 0, 0, DateTimeKind.Utc));
        return c;
    }

    [Fact]
    public async Task Upserts_config_for_counter_and_type()
    {
        var handler = new SavePrintConfig.Handler(_ctx, Clock());

        await handler.Handle(new SavePrintConfig.Command(_counterId, null, PrintType.TamTinh, "EPSON_A"),
            CancellationToken.None);
        // second save overwrites
        await handler.Handle(new SavePrintConfig.Command(_counterId, null, PrintType.TamTinh, "EPSON_A"),
            CancellationToken.None);

        var configs = await _ctx.PrintConfigs.Where(c => c.CounterId == _counterId).ToListAsync();
        configs.Should().ContainSingle();
        configs[0].PrinterName.Should().Be("EPSON_A");
    }

    [Fact]
    public async Task Rejects_unregistered_printer()
    {
        var handler = new SavePrintConfig.Handler(_ctx, Clock());
        var r = await handler.Handle(
            new SavePrintConfig.Command(_counterId, null, PrintType.TamTinh, "GHOST"),
            CancellationToken.None);

        r.IsFailure.Should().BeTrue();
        r.Error.Should().Be(PrintConfigErrors.PrinterNotRegistered);
    }
}
```

- [ ] **Step 2: Run — verify fail**

Run: `dotnet test tests/Rpom.Application.Tests --filter SavePrintConfigTests`
Expected: FAIL.

- [ ] **Step 3: Implement SavePrintConfig**

`src/Rpom.Application/Printing/SavePrintConfig/SavePrintConfig.cs`:
```csharp
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Operations;

namespace Rpom.Application.Printing.SavePrintConfig;

/// <summary>Cashier/ERP picks the printer for a (scope, print type). Upsert.</summary>
public static class SavePrintConfig
{
    public sealed record Command(int? CounterId, int? KitchenStationId, string PrintType, string PrinterName)
        : ICommand<Response>;

    public sealed record Response(int PrintConfigId);

    internal sealed class Handler(IDbContext db, IDateTimeProvider clock) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            bool isCounter = request.CounterId is not null;
            if (isCounter == (request.KitchenStationId is not null))
            {
                return Result.Failure<Response>(PrintConfigErrors.InvalidScope);
            }

            // Printer must be registered + active for this scope.
            bool registered = isCounter
                ? await db.Printers.AnyAsync(p => p.CounterId == request.CounterId
                        && p.PrinterName == request.PrinterName && p.IsActive, ct)
                : await db.Printers.AnyAsync(p => p.KitchenStationId == request.KitchenStationId
                        && p.PrinterName == request.PrinterName && p.IsActive, ct);
            if (!registered)
            {
                return Result.Failure<Response>(PrintConfigErrors.PrinterNotRegistered);
            }

            PrintConfig? config = isCounter
                ? await db.PrintConfigs.FirstOrDefaultAsync(c => c.CounterId == request.CounterId
                        && c.PrintType == request.PrintType, ct)
                : await db.PrintConfigs.FirstOrDefaultAsync(c => c.KitchenStationId == request.KitchenStationId
                        && c.PrintType == request.PrintType, ct);

            DateTime now = clock.UtcNow;
            if (config is null)
            {
                config = new PrintConfig
                {
                    CounterId = request.CounterId,
                    KitchenStationId = request.KitchenStationId,
                    PrintType = request.PrintType,
                    PrinterName = request.PrinterName,
                    UpdatedAt = now
                };
                db.PrintConfigs.Add(config);
            }
            else
            {
                config.PrinterName = request.PrinterName;
                config.UpdatedAt = now;
            }

            await db.SaveChangesAsync(ct);
            return Result.Success(new Response(config.Id));
        }
    }
}
```

- [ ] **Step 4: Implement GetCounterPrinters**

`src/Rpom.Application/Printing/GetCounterPrinters/GetCounterPrinters.cs`:
```csharp
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;

namespace Rpom.Application.Printing.GetCounterPrinters;

/// <summary>List active registered printers for a counter (config dropdown).</summary>
public static class GetCounterPrinters
{
    public sealed record Query(int CounterId) : IQuery<Response>;

    public sealed record Response(IReadOnlyList<PrinterItem> Printers);

    public sealed record PrinterItem(string PrinterName, string? IpAddress);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            var printers = await db.Printers
                .AsNoTracking()
                .Where(p => p.CounterId == request.CounterId && p.IsActive && p.PrinterName != null)
                .Select(p => new PrinterItem(p.PrinterName!, p.IpAddress))
                .ToListAsync(ct);
            return Result.Success(new Response(printers));
        }
    }
}
```

- [ ] **Step 5: Run — verify pass**

Run: `dotnet test tests/Rpom.Application.Tests --filter SavePrintConfigTests`
Expected: PASS

- [ ] **Step 6: Create both endpoints**

`src/Rpom.Api/Endpoints/Cashier/Printing/GetCounterPrintersEndpoint.cs`:
```csharp
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Printing.GetCounterPrinters;

namespace Rpom.Api.Endpoints.Cashier.Printing;

internal sealed class GetCounterPrintersEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/cashier/printers",
                async ([FromQuery] int counterId, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new GetCounterPrinters.Query(counterId), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.PrintConfigManage)
            .WithTags("Printing")
            .WithName("GetCounterPrinters")
            .Produces<ApiResult<GetCounterPrinters.Response>>(StatusCodes.Status200OK)
            .WithSummary("List active registered printers for a counter (print config UI).");
    }
}
```

`src/Rpom.Api/Endpoints/Cashier/Printing/SavePrintConfigEndpoint.cs`:
```csharp
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Printing.SavePrintConfig;

namespace Rpom.Api.Endpoints.Cashier.Printing;

internal sealed class SavePrintConfigEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPut("api/cashier/print-config",
                async ([FromBody] Request request, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new SavePrintConfig.Command(
                        request.CounterId, request.KitchenStationId, request.PrintType, request.PrinterName), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.PrintConfigManage)
            .WithTags("Printing")
            .WithName("SavePrintConfig")
            .Produces<ApiResult<SavePrintConfig.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Save the printer mapping for a (scope, print type).");
    }

    internal sealed record Request(int? CounterId, int? KitchenStationId, string PrintType, string PrinterName);
}
```

- [ ] **Step 7: Build + commit**

Run: `dotnet build src/Rpom.Api`
Expected: PASS

```bash
git add src/Rpom.Application/Printing/GetCounterPrinters/ src/Rpom.Application/Printing/SavePrintConfig/ src/Rpom.Api/Endpoints/Cashier/Printing/GetCounterPrintersEndpoint.cs src/Rpom.Api/Endpoints/Cashier/Printing/SavePrintConfigEndpoint.cs tests/Rpom.Application.Tests/Operations/SavePrintConfigTests.cs
git commit -m "feat(print): cashier print-config endpoints (list printers + save mapping) + tests"
```

---

### Task 17: Template management (upload / list / sync / delete)

**Files:**
- Create: `src/Rpom.Application/Printing/UploadPrintTemplate/UploadPrintTemplate.cs`
- Create: `src/Rpom.Application/Printing/ListPrintTemplates/ListPrintTemplates.cs`
- Create: `src/Rpom.Application/Printing/GetUpdatedTemplates/GetUpdatedTemplates.cs`
- Create: `src/Rpom.Application/Printing/DeletePrintTemplate/DeletePrintTemplate.cs`
- Create: `src/Rpom.Api/Endpoints/Erp/PrintTemplates/UploadPrintTemplateEndpoint.cs`
- Create: `src/Rpom.Api/Endpoints/Erp/PrintTemplates/ListPrintTemplatesEndpoint.cs`
- Create: `src/Rpom.Api/Endpoints/Erp/PrintTemplates/DeletePrintTemplateEndpoint.cs`
- Create: `src/Rpom.Api/Endpoints/System/Printing/GetUpdatedTemplatesEndpoint.cs`
- Test: `tests/Rpom.Application.Tests/Operations/PrintTemplateTests.cs`

- [ ] **Step 1: Write the failing test**

`tests/Rpom.Application.Tests/Operations/PrintTemplateTests.cs`:
```csharp
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Printing.GetUpdatedTemplates;
using Rpom.Application.Printing.UploadPrintTemplate;
using Rpom.Domain.Operations;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Operations;

public sealed class PrintTemplateTests : IAsyncLifetime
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

    private static IDateTimeProvider Clock()
    {
        var c = Substitute.For<IDateTimeProvider>();
        c.UtcNow.Returns(new DateTime(2026, 6, 30, 9, 0, 0, DateTimeKind.Utc));
        return c;
    }

    [Fact]
    public async Task Upload_creates_then_overwrites_bumping_version()
    {
        var up = new UploadPrintTemplate.Handler(_ctx, Clock());
        await up.Handle(new UploadPrintTemplate.Command(PrintType.Bep, "kitchen", new byte[] { 1, 2 }),
            CancellationToken.None);
        await up.Handle(new UploadPrintTemplate.Command(PrintType.Bep, "kitchen v2", new byte[] { 3 }),
            CancellationToken.None);

        var t = await _ctx.PrintTemplates.SingleAsync(x => x.PrintType == PrintType.Bep);
        t.Name.Should().Be("kitchen v2");
        t.Version.Should().Be(2);
        t.FileContent.Should().BeEquivalentTo(new byte[] { 3 });
    }

    [Fact]
    public async Task GetUpdated_returns_only_templates_above_version_cursor()
    {
        var up = new UploadPrintTemplate.Handler(_ctx, Clock());
        await up.Handle(new UploadPrintTemplate.Command(PrintType.Bep, "k", new byte[] { 1 }), CancellationToken.None);     // v1
        await up.Handle(new UploadPrintTemplate.Command(PrintType.TamTinh, "t", new byte[] { 2 }), CancellationToken.None); // v1

        var get = new GetUpdatedTemplates.Handler(_ctx);
        var r = await get.Handle(new GetUpdatedTemplates.Query(SinceVersion: 0), CancellationToken.None);

        r.Value.Templates.Should().HaveCount(2);
        r.Value.Templates.Should().OnlyContain(t => t.FileContentBase64.Length > 0);
    }
}
```

> Note: version is per-row monotonic on upload. `GetUpdatedTemplates` returns rows whose `Version > SinceVersion`. Since the Print Service tracks a single max cursor, this simple "version > cursor" works for the 3-template set. (If two templates share version numbers, the cursor still advances correctly because the service stores the max it has seen.)

- [ ] **Step 2: Run — verify fail**

Run: `dotnet test tests/Rpom.Application.Tests --filter PrintTemplateTests`
Expected: FAIL.

- [ ] **Step 3: Implement UploadPrintTemplate**

`src/Rpom.Application/Printing/UploadPrintTemplate/UploadPrintTemplate.cs`:
```csharp
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Operations;

namespace Rpom.Application.Printing.UploadPrintTemplate;

/// <summary>ERP uploads a .repx for a print type. Upsert + version bump.</summary>
public static class UploadPrintTemplate
{
    public sealed record Command(string PrintType, string Name, byte[] FileContent) : ICommand<Response>;

    public sealed record Response(int Id, int Version);

    internal sealed class Handler(IDbContext db, IDateTimeProvider clock) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            if (request.FileContent is null || request.FileContent.Length == 0)
            {
                return Result.Failure<Response>(PrintTemplateErrors.EmptyFile);
            }

            DateTime now = clock.UtcNow;
            PrintTemplate? t = await db.PrintTemplates
                .FirstOrDefaultAsync(x => x.PrintType == request.PrintType, ct);

            if (t is null)
            {
                t = new PrintTemplate
                {
                    PrintType = request.PrintType,
                    Name = request.Name,
                    FileContent = request.FileContent,
                    Version = 1,
                    UpdatedAt = now
                };
                db.PrintTemplates.Add(t);
            }
            else
            {
                t.Name = request.Name;
                t.FileContent = request.FileContent;
                t.Version += 1;
                t.UpdatedAt = now;
            }

            await db.SaveChangesAsync(ct);
            return Result.Success(new Response(t.Id, t.Version));
        }
    }
}
```

- [ ] **Step 4: Implement GetUpdatedTemplates**

`src/Rpom.Application/Printing/GetUpdatedTemplates/GetUpdatedTemplates.cs`:
```csharp
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;

namespace Rpom.Application.Printing.GetUpdatedTemplates;

/// <summary>Print Service incremental template sync: rows with Version &gt; cursor.</summary>
public static class GetUpdatedTemplates
{
    public sealed record Query(int SinceVersion) : IQuery<Response>;

    public sealed record Response(IReadOnlyList<Template> Templates);

    public sealed record Template(string PrintType, string Name, int Version, string FileContentBase64);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            var rows = await db.PrintTemplates
                .AsNoTracking()
                .Where(t => t.Version > request.SinceVersion)
                .Select(t => new { t.PrintType, t.Name, t.Version, t.FileContent })
                .ToListAsync(ct);

            var templates = rows
                .Select(t => new Template(t.PrintType, t.Name, t.Version, Convert.ToBase64String(t.FileContent)))
                .ToList();
            return Result.Success(new Response(templates));
        }
    }
}
```

- [ ] **Step 5: Implement ListPrintTemplates + DeletePrintTemplate**

`src/Rpom.Application/Printing/ListPrintTemplates/ListPrintTemplates.cs`:
```csharp
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;

namespace Rpom.Application.Printing.ListPrintTemplates;

/// <summary>ERP lists templates (metadata only, no file bytes).</summary>
public static class ListPrintTemplates
{
    public sealed record Query() : IQuery<Response>;

    public sealed record Response(IReadOnlyList<Item> Templates);

    public sealed record Item(int Id, string PrintType, string Name, int Version, DateTime UpdatedAt);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            var items = await db.PrintTemplates
                .AsNoTracking()
                .OrderBy(t => t.PrintType)
                .Select(t => new Item(t.Id, t.PrintType, t.Name, t.Version, t.UpdatedAt))
                .ToListAsync(ct);
            return Result.Success(new Response(items));
        }
    }
}
```

`src/Rpom.Application/Printing/DeletePrintTemplate/DeletePrintTemplate.cs`:
```csharp
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Operations;

namespace Rpom.Application.Printing.DeletePrintTemplate;

public static class DeletePrintTemplate
{
    public sealed record Command(int Id) : ICommand<Response>;

    public sealed record Response(int Id);

    internal sealed class Handler(IDbContext db) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            PrintTemplate? t = await db.PrintTemplates.FirstOrDefaultAsync(x => x.Id == request.Id, ct);
            if (t is null) return Result.Failure<Response>(PrintTemplateErrors.NotFound);

            db.PrintTemplates.Remove(t);
            await db.SaveChangesAsync(ct);
            return Result.Success(new Response(request.Id));
        }
    }
}
```

- [ ] **Step 6: Run — verify pass**

Run: `dotnet test tests/Rpom.Application.Tests --filter PrintTemplateTests`
Expected: PASS

- [ ] **Step 7: Create the 4 endpoints**

`src/Rpom.Api/Endpoints/Erp/PrintTemplates/UploadPrintTemplateEndpoint.cs`:
```csharp
using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Printing.UploadPrintTemplate;

namespace Rpom.Api.Endpoints.Erp.PrintTemplates;

internal sealed class UploadPrintTemplateEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/erp/print-templates",
                async (HttpRequest http, ISender sender, CancellationToken ct) =>
                {
                    IFormCollection form = await http.ReadFormAsync(ct);
                    string printType = form["printType"].ToString();
                    string name = form["name"].ToString();
                    IFormFile? file = form.Files.GetFile("file");
                    byte[] bytes;
                    if (file is null) { bytes = []; }
                    else
                    {
                        using var ms = new MemoryStream();
                        await file.CopyToAsync(ms, ct);
                        bytes = ms.ToArray();
                    }

                    var result = await sender.Send(new UploadPrintTemplate.Command(printType, name, bytes), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.PrintTemplateManage)
            .DisableAntiforgery()
            .WithTags("PrintTemplates")
            .WithName("UploadPrintTemplate")
            .Produces<ApiResult<UploadPrintTemplate.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .WithSummary("Upload a .repx template (multipart: printType, name, file).");
    }
}
```

`src/Rpom.Api/Endpoints/Erp/PrintTemplates/ListPrintTemplatesEndpoint.cs`:
```csharp
using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Printing.ListPrintTemplates;

namespace Rpom.Api.Endpoints.Erp.PrintTemplates;

internal sealed class ListPrintTemplatesEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/erp/print-templates",
                async (ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new ListPrintTemplates.Query(), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.PrintTemplateManage)
            .WithTags("PrintTemplates")
            .WithName("ListPrintTemplates")
            .Produces<ApiResult<ListPrintTemplates.Response>>(StatusCodes.Status200OK)
            .WithSummary("List print templates (metadata only).");
    }
}
```

`src/Rpom.Api/Endpoints/Erp/PrintTemplates/DeletePrintTemplateEndpoint.cs`:
```csharp
using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Printing.DeletePrintTemplate;

namespace Rpom.Api.Endpoints.Erp.PrintTemplates;

internal sealed class DeletePrintTemplateEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapDelete("api/erp/print-templates/{id:int}",
                async (int id, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new DeletePrintTemplate.Command(id), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.PrintTemplateManage)
            .WithTags("PrintTemplates")
            .WithName("DeletePrintTemplate")
            .Produces<ApiResult<DeletePrintTemplate.Response>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Delete a print template.");
    }
}
```

`src/Rpom.Api/Endpoints/System/Printing/GetUpdatedTemplatesEndpoint.cs`:
```csharp
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Printing.GetUpdatedTemplates;

namespace Rpom.Api.Endpoints.System.Printing;

internal sealed class GetUpdatedTemplatesEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/print/templates",
                async ([FromQuery] int? sinceVersion, ISender sender, CancellationToken ct) =>
                {
                    var result = await sender.Send(new GetUpdatedTemplates.Query(sinceVersion ?? 0), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.PrintServiceAccess)
            .WithTags("Printing")
            .WithName("GetUpdatedTemplates")
            .Produces<ApiResult<GetUpdatedTemplates.Response>>(StatusCodes.Status200OK)
            .WithSummary("Print Service incremental template sync (base64 .repx for Version > cursor).");
    }
}
```

> Verify `DisableAntiforgery()` is available/needed in this project's minimal-API setup. If antiforgery isn't configured, drop that line.

- [ ] **Step 8: Build + commit**

Run: `dotnet build`
Expected: PASS

```bash
git add src/Rpom.Application/Printing/UploadPrintTemplate/ src/Rpom.Application/Printing/ListPrintTemplates/ src/Rpom.Application/Printing/GetUpdatedTemplates/ src/Rpom.Application/Printing/DeletePrintTemplate/ src/Rpom.Api/Endpoints/Erp/PrintTemplates/ src/Rpom.Api/Endpoints/System/Printing/GetUpdatedTemplatesEndpoint.cs tests/Rpom.Application.Tests/Operations/PrintTemplateTests.cs
git commit -m "feat(print): template management (upload/list/sync/delete) + tests"
```

---

## Phase 7 — Wrap-up

### Task 18: Full build + test + permission seeding + changelog

**Files:**
- Modify: `AccessSeeder` (wherever permissions are seeded) to include the 4 new print permissions
- Modify: `CHANGES.md`

- [ ] **Step 1: Seed the new permissions**

Run: `grep -rn "Permissions\.\|MasterDataManage\|kds:view" src/Rpom.Infrastructure --include=*.cs -l | head`
Find the `AccessSeeder` (or permission catalog seeder). Add `PrintTrigger`, `PrintConfigManage`, `PrintTemplateManage`, `PrintServiceAccess` to the seeded permission list, assigned to appropriate roles (Cashier → PrintTrigger + PrintConfigManage; Owner/Manager → PrintTemplateManage; a service account or all-internal → PrintServiceAccess). Match the existing seeding style.

- [ ] **Step 2: Full solution build**

Run: `dotnet build`
Expected: PASS, zero warnings introduced by new code.

- [ ] **Step 3: Full test run**

Run: `dotnet test`
Expected: PASS (all existing + new tests green).

- [ ] **Step 4: Update CHANGES.md**

Add a section describing the print backend: new tables (`print_jobs`, `print_configs`, `print_templates`), endpoints (`/api/print/*`, `/api/cashier/printers`, `/api/cashier/print-config`, `/api/erp/print-templates`), triggers (SendOrder → BEP, CloseTicket → KET_THUC auto), permissions, and config `print.auto_close_after_payment`. Match the existing CHANGES.md style.

- [ ] **Step 5: Commit**

```bash
git add src/Rpom.Infrastructure CHANGES.md
git commit -m "feat(print): seed print permissions + changelog"
```

---

## Self-Review checklist (run before handing off to Plan B)

- [ ] Every spec §5 endpoint exists: poll jobs ✓ (T12), status ✓ (T13), templates sync ✓ (T17), data ✓ (T14), printers/register ✓ (T15), cashier print/jobs ✓ (T8), cashier printers ✓ (T16), cashier print-config ✓ (T16), ERP template CRUD ✓ (T17).
- [ ] Every spec §6 trigger exists: BEP on SendOrder ✓ (T10), TAM_TINH manual ✓ (T8), KET_THUC manual close-then-print ✓ (T8), KET_THUC auto ✓ (T11).
- [ ] BEP routing matches spec §6.1 exactly (regular → ORDER_ITEM; set-menu container → per-detail ORDER_ITEM_DETAIL; skip null station) ✓ (T9).
- [ ] Constant names consistent: `PrintType.Bep/TamTinh/KetThuc`, `PrintJobStatus.Pending/Printed/Failed`, `PrintEntityType.Ticket/OrderItem/OrderItemDetail` used identically across all tasks.
- [ ] No DomainVersion bump for print (jobs are polled directly, not version-gated) — intentional, matches CLAUDE.md §9 (bump only relevant scopes).

---

## Hand-off to Plan B

Once this plan is green, the HTTP contract is frozen:
- `GET /api/print/jobs?counterId=|kitchenStationId=&take=`
- `GET /api/print/data?type=&entityType=&entityId=`
- `GET /api/print/templates?sinceVersion=`
- `POST /api/print/jobs/{id}/status`
- `POST /api/print/printers/register`

Plan B (`Rpom.PrintService` Windows Service: config, printer scan, poll loop, DevExpress XtraReports render, spooler print) builds against exactly these. Write Plan B next via the writing-plans skill.
