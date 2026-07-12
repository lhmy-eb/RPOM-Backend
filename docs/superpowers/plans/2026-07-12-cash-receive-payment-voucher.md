# Cash Receive / Payment Voucher (Phiếu thu / Phiếu chi) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Let a cashier record cash pay-in (Receive) and pay-out (Payment) vouchers against the OPEN cash drawer at their counter, and fold those into the drawer's Variance and the shift report.

**Architecture:** New `Documents` aggregate — a generic `Document` header (kept for future document types) with two shared-PK detail tables `Receive` and `Payment`, classified by a seeded `DocumentType` catalog. CQRS handlers create/void/list vouchers; `CloseCashDrawer` and `ShiftReport` are extended to include voucher totals. Follows the existing cash-drawer / shift patterns exactly.

**Tech Stack:** ASP.NET Core 10, EF Core + Postgres (snake_case convention), MediatR CQRS, FluentValidation, xUnit + Testcontainers.PostgreSql + NSubstitute.

**Spec:** `docs/superpowers/specs/2026-07-05-cash-receive-payment-voucher-design.md`

**Phasing note:** This plan implements the operational core (vouchers + variance + report + seed types + type lookup). Owner **admin CRUD** for `DocumentType` (create/edit/deactivate reasons) is deferred to a small Phase-2 plan — it mirrors the existing Shift CRUD exactly and v1 operates on the seeded types.

---

## File Structure

**Create (Domain — `src/Rpom.Domain/Documents/`):**
- `DocumentDirection.cs` — const strings `RECEIVE` / `PAYMENT`
- `DocumentStatus.cs` — const strings `ACTIVE` / `VOIDED`
- `DocumentType.cs` — master-data entity (voucher reason catalog)
- `Document.cs` — generic header entity
- `Receive.cs` — phiếu thu detail entity (shared PK)
- `Payment.cs` — phiếu chi detail entity (shared PK)
- `CashDocumentErrors.cs` — aggregate errors

**Create (Infrastructure — `src/Rpom.Infrastructure/Database/Configurations/Documents/`):**
- `DocumentTypeConfiguration.cs`
- `DocumentConfiguration.cs`
- `ReceiveConfiguration.cs`
- `PaymentConfiguration.cs`

**Create (Application — `src/Rpom.Application/`):**
- `CashDocuments/CashDocumentFactory.cs` — shared helper (resolve OPEN drawer + validate type + next code)
- `CashDocuments/CreateReceive/CreateReceive.cs`
- `CashDocuments/CreatePayment/CreatePayment.cs`
- `CashDocuments/VoidCashDocument/VoidCashDocument.cs`
- `CashDocuments/ListCashDocuments/ListCashDocuments.cs`
- `CashDocuments/GetCashDocument/GetCashDocument.cs`
- `Lookups/GetDocumentTypes/GetDocumentTypes.cs`

**Create (Api — `src/Rpom.Api/Endpoints/`):**
- `Cashier/CashDocuments/CreateReceiveEndpoint.cs`
- `Cashier/CashDocuments/CreatePaymentEndpoint.cs`
- `Cashier/CashDocuments/VoidCashDocumentEndpoint.cs`
- `Cashier/CashDocuments/ListCashDocumentsEndpoint.cs`
- `Cashier/CashDocuments/GetCashDocumentEndpoint.cs`
- `System/Lookups/GetDocumentTypesEndpoint.cs`

**Modify:**
- `src/Rpom.Application/Abstraction/Data/IDbContext.cs` — add 4 DbSets
- `src/Rpom.Infrastructure/Database/ApplicationDbContext.cs` — add 4 DbSets
- `src/Rpom.Application/Access/Permissions.cs` — add 4 permission consts
- `src/Rpom.Infrastructure/Database/Seeding/AccessSeeder.cs` — add 4 permission rows
- `src/Rpom.Infrastructure/Database/Seeding/LookupSeeder.cs` — seed DocumentTypes
- `src/Rpom.Application/CashDrawers/CloseCashDrawer/CloseCashDrawer.cs` — variance formula
- `src/Rpom.Application/Reports/ShiftReport/ShiftReport.cs` — TotalReceive / TotalPayment
- `docs/07-features/07-shift-cash-drawer.md` + `CHANGES.md` — documentation

---

## Task 1: Domain entities, constants & errors

**Files:**
- Create: `src/Rpom.Domain/Documents/DocumentDirection.cs`
- Create: `src/Rpom.Domain/Documents/DocumentStatus.cs`
- Create: `src/Rpom.Domain/Documents/DocumentType.cs`
- Create: `src/Rpom.Domain/Documents/Document.cs`
- Create: `src/Rpom.Domain/Documents/Receive.cs`
- Create: `src/Rpom.Domain/Documents/Payment.cs`
- Create: `src/Rpom.Domain/Documents/CashDocumentErrors.cs`

- [ ] **Step 1: Create the constant classes**

`DocumentDirection.cs`:
```csharp
namespace Rpom.Domain.Documents;

public static class DocumentDirection
{
    public const string Receive = "RECEIVE";
    public const string Payment = "PAYMENT";
}
```

`DocumentStatus.cs`:
```csharp
namespace Rpom.Domain.Documents;

public static class DocumentStatus
{
    public const string Active = "ACTIVE";
    public const string Voided = "VOIDED";
}
```

- [ ] **Step 2: Create the entities**

`DocumentType.cs`:
```csharp
using Rpom.Domain.Common;

namespace Rpom.Domain.Documents;

/// <summary>
///     Catalog of cash voucher reasons (e.g. "Trả nhà cung cấp"). Owner-managed master data.
///     <see cref="Direction" /> fixes whether a type is used for Receive (thu) or Payment (chi).
/// </summary>
public class DocumentType : Entity
{
    public int Id { get; set; }
    public string Code { get; set; } = null!;
    public string Name { get; set; } = null!;

    /// <summary>RECEIVE | PAYMENT (see <see cref="DocumentDirection" />).</summary>
    public string Direction { get; set; } = null!;

    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
```

`Document.cs`:
```csharp
using Rpom.Domain.Common;

namespace Rpom.Domain.Documents;

/// <summary>
///     Generic voucher header. v1 backs Receive/Payment cash vouchers; kept generic so future
///     document types (e.g. inventory in/out) can reuse it. Sales documents are NOT stored here —
///     they remain their own aggregate (Ticket / TicketInvoice).
/// </summary>
public class Document : Entity
{
    public long Id { get; set; }

    /// <summary>Series per direction + date, e.g. PC-20260712-003. Unique.</summary>
    public string Code { get; set; } = null!;

    public int DocumentTypeId { get; set; }

    /// <summary>RECEIVE | PAYMENT — denormalized from DocumentType for list/report/code series.</summary>
    public string Direction { get; set; } = null!;

    public DateOnly DocumentDate { get; set; }
    public string? Description { get; set; }

    /// <summary>ACTIVE | VOIDED (see <see cref="DocumentStatus" />).</summary>
    public string Status { get; set; } = DocumentStatus.Active;

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    public virtual DocumentType DocumentType { get; set; } = null!;
    public virtual Receive? Receive { get; set; }
    public virtual Payment? Payment { get; set; }
}
```

`Receive.cs`:
```csharp
using Rpom.Domain.Common;
using Rpom.Domain.Sales.CashDrawer;

namespace Rpom.Domain.Documents;

/// <summary>Phiếu thu — cash paid INTO the drawer that is not sale revenue.</summary>
public class Receive : Entity
{
    /// <summary>Shared PK — equals the owning <see cref="Document" />'s Id.</summary>
    public long DocumentId { get; set; }

    public long CashDrawerSessionId { get; set; }
    public int CounterId { get; set; }
    public decimal Amount { get; set; }
    public string? PayerName { get; set; }
    public DateTime CreatedAt { get; set; }

    public virtual Document Document { get; set; } = null!;
    public virtual CashDrawerSession CashDrawerSession { get; set; } = null!;
}
```

`Payment.cs`:
```csharp
using Rpom.Domain.Common;
using Rpom.Domain.Sales.CashDrawer;

namespace Rpom.Domain.Documents;

/// <summary>Phiếu chi — cash paid OUT of the drawer (expense / hand-off).</summary>
public class Payment : Entity
{
    /// <summary>Shared PK — equals the owning <see cref="Document" />'s Id.</summary>
    public long DocumentId { get; set; }

    public long CashDrawerSessionId { get; set; }
    public int CounterId { get; set; }
    public decimal Amount { get; set; }
    public string? PayeeName { get; set; }
    public DateTime CreatedAt { get; set; }

    public virtual Document Document { get; set; } = null!;
    public virtual CashDrawerSession CashDrawerSession { get; set; } = null!;
}
```

- [ ] **Step 3: Create the errors**

`CashDocumentErrors.cs`:
```csharp
using Rpom.Domain.Common;

namespace Rpom.Domain.Documents;

public static class CashDocumentErrors
{
    public static readonly Error CashDrawerNotOpen = Error.Conflict(
        "CashDocument.CashDrawerNotOpen",
        "Chưa có phiên két đang mở tại quầy. Hãy vào ca trước.");

    public static readonly Error DocumentTypeInvalid = Error.BadRequest(
        "CashDocument.DocumentTypeInvalid",
        "Loại phiếu không hợp lệ hoặc sai loại thu/chi.");

    public static readonly Error NotFound = Error.NotFound(
        "CashDocument.NotFound",
        "Không tìm thấy phiếu.");

    public static readonly Error AlreadyVoided = Error.Conflict(
        "CashDocument.AlreadyVoided",
        "Phiếu đã bị huỷ.");

    public static readonly Error SessionClosed = Error.Conflict(
        "CashDocument.SessionClosed",
        "Phiên két đã đóng — không thể huỷ phiếu.");
}
```

- [ ] **Step 4: Build to verify entities compile**

Run: `dotnet build src/Rpom.Domain`
Expected: Build succeeded, 0 errors.

- [ ] **Step 5: Commit**

```bash
git add src/Rpom.Domain/Documents
git commit -m "feat: add Documents aggregate entities for cash vouchers"
```

---

## Task 2: EF Core configurations

**Files:**
- Create: `src/Rpom.Infrastructure/Database/Configurations/Documents/DocumentTypeConfiguration.cs`
- Create: `src/Rpom.Infrastructure/Database/Configurations/Documents/DocumentConfiguration.cs`
- Create: `src/Rpom.Infrastructure/Database/Configurations/Documents/ReceiveConfiguration.cs`
- Create: `src/Rpom.Infrastructure/Database/Configurations/Documents/PaymentConfiguration.cs`

Note: the DbContext uses `UseSnakeCaseNamingConvention()`, so check-constraint SQL uses snake_case column names.

- [ ] **Step 1: DocumentTypeConfiguration**

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Rpom.Domain.Documents;

namespace Rpom.Infrastructure.Database.Configurations.Documents;

internal sealed class DocumentTypeConfiguration : IEntityTypeConfiguration<DocumentType>
{
    public void Configure(EntityTypeBuilder<DocumentType> builder)
    {
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Code).IsRequired().HasMaxLength(30);
        builder.Property(x => x.Name).IsRequired().HasMaxLength(100);
        builder.Property(x => x.Direction).IsRequired().HasMaxLength(10);
        builder.Property(x => x.IsActive).HasDefaultValue(true);
        builder.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
        builder.Property(x => x.UpdatedAt).HasDefaultValueSql("now()");

        builder.HasIndex(x => x.Code).IsUnique();

        builder.ToTable(t => t.HasCheckConstraint(
            "ck_document_type_direction",
            "direction IN ('RECEIVE', 'PAYMENT')"));
    }
}
```

- [ ] **Step 2: DocumentConfiguration**

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Rpom.Domain.Documents;

namespace Rpom.Infrastructure.Database.Configurations.Documents;

internal sealed class DocumentConfiguration : IEntityTypeConfiguration<Document>
{
    public void Configure(EntityTypeBuilder<Document> builder)
    {
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Code).IsRequired().HasMaxLength(30);
        builder.Property(x => x.Direction).IsRequired().HasMaxLength(10);
        builder.Property(x => x.Status).IsRequired().HasMaxLength(10).HasDefaultValue(DocumentStatus.Active);
        builder.Property(x => x.Description).HasMaxLength(500);
        builder.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
        builder.Property(x => x.UpdatedAt).HasDefaultValueSql("now()");

        builder.HasIndex(x => x.Code).IsUnique();
        builder.HasIndex(x => new { x.Direction, x.DocumentDate });

        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_document_status", "status IN ('ACTIVE', 'VOIDED')");
            t.HasCheckConstraint("ck_document_direction", "direction IN ('RECEIVE', 'PAYMENT')");
        });

        builder.HasOne(x => x.DocumentType)
            .WithMany()
            .HasForeignKey(x => x.DocumentTypeId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
```

- [ ] **Step 3: ReceiveConfiguration**

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Rpom.Domain.Documents;

namespace Rpom.Infrastructure.Database.Configurations.Documents;

internal sealed class ReceiveConfiguration : IEntityTypeConfiguration<Receive>
{
    public void Configure(EntityTypeBuilder<Receive> builder)
    {
        builder.HasKey(x => x.DocumentId);
        builder.Property(x => x.DocumentId).ValueGeneratedNever();
        builder.Property(x => x.Amount).HasPrecision(18, 2);
        builder.Property(x => x.PayerName).HasMaxLength(200);
        builder.Property(x => x.CreatedAt).HasDefaultValueSql("now()");

        builder.HasIndex(x => x.CashDrawerSessionId);

        builder.HasOne(x => x.Document)
            .WithOne(d => d.Receive)
            .HasForeignKey<Receive>(x => x.DocumentId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(x => x.CashDrawerSession)
            .WithMany()
            .HasForeignKey(x => x.CashDrawerSessionId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
```

- [ ] **Step 4: PaymentConfiguration**

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Rpom.Domain.Documents;

namespace Rpom.Infrastructure.Database.Configurations.Documents;

internal sealed class PaymentConfiguration : IEntityTypeConfiguration<Payment>
{
    public void Configure(EntityTypeBuilder<Payment> builder)
    {
        builder.HasKey(x => x.DocumentId);
        builder.Property(x => x.DocumentId).ValueGeneratedNever();
        builder.Property(x => x.Amount).HasPrecision(18, 2);
        builder.Property(x => x.PayeeName).HasMaxLength(200);
        builder.Property(x => x.CreatedAt).HasDefaultValueSql("now()");

        builder.HasIndex(x => x.CashDrawerSessionId);

        builder.HasOne(x => x.Document)
            .WithOne(d => d.Payment)
            .HasForeignKey<Payment>(x => x.DocumentId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(x => x.CashDrawerSession)
            .WithMany()
            .HasForeignKey(x => x.CashDrawerSessionId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
```

- [ ] **Step 5: Build to verify configs compile**

Run: `dotnet build src/Rpom.Infrastructure`
Expected: Build succeeded (will still succeed even though DbSets are added in Task 3 — configs are discovered via `ApplyConfigurationsFromAssembly`).

- [ ] **Step 6: Commit**

```bash
git add src/Rpom.Infrastructure/Database/Configurations/Documents
git commit -m "feat: add EF configurations for Documents aggregate"
```

---

## Task 3: Register DbSets

**Files:**
- Modify: `src/Rpom.Application/Abstraction/Data/IDbContext.cs`
- Modify: `src/Rpom.Infrastructure/Database/ApplicationDbContext.cs`

- [ ] **Step 1: Add DbSets to IDbContext**

In `IDbContext.cs`, add a new region after the `// --- Area E: Sales Transaction ---` block (before `// --- Area F: Reservation ---`):
```csharp
    // --- Area J: Documents (cash vouchers) ---
    DbSet<DocumentType> DocumentTypes { get; }
    DbSet<Document> Documents { get; }
    DbSet<Receive> Receives { get; }
    DbSet<Payment> Payments { get; }
```
And add the using at the top:
```csharp
using Rpom.Domain.Documents;
```

- [ ] **Step 2: Add DbSets to ApplicationDbContext**

In `ApplicationDbContext.cs`, add the matching `public DbSet<...> ... => Set<...>();` properties (follow the file's existing style for declaring DbSets) and the `using Rpom.Domain.Documents;` import.

- [ ] **Step 3: Build**

Run: `dotnet build`
Expected: Build succeeded, 0 errors.

- [ ] **Step 4: Commit**

```bash
git add src/Rpom.Application/Abstraction/Data/IDbContext.cs src/Rpom.Infrastructure/Database/ApplicationDbContext.cs
git commit -m "feat: register Documents DbSets"
```

---

## Task 4: Migration

**Files:**
- Create: migration under `src/Rpom.Infrastructure/Database/Migrations/`

- [ ] **Step 1: Add the migration**

Run:
```bash
dotnet ef migrations add AddCashReceivePaymentVouchers --project src/Rpom.Infrastructure --startup-project src/Rpom.Api
```

- [ ] **Step 2: Review the generated migration**

Open the generated `*_AddCashReceivePaymentVouchers.cs`. Verify:
- Tables `document_types`, `documents`, `receives`, `payments` created.
- `receives.document_id` / `payments.document_id` are PK **and** FK to `documents.id` with cascade.
- Unique index on `documents.code`, `document_types.code`.
- Check constraints `ck_document_status`, `ck_document_direction`, `ck_document_type_direction`.
- No unintended changes to other tables.

- [ ] **Step 3: Apply to a local DB and verify it migrates cleanly**

Run:
```bash
dotnet ef database update --project src/Rpom.Infrastructure --startup-project src/Rpom.Api
```
Expected: applies without error.

- [ ] **Step 4: Commit**

```bash
git add src/Rpom.Infrastructure/Database/Migrations
git commit -m "feat: migration for cash voucher tables"
```

---

## Task 5: Seed DocumentTypes

**Files:**
- Modify: `src/Rpom.Infrastructure/Database/Seeding/LookupSeeder.cs`

- [ ] **Step 1: Add a seed method and call it**

Add `using Rpom.Domain.Documents;` at the top. In `SeedAsync`, add the call after `SeedCancellationReasonsAsync`:
```csharp
        await SeedDocumentTypesAsync(db, now, ct);
```

Add the method (idempotent by Code, mirrors `SeedCancellationReasonsAsync`):
```csharp
    private static async Task SeedDocumentTypesAsync(ApplicationDbContext db, DateTime now, CancellationToken ct)
    {
        var types = new (string Code, string Name, string Direction)[]
        {
            ("RECEIVE_FLOAT", "Góp quỹ / nạp thêm tiền lẻ", DocumentDirection.Receive),
            ("RECEIVE_OTHER", "Thu khác", DocumentDirection.Receive),
            ("PAY_SUPPLIER", "Trả nhà cung cấp", DocumentDirection.Payment),
            ("PAY_STAFF_ADVANCE", "Tạm ứng nhân viên", DocumentDirection.Payment),
            ("PAY_PETTY", "Chi mua lặt vặt", DocumentDirection.Payment),
            ("PAY_OTHER", "Chi khác", DocumentDirection.Payment),
        };
        var existing = (await db.DocumentTypes.Select(x => x.Code).ToListAsync(ct)).ToHashSet();
        foreach ((string Code, string Name, string Direction) t in types)
        {
            if (existing.Contains(t.Code))
            {
                continue;
            }

            db.DocumentTypes.Add(new DocumentType
            {
                Code = t.Code,
                Name = t.Name,
                Direction = t.Direction,
                IsActive = true,
                CreatedAt = now,
                UpdatedAt = now
            });
        }

        await db.SaveChangesAsync(ct);
    }
```

- [ ] **Step 2: Build**

Run: `dotnet build src/Rpom.Infrastructure`
Expected: Build succeeded.

- [ ] **Step 3: Commit**

```bash
git add src/Rpom.Infrastructure/Database/Seeding/LookupSeeder.cs
git commit -m "feat: seed cash voucher document types"
```

---

## Task 6: Permissions

**Files:**
- Modify: `src/Rpom.Application/Access/Permissions.cs`
- Modify: `src/Rpom.Infrastructure/Database/Seeding/AccessSeeder.cs`

- [ ] **Step 1: Add permission consts**

In `Permissions.cs`, inside the `// ============ Cashier — payment + cash drawer ============` region, add:
```csharp
    // Cash vouchers (phiếu thu / phiếu chi)
    public const string CashDocumentCreateReceive = "cash_document:create_receive";
    public const string CashDocumentCreatePayment = "cash_document:create_payment";
    public const string CashDocumentVoid = "cash_document:void";
    public const string CashDocumentView = "cash_document:view";
```

- [ ] **Step 2: Add permission rows to AccessSeeder**

In `AccessSeeder.cs`, in the permission tuple list, after the `Permissions.CashDrawerClose` row, add:
```csharp
            (Permissions.CashDocumentCreateReceive, "Create cash receive voucher (phiếu thu)", PermissionGroups.Cashier),
            (Permissions.CashDocumentCreatePayment, "Create cash payment voucher (phiếu chi)", PermissionGroups.Cashier),
            (Permissions.CashDocumentVoid, "Void a cash voucher", PermissionGroups.Cashier),
            (Permissions.CashDocumentView, "View cash vouchers", PermissionGroups.Cashier),
```
If AccessSeeder also declares default per-role permission arrays (e.g. a Cashier/Manager template), add all four codes to the Cashier and Manager default sets (Void to Manager only if the template distinguishes; otherwise include for both).

- [ ] **Step 3: Build**

Run: `dotnet build`
Expected: Build succeeded.

- [ ] **Step 4: Commit**

```bash
git add src/Rpom.Application/Access/Permissions.cs src/Rpom.Infrastructure/Database/Seeding/AccessSeeder.cs
git commit -m "feat: add cash voucher permissions"
```

---

## Task 7: Shared factory + CreateReceive

**Files:**
- Create: `src/Rpom.Application/CashDocuments/CashDocumentFactory.cs`
- Create: `src/Rpom.Application/CashDocuments/CreateReceive/CreateReceive.cs`
- Create: `src/Rpom.Api/Endpoints/Cashier/CashDocuments/CreateReceiveEndpoint.cs`
- Test: `tests/Rpom.Application.Tests/CashDocuments/CreateReceiveTests.cs`

- [ ] **Step 1: Create the shared factory**

`CashDocumentFactory.cs`:
```csharp
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Domain.Common;
using Rpom.Domain.Documents;
using Rpom.Domain.Sales.CashDrawer;

namespace Rpom.Application.CashDocuments;

/// <summary>
///     Shared logic for creating a cash voucher: resolve the OPEN drawer at a counter,
///     validate the DocumentType matches the intended direction, and generate the next code.
/// </summary>
internal static class CashDocumentFactory
{
    public sealed record Context(long CashDrawerSessionId, DocumentType Type);

    public static async Task<Result<Context>> ResolveAsync(
        IDbContext db, int counterId, int documentTypeId, string expectedDirection, CancellationToken ct)
    {
        long? sessionId = await db.CashDrawerSessions
            .Where(d => d.CounterId == counterId && d.Status == CashDrawerStatus.Open)
            .Select(d => (long?)d.Id)
            .FirstOrDefaultAsync(ct);
        if (sessionId is null)
        {
            return Result.Failure<Context>(CashDocumentErrors.CashDrawerNotOpen);
        }

        DocumentType? type = await db.DocumentTypes
            .FirstOrDefaultAsync(t => t.Id == documentTypeId && t.IsActive, ct);
        if (type is null || type.Direction != expectedDirection)
        {
            return Result.Failure<Context>(CashDocumentErrors.DocumentTypeInvalid);
        }

        return Result.Success(new Context(sessionId.Value, type));
    }

    public static async Task<string> NextCodeAsync(
        IDbContext db, string direction, DateOnly date, CancellationToken ct)
    {
        int count = await db.Documents
            .CountAsync(d => d.Direction == direction && d.DocumentDate == date, ct);
        string prefix = direction == DocumentDirection.Receive ? "PT" : "PC";
        return $"{prefix}-{date:yyyyMMdd}-{count + 1:D3}";
    }
}
```

- [ ] **Step 2: Write the failing test**

`tests/Rpom.Application.Tests/CashDocuments/CreateReceiveTests.cs` (mirrors the Testcontainer pattern in `DiscountIntegrationTests`):
```csharp
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.User;
using Rpom.Application.CashDocuments.CreateReceive;
using Rpom.Domain.Access;
using Rpom.Domain.Documents;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales.CashDrawer;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.CashDocuments;

public sealed class CreateReceiveTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private int _staffId, _counterId, _shiftId, _typeId;
    private long _sessionId;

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
        await SeedAsync();
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    private async Task SeedAsync()
    {
        var now = DateTime.UtcNow;
        var staff = new StaffAccount { Username = "cashier1", FullName = "Cashier One", PasswordHash = "x", IsActive = true, CreatedAt = now, UpdatedAt = now };
        _ctx.StaffAccounts.Add(staff);
        var counter = new Counter { Name = "Quầy 1", DisplayOrder = 0, IsActive = true, CreatedAt = now, UpdatedAt = now };
        _ctx.Counters.Add(counter);
        var shift = new Shift { Code = "MORN", Name = "Sáng", BeginTime = new TimeOnly(6, 0), EndTime = new TimeOnly(14, 0), IsActive = true, CreatedAt = now, UpdatedAt = now };
        _ctx.Shifts.Add(shift);
        var type = new DocumentType { Code = "RECEIVE_FLOAT", Name = "Góp quỹ", Direction = DocumentDirection.Receive, IsActive = true, CreatedAt = now, UpdatedAt = now };
        _ctx.DocumentTypes.Add(type);
        await _ctx.SaveChangesAsync();

        var session = new CashDrawerSession
        {
            CounterId = counter.Id, ShiftId = shift.Id, OpenedByStaffAccountId = staff.Id,
            OpenedAt = now, OpeningCash = 1_000_000m, Status = CashDrawerStatus.Open,
            CreatedAt = now, UpdatedAt = now
        };
        _ctx.CashDrawerSessions.Add(session);
        await _ctx.SaveChangesAsync();

        _staffId = staff.Id; _counterId = counter.Id; _shiftId = shift.Id; _typeId = type.Id; _sessionId = session.Id;
    }

    private ICurrentStaff Staff()
    {
        var s = Substitute.For<ICurrentStaff>();
        s.StaffAccountId.Returns(_staffId);
        return s;
    }

    private IDateTimeProvider Clock()
    {
        var c = Substitute.For<IDateTimeProvider>();
        c.UtcNow.Returns(new DateTime(2026, 7, 12, 8, 0, 0, DateTimeKind.Utc));
        return c;
    }

    [Fact]
    public async Task CreateReceive_OpenDrawer_CreatesActiveVoucher()
    {
        var result = await new CreateReceive.Handler(_ctx, Staff(), Clock())
            .Handle(new CreateReceive.Command(_counterId, _typeId, 200_000m, "Chị Lan", "Góp quỹ lẻ"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Direction.Should().Be(DocumentDirection.Receive);
        result.Value.Code.Should().Be("PT-20260712-001");

        var receive = await _ctx.Receives.FirstAsync();
        receive.Amount.Should().Be(200_000m);
        receive.CashDrawerSessionId.Should().Be(_sessionId);
        var doc = await _ctx.Documents.FirstAsync();
        doc.Status.Should().Be(DocumentStatus.Active);
    }

    [Fact]
    public async Task CreateReceive_WrongDirectionType_Fails()
    {
        var now = DateTime.UtcNow;
        var payType = new DocumentType { Code = "PAY_X", Name = "Chi", Direction = DocumentDirection.Payment, IsActive = true, CreatedAt = now, UpdatedAt = now };
        _ctx.DocumentTypes.Add(payType);
        await _ctx.SaveChangesAsync();

        var result = await new CreateReceive.Handler(_ctx, Staff(), Clock())
            .Handle(new CreateReceive.Command(_counterId, payType.Id, 200_000m, null, null), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(CashDocumentErrors.DocumentTypeInvalid);
    }

    [Fact]
    public async Task CreateReceive_NoOpenDrawer_Fails()
    {
        var session = await _ctx.CashDrawerSessions.FirstAsync();
        session.Status = CashDrawerStatus.Closed;
        await _ctx.SaveChangesAsync();

        var result = await new CreateReceive.Handler(_ctx, Staff(), Clock())
            .Handle(new CreateReceive.Command(_counterId, _typeId, 200_000m, null, null), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(CashDocumentErrors.CashDrawerNotOpen);
    }
}
```

- [ ] **Step 3: Run the test to verify it fails**

Run: `dotnet test tests/Rpom.Application.Tests --filter FullyQualifiedName~CreateReceiveTests`
Expected: FAIL — `CreateReceive` does not exist.

- [ ] **Step 4: Implement the handler**

`CreateReceive.cs`:
```csharp
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Domain.Access;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;
using Rpom.Domain.Documents;

namespace Rpom.Application.CashDocuments.CreateReceive;

public static class CreateReceive
{
    public sealed record Command(
        int CounterId,
        int DocumentTypeId,
        decimal Amount,
        string? PartyName,
        string? Description) : ICommand<Response>;

    public sealed record Response(
        long DocumentId,
        string Code,
        string Direction,
        int DocumentTypeId,
        string DocumentTypeName,
        decimal Amount,
        string? PartyName,
        string? Description,
        long CashDrawerSessionId,
        int CounterId,
        string Status,
        DateTime CreatedAt);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.CounterId).GreaterThan(0);
            RuleFor(x => x.DocumentTypeId).GreaterThan(0);
            RuleFor(x => x.Amount).GreaterThan(0);
            RuleFor(x => x.PartyName).MaximumLength(200);
            RuleFor(x => x.Description).MaximumLength(500);
        }
    }

    internal sealed class Handler(
        IDbContext db,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            Result<CashDocumentFactory.Context> ctx = await CashDocumentFactory.ResolveAsync(
                db, request.CounterId, request.DocumentTypeId, DocumentDirection.Receive, ct);
            if (ctx.IsFailure)
            {
                return Result.Failure<Response>(ctx.Error);
            }

            DateTime now = clock.UtcNow;
            DateOnly date = DateOnly.FromDateTime(now);
            int staffId = currentStaff.StaffAccountId;
            string code = await CashDocumentFactory.NextCodeAsync(db, DocumentDirection.Receive, date, ct);

            var document = new Document
            {
                Code = code,
                DocumentTypeId = ctx.Value.Type.Id,
                Direction = DocumentDirection.Receive,
                DocumentDate = date,
                Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
                Status = DocumentStatus.Active,
                CreatedAt = now,
                UpdatedAt = now
            };
            db.Documents.Add(document);
            await db.SaveChangesAsync(ct);

            var receive = new Receive
            {
                DocumentId = document.Id,
                CashDrawerSessionId = ctx.Value.CashDrawerSessionId,
                CounterId = request.CounterId,
                Amount = request.Amount,
                PayerName = string.IsNullOrWhiteSpace(request.PartyName) ? null : request.PartyName.Trim(),
                CreatedAt = now
            };
            db.Receives.Add(receive);

            StaffAccount staff = await db.StaffAccounts.FirstAsync(x => x.Id == staffId, ct);
            db.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(Document),
                EntityId = document.Id,
                Action = "RECEIVE",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = $"Phiếu thu {code}: {request.Amount:N0}đ ({ctx.Value.Type.Name})"
            });
            await db.SaveChangesAsync(ct);

            return Result.Success(new Response(
                document.Id, code, DocumentDirection.Receive,
                ctx.Value.Type.Id, ctx.Value.Type.Name,
                receive.Amount, receive.PayerName, document.Description,
                receive.CashDrawerSessionId, receive.CounterId,
                document.Status, now));
        }
    }
}
```

- [ ] **Step 5: Run the test to verify it passes**

Run: `dotnet test tests/Rpom.Application.Tests --filter FullyQualifiedName~CreateReceiveTests`
Expected: PASS (3 tests).

- [ ] **Step 6: Create the endpoint**

`CreateReceiveEndpoint.cs`:
```csharp
using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.CashDocuments.CreateReceive;

namespace Rpom.Api.Endpoints.Cashier.CashDocuments;

internal sealed class CreateReceiveEndpoint : IEndpoint
{
    public sealed record Request(int CounterId, int DocumentTypeId, decimal Amount, string? PartyName, string? Description);

    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/cash-documents/receive",
            async (Request body, ISender sender) =>
            {
                var result = await sender.Send(new CreateReceive.Command(
                    body.CounterId, body.DocumentTypeId, body.Amount, body.PartyName, body.Description));
                return result.MatchCreated();
            })
            .RequireAuthorization(Permissions.CashDocumentCreateReceive)
            .WithTags("CashDocuments")
            .WithName("CreateReceive");
    }
}
```
Note: confirm the `IEndpoint` namespace/using and `MatchCreated` result extension match an existing endpoint (e.g. `OpenCashDrawerEndpoint.cs`); adjust usings to match.

- [ ] **Step 7: Build + commit**

Run: `dotnet build`
```bash
git add src/Rpom.Application/CashDocuments/CashDocumentFactory.cs src/Rpom.Application/CashDocuments/CreateReceive src/Rpom.Api/Endpoints/Cashier/CashDocuments/CreateReceiveEndpoint.cs tests/Rpom.Application.Tests/CashDocuments/CreateReceiveTests.cs
git commit -m "feat: create cash receive voucher"
```

---

## Task 8: CreatePayment

**Files:**
- Create: `src/Rpom.Application/CashDocuments/CreatePayment/CreatePayment.cs`
- Create: `src/Rpom.Api/Endpoints/Cashier/CashDocuments/CreatePaymentEndpoint.cs`
- Test: `tests/Rpom.Application.Tests/CashDocuments/CreatePaymentTests.cs`

- [ ] **Step 1: Write the failing test**

`CreatePaymentTests.cs` — copy `CreateReceiveTests.cs` and change: seed `DocumentType` with `Direction = DocumentDirection.Payment` (Code `PAY_SUPPLIER`); assert `Code == "PC-20260712-001"`, `Direction == DocumentDirection.Payment`; assert `_ctx.Payments.FirstAsync()` has `PayeeName`; the wrong-direction test seeds a `RECEIVE` type and expects `DocumentTypeInvalid`. Handler under test: `CreatePayment.Handler(_ctx, Staff(), Clock())` with `CreatePayment.Command(_counterId, _typeId, 200_000m, "NCC A", "Trả hàng")`.

- [ ] **Step 2: Run the test to verify it fails**

Run: `dotnet test tests/Rpom.Application.Tests --filter FullyQualifiedName~CreatePaymentTests`
Expected: FAIL — `CreatePayment` does not exist.

- [ ] **Step 3: Implement the handler**

`CreatePayment.cs`:
```csharp
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Domain.Access;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;
using Rpom.Domain.Documents;

namespace Rpom.Application.CashDocuments.CreatePayment;

public static class CreatePayment
{
    public sealed record Command(
        int CounterId,
        int DocumentTypeId,
        decimal Amount,
        string? PartyName,
        string? Description) : ICommand<Response>;

    public sealed record Response(
        long DocumentId,
        string Code,
        string Direction,
        int DocumentTypeId,
        string DocumentTypeName,
        decimal Amount,
        string? PartyName,
        string? Description,
        long CashDrawerSessionId,
        int CounterId,
        string Status,
        DateTime CreatedAt);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.CounterId).GreaterThan(0);
            RuleFor(x => x.DocumentTypeId).GreaterThan(0);
            RuleFor(x => x.Amount).GreaterThan(0);
            RuleFor(x => x.PartyName).MaximumLength(200);
            RuleFor(x => x.Description).MaximumLength(500);
        }
    }

    internal sealed class Handler(
        IDbContext db,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            Result<CashDocumentFactory.Context> ctx = await CashDocumentFactory.ResolveAsync(
                db, request.CounterId, request.DocumentTypeId, DocumentDirection.Payment, ct);
            if (ctx.IsFailure)
            {
                return Result.Failure<Response>(ctx.Error);
            }

            DateTime now = clock.UtcNow;
            DateOnly date = DateOnly.FromDateTime(now);
            int staffId = currentStaff.StaffAccountId;
            string code = await CashDocumentFactory.NextCodeAsync(db, DocumentDirection.Payment, date, ct);

            var document = new Document
            {
                Code = code,
                DocumentTypeId = ctx.Value.Type.Id,
                Direction = DocumentDirection.Payment,
                DocumentDate = date,
                Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
                Status = DocumentStatus.Active,
                CreatedAt = now,
                UpdatedAt = now
            };
            db.Documents.Add(document);
            await db.SaveChangesAsync(ct);

            var payment = new Payment
            {
                DocumentId = document.Id,
                CashDrawerSessionId = ctx.Value.CashDrawerSessionId,
                CounterId = request.CounterId,
                Amount = request.Amount,
                PayeeName = string.IsNullOrWhiteSpace(request.PartyName) ? null : request.PartyName.Trim(),
                CreatedAt = now
            };
            db.Payments.Add(payment);

            StaffAccount staff = await db.StaffAccounts.FirstAsync(x => x.Id == staffId, ct);
            db.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(Document),
                EntityId = document.Id,
                Action = "PAYMENT",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = $"Phiếu chi {code}: {request.Amount:N0}đ ({ctx.Value.Type.Name})"
            });
            await db.SaveChangesAsync(ct);

            return Result.Success(new Response(
                document.Id, code, DocumentDirection.Payment,
                ctx.Value.Type.Id, ctx.Value.Type.Name,
                payment.Amount, payment.PayeeName, document.Description,
                payment.CashDrawerSessionId, payment.CounterId,
                document.Status, now));
        }
    }
}
```

- [ ] **Step 4: Run the test to verify it passes**

Run: `dotnet test tests/Rpom.Application.Tests --filter FullyQualifiedName~CreatePaymentTests`
Expected: PASS.

- [ ] **Step 5: Create the endpoint**

`CreatePaymentEndpoint.cs` — copy `CreateReceiveEndpoint.cs`, change route to `api/cash-documents/payment`, command to `CreatePayment.Command`, permission to `Permissions.CashDocumentCreatePayment`, `.WithName("CreatePayment")`.

- [ ] **Step 6: Build + commit**

Run: `dotnet build`
```bash
git add src/Rpom.Application/CashDocuments/CreatePayment src/Rpom.Api/Endpoints/Cashier/CashDocuments/CreatePaymentEndpoint.cs tests/Rpom.Application.Tests/CashDocuments/CreatePaymentTests.cs
git commit -m "feat: create cash payment voucher"
```

---

## Task 9: VoidCashDocument

**Files:**
- Create: `src/Rpom.Application/CashDocuments/VoidCashDocument/VoidCashDocument.cs`
- Create: `src/Rpom.Api/Endpoints/Cashier/CashDocuments/VoidCashDocumentEndpoint.cs`
- Test: `tests/Rpom.Application.Tests/CashDocuments/VoidCashDocumentTests.cs`

- [ ] **Step 1: Write the failing test**

Add a test class following the same Testcontainer setup. Seed a counter, an OPEN session, a RECEIVE type, and create a receive voucher via `CreateReceive.Handler` first. Then:
```csharp
    [Fact]
    public async Task Void_ActiveVoucher_OpenSession_SetsVoided()
    {
        var created = await new CreateReceive.Handler(_ctx, Staff(), Clock())
            .Handle(new CreateReceive.Command(_counterId, _typeId, 100_000m, null, null), CancellationToken.None);

        var result = await new VoidCashDocument.Handler(_ctx, Staff(), Clock())
            .Handle(new VoidCashDocument.Command(created.Value.DocumentId, "Nhập nhầm"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var doc = await _ctx.Documents.FirstAsync(d => d.Id == created.Value.DocumentId);
        doc.Status.Should().Be(DocumentStatus.Voided);
    }

    [Fact]
    public async Task Void_ClosedSession_Fails()
    {
        var created = await new CreateReceive.Handler(_ctx, Staff(), Clock())
            .Handle(new CreateReceive.Command(_counterId, _typeId, 100_000m, null, null), CancellationToken.None);
        var session = await _ctx.CashDrawerSessions.FirstAsync();
        session.Status = CashDrawerStatus.Closed;
        await _ctx.SaveChangesAsync();

        var result = await new VoidCashDocument.Handler(_ctx, Staff(), Clock())
            .Handle(new VoidCashDocument.Command(created.Value.DocumentId, null), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(CashDocumentErrors.SessionClosed);
    }
```

- [ ] **Step 2: Run to verify it fails**

Run: `dotnet test tests/Rpom.Application.Tests --filter FullyQualifiedName~VoidCashDocumentTests`
Expected: FAIL — `VoidCashDocument` does not exist.

- [ ] **Step 3: Implement the handler**

`VoidCashDocument.cs`:
```csharp
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Domain.Access;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;
using Rpom.Domain.Documents;
using Rpom.Domain.Sales.CashDrawer;

namespace Rpom.Application.CashDocuments.VoidCashDocument;

public static class VoidCashDocument
{
    public sealed record Command(long DocumentId, string? Reason) : ICommand<Response>;

    public sealed record Response(long DocumentId, string Status);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.DocumentId).GreaterThan(0);
            RuleFor(x => x.Reason).MaximumLength(500);
        }
    }

    internal sealed class Handler(
        IDbContext db,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            Document? doc = await db.Documents.FirstOrDefaultAsync(x => x.Id == request.DocumentId, ct);
            if (doc is null)
            {
                return Result.Failure<Response>(CashDocumentErrors.NotFound);
            }
            if (doc.Status == DocumentStatus.Voided)
            {
                return Result.Failure<Response>(CashDocumentErrors.AlreadyVoided);
            }

            // Resolve the voucher's drawer session (from whichever detail exists) and require it OPEN.
            long sessionId = doc.Direction == DocumentDirection.Receive
                ? await db.Receives.Where(r => r.DocumentId == doc.Id).Select(r => r.CashDrawerSessionId).FirstAsync(ct)
                : await db.Payments.Where(p => p.DocumentId == doc.Id).Select(p => p.CashDrawerSessionId).FirstAsync(ct);

            string sessionStatus = await db.CashDrawerSessions
                .Where(s => s.Id == sessionId).Select(s => s.Status).FirstAsync(ct);
            if (sessionStatus != CashDrawerStatus.Open)
            {
                return Result.Failure<Response>(CashDocumentErrors.SessionClosed);
            }

            DateTime now = clock.UtcNow;
            int staffId = currentStaff.StaffAccountId;
            doc.Status = DocumentStatus.Voided;
            doc.UpdatedAt = now;

            StaffAccount staff = await db.StaffAccounts.FirstAsync(x => x.Id == staffId, ct);
            db.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(Document),
                EntityId = doc.Id,
                Action = "VOID",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = $"Huỷ phiếu {doc.Code}"
                          + (string.IsNullOrWhiteSpace(request.Reason) ? "" : $" — {request.Reason.Trim()}")
            });
            await db.SaveChangesAsync(ct);

            return Result.Success(new Response(doc.Id, doc.Status));
        }
    }
}
```

- [ ] **Step 4: Run to verify it passes**

Run: `dotnet test tests/Rpom.Application.Tests --filter FullyQualifiedName~VoidCashDocumentTests`
Expected: PASS.

- [ ] **Step 5: Create the endpoint**

`VoidCashDocumentEndpoint.cs`:
```csharp
using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.CashDocuments.VoidCashDocument;

namespace Rpom.Api.Endpoints.Cashier.CashDocuments;

internal sealed class VoidCashDocumentEndpoint : IEndpoint
{
    public sealed record Request(string? Reason);

    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/cash-documents/{id:long}/void",
            async (long id, Request body, ISender sender) =>
            {
                var result = await sender.Send(new VoidCashDocument.Command(id, body?.Reason));
                return result.MatchOk();
            })
            .RequireAuthorization(Permissions.CashDocumentVoid)
            .WithTags("CashDocuments")
            .WithName("VoidCashDocument");
    }
}
```

- [ ] **Step 6: Build + commit**

Run: `dotnet build`
```bash
git add src/Rpom.Application/CashDocuments/VoidCashDocument src/Rpom.Api/Endpoints/Cashier/CashDocuments/VoidCashDocumentEndpoint.cs tests/Rpom.Application.Tests/CashDocuments/VoidCashDocumentTests.cs
git commit -m "feat: void cash voucher while drawer open"
```

---

## Task 10: ListCashDocuments + GetCashDocument

**Files:**
- Create: `src/Rpom.Application/CashDocuments/ListCashDocuments/ListCashDocuments.cs`
- Create: `src/Rpom.Application/CashDocuments/GetCashDocument/GetCashDocument.cs`
- Create: `src/Rpom.Api/Endpoints/Cashier/CashDocuments/ListCashDocumentsEndpoint.cs`
- Create: `src/Rpom.Api/Endpoints/Cashier/CashDocuments/GetCashDocumentEndpoint.cs`

- [ ] **Step 1: Implement ListCashDocuments query**

`ListCashDocuments.cs`:
```csharp
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Documents;

namespace Rpom.Application.CashDocuments.ListCashDocuments;

public static class ListCashDocuments
{
    public sealed record Query(
        long? CashDrawerSessionId,
        int? CounterId,
        string? Direction,
        DateOnly? FromDate,
        DateOnly? ToDate,
        string? Status) : IQuery<IReadOnlyList<Response>>;

    public sealed record Response(
        long DocumentId,
        string Code,
        string Direction,
        int DocumentTypeId,
        string DocumentTypeName,
        decimal Amount,
        string? PartyName,
        string? Description,
        long CashDrawerSessionId,
        int CounterId,
        string Status,
        DateTime CreatedAt);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, IReadOnlyList<Response>>
    {
        public async Task<Result<IReadOnlyList<Response>>> Handle(Query q, CancellationToken ct)
        {
            // Project each direction from its detail table, then merge + sort in memory.
            IQueryable<Document> docs = db.Documents.AsQueryable();
            if (q.Direction is not null) docs = docs.Where(d => d.Direction == q.Direction);
            if (q.Status is not null) docs = docs.Where(d => d.Status == q.Status);
            if (q.FromDate is not null) docs = docs.Where(d => d.DocumentDate >= q.FromDate);
            if (q.ToDate is not null) docs = docs.Where(d => d.DocumentDate <= q.ToDate);

            var receives = await docs
                .Where(d => d.Direction == DocumentDirection.Receive)
                .Join(db.Receives, d => d.Id, r => r.DocumentId, (d, r) => new Response(
                    d.Id, d.Code, d.Direction, d.DocumentTypeId, d.DocumentType.Name,
                    r.Amount, r.PayerName, d.Description, r.CashDrawerSessionId, r.CounterId,
                    d.Status, d.CreatedAt))
                .Where(x => (q.CashDrawerSessionId == null || x.CashDrawerSessionId == q.CashDrawerSessionId)
                            && (q.CounterId == null || x.CounterId == q.CounterId))
                .ToListAsync(ct);

            var payments = await docs
                .Where(d => d.Direction == DocumentDirection.Payment)
                .Join(db.Payments, d => d.Id, p => p.DocumentId, (d, p) => new Response(
                    d.Id, d.Code, d.Direction, d.DocumentTypeId, d.DocumentType.Name,
                    p.Amount, p.PayeeName, d.Description, p.CashDrawerSessionId, p.CounterId,
                    d.Status, d.CreatedAt))
                .Where(x => (q.CashDrawerSessionId == null || x.CashDrawerSessionId == q.CashDrawerSessionId)
                            && (q.CounterId == null || x.CounterId == q.CounterId))
                .ToListAsync(ct);

            IReadOnlyList<Response> merged = receives
                .Concat(payments)
                .OrderByDescending(x => x.CreatedAt)
                .ToList();
            return Result.Success(merged);
        }
    }
}
```

- [ ] **Step 2: Implement GetCashDocument query**

`GetCashDocument.cs`:
```csharp
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Documents;

namespace Rpom.Application.CashDocuments.GetCashDocument;

public static class GetCashDocument
{
    public sealed record Query(long DocumentId) : IQuery<Response>;

    public sealed record Response(
        long DocumentId,
        string Code,
        string Direction,
        int DocumentTypeId,
        string DocumentTypeName,
        decimal Amount,
        string? PartyName,
        string? Description,
        long CashDrawerSessionId,
        int CounterId,
        string Status,
        DateTime CreatedAt);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query q, CancellationToken ct)
        {
            Document? doc = await db.Documents
                .Include(d => d.DocumentType)
                .FirstOrDefaultAsync(d => d.Id == q.DocumentId, ct);
            if (doc is null)
            {
                return Result.Failure<Response>(CashDocumentErrors.NotFound);
            }

            (decimal Amount, string? Party, long SessionId, int CounterId) detail = doc.Direction == DocumentDirection.Receive
                ? await db.Receives.Where(r => r.DocumentId == doc.Id)
                    .Select(r => new ValueTuple<decimal, string?, long, int>(r.Amount, r.PayerName, r.CashDrawerSessionId, r.CounterId)).FirstAsync(ct)
                : await db.Payments.Where(p => p.DocumentId == doc.Id)
                    .Select(p => new ValueTuple<decimal, string?, long, int>(p.Amount, p.PayeeName, p.CashDrawerSessionId, p.CounterId)).FirstAsync(ct);

            return Result.Success(new Response(
                doc.Id, doc.Code, doc.Direction, doc.DocumentTypeId, doc.DocumentType.Name,
                detail.Amount, detail.Party, doc.Description, detail.SessionId, detail.CounterId,
                doc.Status, doc.CreatedAt));
        }
    }
}
```

- [ ] **Step 3: Create both endpoints**

`ListCashDocumentsEndpoint.cs`:
```csharp
using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.CashDocuments.ListCashDocuments;

namespace Rpom.Api.Endpoints.Cashier.CashDocuments;

internal sealed class ListCashDocumentsEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/cash-documents",
            async (long? cashDrawerSessionId, int? counterId, string? direction,
                   DateOnly? fromDate, DateOnly? toDate, string? status, ISender sender) =>
            {
                var result = await sender.Send(new ListCashDocuments.Query(
                    cashDrawerSessionId, counterId, direction, fromDate, toDate, status));
                return result.MatchOk();
            })
            .RequireAuthorization(Permissions.CashDocumentView)
            .WithTags("CashDocuments")
            .WithName("ListCashDocuments");
    }
}
```

`GetCashDocumentEndpoint.cs`:
```csharp
using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.CashDocuments.GetCashDocument;

namespace Rpom.Api.Endpoints.Cashier.CashDocuments;

internal sealed class GetCashDocumentEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/cash-documents/{id:long}",
            async (long id, ISender sender) =>
            {
                var result = await sender.Send(new GetCashDocument.Query(id));
                return result.MatchOk();
            })
            .RequireAuthorization(Permissions.CashDocumentView)
            .WithTags("CashDocuments")
            .WithName("GetCashDocument");
    }
}
```

- [ ] **Step 4: Build + commit**

Run: `dotnet build`
```bash
git add src/Rpom.Application/CashDocuments/ListCashDocuments src/Rpom.Application/CashDocuments/GetCashDocument src/Rpom.Api/Endpoints/Cashier/CashDocuments/ListCashDocumentsEndpoint.cs src/Rpom.Api/Endpoints/Cashier/CashDocuments/GetCashDocumentEndpoint.cs
git commit -m "feat: list + get cash vouchers"
```

---

## Task 11: GetDocumentTypes lookup

**Files:**
- Create: `src/Rpom.Application/Lookups/GetDocumentTypes/GetDocumentTypes.cs`
- Create: `src/Rpom.Api/Endpoints/System/Lookups/GetDocumentTypesEndpoint.cs`

- [ ] **Step 1: Implement the query**

`GetDocumentTypes.cs`:
```csharp
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;

namespace Rpom.Application.Lookups.GetDocumentTypes;

public static class GetDocumentTypes
{
    public sealed record Query(string? Direction) : IQuery<IReadOnlyList<Response>>;

    public sealed record Response(int Id, string Code, string Name, string Direction);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, IReadOnlyList<Response>>
    {
        public async Task<Result<IReadOnlyList<Response>>> Handle(Query q, CancellationToken ct)
        {
            IReadOnlyList<Response> rows = await db.DocumentTypes
                .Where(t => t.IsActive && (q.Direction == null || t.Direction == q.Direction))
                .OrderBy(t => t.Direction).ThenBy(t => t.Name)
                .Select(t => new Response(t.Id, t.Code, t.Name, t.Direction))
                .ToListAsync(ct);
            return Result.Success(rows);
        }
    }
}
```

- [ ] **Step 2: Create the endpoint**

`GetDocumentTypesEndpoint.cs` — model on `GetDenominationsEndpoint.cs`:
```csharp
using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Lookups.GetDocumentTypes;

namespace Rpom.Api.Endpoints.System.Lookups;

internal sealed class GetDocumentTypesEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/lookups/document-types",
            async (string? direction, ISender sender) =>
            {
                var result = await sender.Send(new GetDocumentTypes.Query(direction));
                return result.MatchOk();
            })
            .RequireAuthorization()
            .WithTags("Lookups")
            .WithName("GetDocumentTypes");
    }
}
```

- [ ] **Step 3: Build + commit**

Run: `dotnet build`
```bash
git add src/Rpom.Application/Lookups/GetDocumentTypes src/Rpom.Api/Endpoints/System/Lookups/GetDocumentTypesEndpoint.cs
git commit -m "feat: document types lookup endpoint"
```

---

## Task 12: Variance formula in CloseCashDrawer

**Files:**
- Modify: `src/Rpom.Application/CashDrawers/CloseCashDrawer/CloseCashDrawer.cs`
- Test: `tests/Rpom.Application.Tests/CashDocuments/CloseCashDrawerWithVouchersTests.cs`

- [ ] **Step 1: Write the failing test**

Seed counter + OPEN session (opening 1,000,000) + a RECEIVE type + a PAYMENT type. Create one receive (200,000) and one payment (50,000) via their handlers. No cash sales. Then close the drawer with an actual count equal to expected and assert variance = 0:
```csharp
    [Fact]
    public async Task Close_WithVouchers_ExpectedIncludesReceiveMinusPayment()
    {
        await new CreateReceive.Handler(_ctx, Staff(), Clock())
            .Handle(new CreateReceive.Command(_counterId, _receiveTypeId, 200_000m, null, null), CancellationToken.None);
        await new CreatePayment.Handler(_ctx, Staff(), Clock())
            .Handle(new CreatePayment.Command(_counterId, _payTypeId, 50_000m, null, null), CancellationToken.None);

        // expected = 1,000,000 opening + 0 cash revenue + 200,000 - 50,000 = 1,150,000
        // Provide closing counts summing to 1,150,000 (e.g. denominations) and assert Variance == 0.
        var result = await new CloseCashDrawer.Handler(_ctx, Staff(), Clock())
            .Handle(new CloseCashDrawer.Command(_sessionId, ClosingCountsFor(1_150_000m), null), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.ExpectedClosingCash.Should().Be(1_150_000m);
        result.Value.Variance.Should().Be(0m);
    }
```
Provide a `ClosingCountsFor(decimal total)` helper that builds `CloseCashDrawer.CashCountInput` rows from seeded denominations summing to `total` (seed the 9 VND denominations in `SeedAsync`).

- [ ] **Step 2: Run to verify it fails**

Run: `dotnet test tests/Rpom.Application.Tests --filter FullyQualifiedName~CloseCashDrawerWithVouchersTests`
Expected: FAIL — expected is 1,000,000 (vouchers not yet included).

- [ ] **Step 3: Modify the handler**

In `CloseCashDrawer.cs`, after the existing `cashNet` computation (around line 123-131), add voucher sums and fold them into `expected`. Add `using Rpom.Domain.Documents;` at the top. Replace the `decimal expected = entity.OpeningCash + cashNet;` line with:
```csharp
            decimal receiveNet = await dbContext.Receives
                .Where(r => r.CashDrawerSessionId == entity.Id && r.Document.Status == DocumentStatus.Active)
                .SumAsync(r => (decimal?)r.Amount, ct) ?? 0m;

            decimal paymentNet = await dbContext.Payments
                .Where(p => p.CashDrawerSessionId == entity.Id && p.Document.Status == DocumentStatus.Active)
                .SumAsync(p => (decimal?)p.Amount, ct) ?? 0m;

            decimal expected = entity.OpeningCash + cashNet + receiveNet - paymentNet;
```

- [ ] **Step 4: Run to verify it passes**

Run: `dotnet test tests/Rpom.Application.Tests --filter FullyQualifiedName~CloseCashDrawerWithVouchersTests`
Expected: PASS.

- [ ] **Step 5: Run the full CloseCashDrawer suite to check no regression**

Run: `dotnet test tests/Rpom.Application.Tests --filter FullyQualifiedName~CloseCashDrawer`
Expected: PASS.

- [ ] **Step 6: Commit**

```bash
git add src/Rpom.Application/CashDrawers/CloseCashDrawer/CloseCashDrawer.cs tests/Rpom.Application.Tests/CashDocuments/CloseCashDrawerWithVouchersTests.cs
git commit -m "feat: include cash vouchers in drawer variance"
```

---

## Task 13: Shift Report totals

**Files:**
- Modify: `src/Rpom.Application/Reports/ShiftReport/ShiftReport.cs`

- [ ] **Step 1: Extend the Response record**

Add two fields to `ShiftReport.Response` after `QrRevenue`:
```csharp
        decimal QrRevenue,
        decimal TotalReceive,
        decimal TotalPayment);
```

- [ ] **Step 2: Compute per-session voucher totals in the handler loop**

Add `using Rpom.Domain.Documents;` at the top. Inside the `foreach (var s in sessions)` loop, before building the `Response`, compute:
```csharp
                decimal totalReceive = await db.Receives
                    .Where(r => r.CashDrawerSessionId == s.Id && r.Document.Status == DocumentStatus.Active)
                    .SumAsync(r => (decimal?)r.Amount, ct) ?? 0m;
                decimal totalPayment = await db.Payments
                    .Where(p => p.CashDrawerSessionId == s.Id && p.Document.Status == DocumentStatus.Active)
                    .SumAsync(p => (decimal?)p.Amount, ct) ?? 0m;
```
Then add `totalReceive, totalPayment` as the last two arguments of the `new Response(...)`.

- [ ] **Step 3: Build**

Run: `dotnet build`
Expected: Build succeeded.

- [ ] **Step 4: Commit**

```bash
git add src/Rpom.Application/Reports/ShiftReport/ShiftReport.cs
git commit -m "feat: shift report includes voucher receive/payment totals"
```

---

## Task 14: Documentation

**Files:**
- Modify: `~/CapstoneProject/docs/07-features/07-shift-cash-drawer.md`
- Modify: `CHANGES.md` (repo root)

- [ ] **Step 1: Update the feature doc**

In `07-shift-cash-drawer.md`, add a new section "Cash Vouchers (Receive / Payment)" describing: the `Document` / `DocumentType` / `Receive` / `Payment` tables, the create/void/list endpoints and permissions, the updated Variance formula (`Expected = OpeningCash + cashRevenue + ΣReceive − ΣPayment`), and the ShiftReport `TotalReceive`/`TotalPayment` fields. Reference `file:line` for the modified `CloseCashDrawer` variance block. Note the deferred Owner CRUD for `DocumentType`.

- [ ] **Step 2: Append to CHANGES.md**

Add a dated entry summarizing the cash voucher feature (new aggregate, variance change, shift report change).

- [ ] **Step 3: Run the full test suite**

Run: `dotnet test`
Expected: All tests pass.

- [ ] **Step 4: Commit**

```bash
git add "docs/07-features/07-shift-cash-drawer.md" CHANGES.md
git commit -m "docs: document cash receive/payment vouchers"
```

---

## Self-Review Notes

- **Spec coverage:** §3 entities → Tasks 1-2; §3.5 seed → Task 5; §4 endpoints → Tasks 7-11; §5 flows → Tasks 7-9; §6 variance + report → Tasks 12-13; §7 permissions → Task 6; §9 errors → Task 1. **Deferred:** §4 DocumentType admin CRUD (Owner) — noted as Phase 2 (mirrors Shift CRUD; v1 runs on seeded types).
- **Naming consistency:** `CashDocumentFactory.ResolveAsync` / `NextCodeAsync`, `DocumentDirection.Receive/Payment`, `DocumentStatus.Active/Voided`, `CashDocumentErrors.*` used identically across all tasks.
- **Prefix/code:** `PT` (receive) / `PC` (payment), seq per `(Direction, DocumentDate)` — matches spec §5.3 and the unique `Code` index.
```
