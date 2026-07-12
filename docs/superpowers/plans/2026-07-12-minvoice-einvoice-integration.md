# MInvoice E-Invoice Integration — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Auto-issue VAT e-invoices for closed tickets through MInvoice (cash-register model), published asynchronously by a self-healing Quartz worker after a configurable grace window, with manual publish/cancel and tax-code lookup via QuickMasterAPI.

**Architecture:** Extend the existing 1:1 `EInvoice` entity with a status lifecycle. `CloseTicket` creates a `PENDING` row. A Quartz worker (`EInvoicePublishJob`) sends a MediatR command each tick that publishes due rows and reconciles stuck ones via a shared `IEInvoicePublishService`, which calls `IEInvoiceGateway` (→ `MInvoiceGateway`). Tax-code lookup is a separate `ITaxCodeLookup` (→ `QuickMasterTaxCodeLookup`). All operational settings live in `ConfigValue`.

**Tech Stack:** ASP.NET Core 10, EF Core + Postgres (snake_case), MediatR CQRS, FluentValidation, Quartz, typed `HttpClient`, xUnit + FluentAssertions (match existing tests).

**Spec:** `docs/superpowers/specs/2026-07-11-minvoice-einvoice-integration-design.md`

**Branch:** `feature/einvoice-minvoice` (already created).

---

## Shared contracts (defined across tasks — names are authoritative)

- Domain: `EInvoiceStatus` = { `Pending`,`Publishing`,`Published`,`Failed`,`Cancelled` } · `EInvoiceBuyerType` = { `Individual`,`Company` }.
- Abstraction records (Task 5): `EInvoicePublishRequest`, `EInvoiceLineData`, `EInvoicePublishResult`, `EInvoiceStatusResult`, `TaxpayerInfo`.
- Services: `IEInvoiceGateway` (Task 5) → `MInvoiceGateway` (Task 8); `ITaxCodeLookup` (Task 5) → `QuickMasterTaxCodeLookup` (Task 9); `IEInvoicePublishService` (Task 11).
- Config reader: `IEInvoiceConfig` (Task 8) wrapping `IConfigValueService`.

## File map

| File | Responsibility |
|---|---|
| `Rpom.Domain/Sales/EInvoiceStatus.cs`, `EInvoiceBuyerType.cs` | status/buyer-type constants |
| `Rpom.Domain/Sales/EInvoice.cs` | + lifecycle fields |
| `Rpom.Domain/Sales/EInvoiceErrors.cs` | domain errors |
| `Rpom.Infrastructure/Database/Configurations/Sales/EInvoiceConfiguration.cs` | EF mapping for new fields |
| `Rpom.Application/Configuration/ConfigCodes.cs` + `ConfigValueSeeder.cs` | config catalog + defaults |
| `Rpom.Application/Access/Permissions.cs` + `AccessSeeder.cs` | permissions |
| `Rpom.Application/Abstraction/EInvoice/*` | gateway + lookup + publish-service interfaces + records |
| `Rpom.Application/EInvoice/EInvoicePayloadBuilder.cs`, `MInvoiceStatusMapper.cs` | pure mapping logic |
| `Rpom.Application/EInvoice/PublishEInvoice/EInvoicePublishService.cs` | publish-one orchestration |
| `Rpom.Application/EInvoice/ProcessPendingEInvoices/*` | worker command |
| `Rpom.Application/EInvoice/<UseCase>/*` | lookup / update-buyer / publish-now / cancel / get-status |
| `Rpom.Infrastructure/EInvoice/*` | `MInvoiceGateway`, `QuickMasterTaxCodeLookup`, `EInvoiceConfig`, `EInvoicePublishJob`, `ConfigureEInvoicePublishJob` |
| `Rpom.Api/Endpoints/Cashier/EInvoice/*` | HTTP endpoints |

---

## Task 1: Domain — status constants, buyer type, errors, entity fields

**Files:**
- Create: `src/Rpom.Domain/Sales/EInvoiceStatus.cs`
- Create: `src/Rpom.Domain/Sales/EInvoiceBuyerType.cs`
- Create: `src/Rpom.Domain/Sales/EInvoiceErrors.cs`
- Modify: `src/Rpom.Domain/Sales/EInvoice.cs`
- Test: `tests/Rpom.Domain.UnitTests/Sales/EInvoiceTests.cs`

- [ ] **Step 1: Write the failing test**

```csharp
// tests/Rpom.Domain.UnitTests/Sales/EInvoiceTests.cs
using FluentAssertions;
using Rpom.Domain.Sales;
using Xunit;

namespace Rpom.Domain.UnitTests.Sales;

public class EInvoiceTests
{
    [Fact]
    public void NewEInvoice_defaults_are_pending_individual_zero_retry()
    {
        var e = new EInvoice { TicketId = 1, CustomerName = "Khách lẻ" };

        e.Status.Should().Be(EInvoiceStatus.Pending);
        e.BuyerType.Should().Be(EInvoiceBuyerType.Individual);
        e.RetryCount.Should().Be(0);
    }

    [Fact]
    public void Statuses_are_the_expected_closed_set()
    {
        EInvoiceStatus.All.Should().BeEquivalentTo(new[]
        {
            "PENDING", "PUBLISHING", "PUBLISHED", "FAILED", "CANCELLED"
        });
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/Rpom.Domain.UnitTests --filter EInvoiceTests`
Expected: FAIL — `EInvoiceStatus` / defaults not defined (compile error).

- [ ] **Step 3: Create constants + errors**

```csharp
// src/Rpom.Domain/Sales/EInvoiceStatus.cs
namespace Rpom.Domain.Sales;

/// <summary>Lifecycle of a VAT e-invoice request. Stored as varchar(20).</summary>
public static class EInvoiceStatus
{
    public const string Pending = "PENDING";        // created at close; editable
    public const string Publishing = "PUBLISHING";  // worker/manual sent to MInvoice
    public const string Published = "PUBLISHED";     // trang_thai=4, has MCQT; locked
    public const string Failed = "FAILED";           // trang_thai=5 / error; retryable
    public const string Cancelled = "CANCELLED";     // voided

    public static readonly IReadOnlyList<string> All =
        new[] { Pending, Publishing, Published, Failed, Cancelled };
}
```

```csharp
// src/Rpom.Domain/Sales/EInvoiceBuyerType.cs
namespace Rpom.Domain.Sales;

public static class EInvoiceBuyerType
{
    public const string Individual = "INDIVIDUAL"; // no tax code (walk-in / person)
    public const string Company = "COMPANY";       // has tax code
}
```

```csharp
// src/Rpom.Domain/Sales/EInvoiceErrors.cs
using Rpom.Domain.Common;

namespace Rpom.Domain.Sales;

public static class EInvoiceErrors
{
    public static readonly Error NotFound = Error.NotFound(
        "EInvoice.NotFound", "E-invoice request not found for this ticket.");

    public static readonly Error NotConfigured = Error.Problem(
        "EInvoice.NotConfigured", "E-invoice integration is not configured or disabled.");

    public static readonly Error AlreadyPublished = Error.Conflict(
        "EInvoice.AlreadyPublished", "Invoice already published — buyer info can no longer be changed.");

    public static readonly Error BuyerNotEditable = Error.Conflict(
        "EInvoice.BuyerNotEditable", "Buyer info can only be edited while status is PENDING or FAILED.");

    public static readonly Error PublishFailed = Error.Problem(
        "EInvoice.PublishFailed", "MInvoice rejected the invoice.");

    public static readonly Error CancelNotAllowed = Error.Conflict(
        "EInvoice.CancelNotAllowed", "Only PENDING or PUBLISHED invoices can be cancelled.");

    public static readonly Error LookupUnavailable = Error.Problem(
        "EInvoice.LookupUnavailable", "Tax-code lookup service is unavailable.");

    public static readonly Error LookupFailed = Error.NotFound(
        "EInvoice.LookupFailed", "No taxpayer found for that tax code.");
}
```

- [ ] **Step 4: Add fields to `EInvoice`**

Add to `src/Rpom.Domain/Sales/EInvoice.cs` (inside the class, keep existing members):

```csharp
    public string Status { get; set; } = EInvoiceStatus.Pending;
    public string BuyerType { get; set; } = EInvoiceBuyerType.Individual;

    public string? PhoneNumber { get; set; }   // buyerTel (máy tính tiền)
    public string? Cccd { get; set; }           // buyerIdentityCard (máy tính tiền)

    /// <summary>= ClosedAt + publish_delay_minutes. Worker publishes when now >= this.</summary>
    public DateTime? ScheduledPublishAt { get; set; }

    public string? Mcqt { get; set; }           // mã cơ quan thuế (23 chars)
    public string? LookupCode { get; set; }     // sobaomat / mã tra cứu
    public string? InvoiceGuid { get; set; }    // hoadon68_id
    public string? InvoiceSeries { get; set; }  // ký hiệu snapshot
    public int? InvoiceNumber { get; set; }     // shdon

    public int RetryCount { get; set; }
    public string? LastError { get; set; }
    public DateTime? PublishedAt { get; set; }

    /// <summary>Optimistic concurrency (worker vs manual button). EF IsConcurrencyToken.</summary>
    public int Version { get; set; }
```

- [ ] **Step 5: Run test to verify it passes**

Run: `dotnet test tests/Rpom.Domain.UnitTests --filter EInvoiceTests`
Expected: PASS

- [ ] **Step 6: Commit**

```bash
git add src/Rpom.Domain/Sales/EInvoice*.cs tests/Rpom.Domain.UnitTests/Sales/EInvoiceTests.cs
git commit -m "feat(einvoice): add status lifecycle fields, buyer type, errors"
```

---

## Task 2: EF mapping + migration

**Files:**
- Modify: `src/Rpom.Infrastructure/Database/Configurations/Sales/EInvoiceConfiguration.cs`
- Create (generated): migration under `src/Rpom.Infrastructure/Database/Migrations/`

- [ ] **Step 1: Extend EF configuration**

Append inside `Configure(...)` in `EInvoiceConfiguration.cs` (keep existing lines):

```csharp
        builder.Property(x => x.Status).IsRequired().HasMaxLength(20);
        builder.Property(x => x.BuyerType).IsRequired().HasMaxLength(20);
        builder.Property(x => x.PhoneNumber).HasMaxLength(20);
        builder.Property(x => x.Cccd).HasMaxLength(20);
        builder.Property(x => x.Mcqt).HasMaxLength(30);
        builder.Property(x => x.LookupCode).HasMaxLength(20);
        builder.Property(x => x.InvoiceGuid).HasMaxLength(40);
        builder.Property(x => x.InvoiceSeries).HasMaxLength(10);
        builder.Property(x => x.LastError).HasMaxLength(500);
        builder.Property(x => x.Version).IsConcurrencyToken();

        builder.HasIndex(x => new { x.Status, x.ScheduledPublishAt });
```

- [ ] **Step 2: Create the migration**

Run:
```bash
dotnet ef migrations add AddEInvoiceLifecycle \
  --project src/Rpom.Infrastructure --startup-project src/Rpom.Api
```
Expected: a new migration file is generated.

- [ ] **Step 3: Review the migration**

Open the generated `*_AddEInvoiceLifecycle.cs`. Verify: new columns are `AddColumn` (nullable, or NOT NULL with sensible default for `status`/`buyer_type`/`retry_count`/`version`). If `status`/`buyer_type` are NOT NULL, confirm a default is applied for any existing rows (there are none in a fresh DB, but keep `defaultValue: "PENDING"` / `"INDIVIDUAL"` / `0`).

- [ ] **Step 4: Build + apply locally**

Run:
```bash
dotnet build
dotnet ef database update --project src/Rpom.Infrastructure --startup-project src/Rpom.Api
```
Expected: build succeeds, migration applies with no error.

- [ ] **Step 5: Commit**

```bash
git add src/Rpom.Infrastructure/Database/Configurations/Sales/EInvoiceConfiguration.cs \
        src/Rpom.Infrastructure/Database/Migrations/
git commit -m "feat(einvoice): EF mapping + migration for lifecycle fields"
```

---

## Task 3: Config codes + seeded defaults

**Files:**
- Modify: `src/Rpom.Application/Configuration/ConfigCodes.cs`
- Modify: `src/Rpom.Infrastructure/Database/Seeding/ConfigValueSeeder.cs`

- [ ] **Step 1: Add config code constants**

Append to `ConfigCodes` class:

```csharp
    // ============ E-Invoice (MInvoice) ============
    public const string EInvoiceEnabled = "einvoice.enabled";
    public const string EInvoiceMInvoiceBaseUrl = "einvoice.minvoice_base_url";
    public const string EInvoiceUsername = "einvoice.username";
    public const string EInvoicePassword = "einvoice.password";
    public const string EInvoiceMaDvcs = "einvoice.ma_dvcs";
    public const string EInvoiceSeries = "einvoice.invoice_series";
    public const string EInvoicePaymentMethodName = "einvoice.payment_method_name";
    public const string EInvoicePublishDelayMinutes = "einvoice.publish_delay_minutes";
    public const string EInvoiceMaxRetry = "einvoice.max_retry";
    public const string EInvoicePollIntervalSeconds = "einvoice.poll_interval_seconds";
    public const string EInvoiceTaxLookupQuickMasterUrl = "einvoice.taxlookup_quickmaster_url";
    public const string EInvoiceTaxLookupApiKey = "einvoice.taxlookup_api_key";
```

- [ ] **Step 2: Add seed defaults**

In `ConfigValueSeeder.SeedAsync`, add these entries to the `defaults` array (after the existing groups):

```csharp
            // ----- E-Invoice (MInvoice) -----
            (ConfigCodes.EInvoiceEnabled, "false", ConfigValueType.Bool, "Bật auto-issue hóa đơn điện tử khi đóng bill"),
            (ConfigCodes.EInvoiceMInvoiceBaseUrl, "https://0106026495-999.minvoice.site", ConfigValueType.Text, "Host MInvoice (test tenant)"),
            (ConfigCodes.EInvoiceUsername, "", ConfigValueType.Text, "Tài khoản API MInvoice"),
            (ConfigCodes.EInvoicePassword, "", ConfigValueType.Text, "Mật khẩu API MInvoice"),
            (ConfigCodes.EInvoiceMaDvcs, "VP", ConfigValueType.Text, "Mã đơn vị cơ sở MInvoice"),
            (ConfigCodes.EInvoiceSeries, "", ConfigValueType.Text, "Ký hiệu hóa đơn máy tính tiền (vd 1C25MYY)"),
            (ConfigCodes.EInvoicePaymentMethodName, "TM/CK", ConfigValueType.Text, "Hình thức thanh toán mặc định trên hóa đơn"),
            (ConfigCodes.EInvoicePublishDelayMinutes, "5", ConfigValueType.Number, "Số phút chờ sau khi đóng bill rồi mới phát hành (grace window)"),
            (ConfigCodes.EInvoiceMaxRetry, "5", ConfigValueType.Number, "Số lần worker retry khi phát hành lỗi"),
            (ConfigCodes.EInvoicePollIntervalSeconds, "15", ConfigValueType.Number, "Chu kỳ worker quét (giây)"),
            (ConfigCodes.EInvoiceTaxLookupQuickMasterUrl, "", ConfigValueType.Text, "Link QuickMasterAPI để tra cứu MST"),
            (ConfigCodes.EInvoiceTaxLookupApiKey, "", ConfigValueType.Text, "Key auth sang QuickMasterAPI (nếu cần)"),
```

- [ ] **Step 3: Build + run seeder (smoke)**

Run: `dotnet build`
Then start the API once (`dotnet run --project src/Rpom.Api`) or run the seeder path; verify no exception. Stop it.
Expected: 12 new `config_value` rows exist:
```bash
# optional psql check
# select code from config_value where code like 'einvoice.%';
```

- [ ] **Step 4: Commit**

```bash
git add src/Rpom.Application/Configuration/ConfigCodes.cs \
        src/Rpom.Infrastructure/Database/Seeding/ConfigValueSeeder.cs
git commit -m "feat(einvoice): add ConfigValue codes + seeded defaults"
```

---

## Task 4: Permissions + seeding

**Files:**
- Modify: `src/Rpom.Application/Access/Permissions.cs`
- Modify: `src/Rpom.Infrastructure/Database/Seeding/AccessSeeder.cs`

- [ ] **Step 1: Add permission constants**

Append to `Permissions` class:

```csharp
    // ============ E-Invoice (Cashier) ============
    public const string EInvoiceView = "einvoice:view";
    public const string EInvoiceUpdateBuyer = "einvoice:update_buyer";
    public const string EInvoicePublish = "einvoice:publish";
    public const string EInvoiceCancel = "einvoice:cancel";
```

- [ ] **Step 2: Seed the permission rows**

In `AccessSeeder`, locate the list where cashier/payment permissions are seeded (search for `Permissions.PaymentCash`). Add rows with the SAME `PermissionGroup` used for cashier payment permissions (copy the exact group value used by `PaymentCash`). For each of the 4 new codes add a row, e.g.:

```csharp
        // E-Invoice (same group as cashier payment permissions)
        new(Permissions.EInvoiceView, "Xem hóa đơn điện tử", <cashierGroup>),
        new(Permissions.EInvoiceUpdateBuyer, "Sửa người mua trên HĐĐT", <cashierGroup>),
        new(Permissions.EInvoicePublish, "Phát hành HĐĐT thủ công", <cashierGroup>),
        new(Permissions.EInvoiceCancel, "Hủy HĐĐT", <cashierGroup>),
```
Replace `<cashierGroup>` and the row constructor shape to match the existing rows exactly (do not invent a new shape — mirror the line above `PaymentCash`).

- [ ] **Step 3: Build + smoke seed**

Run: `dotnet build` then start API once so `AccessSeeder` runs; verify no exception and the 4 permissions exist.

- [ ] **Step 4: Commit**

```bash
git add src/Rpom.Application/Access/Permissions.cs \
        src/Rpom.Infrastructure/Database/Seeding/AccessSeeder.cs
git commit -m "feat(einvoice): add cashier e-invoice permissions"
```

---

## Task 5: Gateway + lookup abstractions and records

**Files:**
- Create: `src/Rpom.Application/Abstraction/EInvoice/IEInvoiceGateway.cs`
- Create: `src/Rpom.Application/Abstraction/EInvoice/ITaxCodeLookup.cs`

- [ ] **Step 1: Define gateway interface + records**

```csharp
// src/Rpom.Application/Abstraction/EInvoice/IEInvoiceGateway.cs
using Rpom.Domain.Common;

namespace Rpom.Application.Abstraction.EInvoice;

/// <summary>Talks to the MInvoice VAN. All calls are provider-specific but expressed
/// through neutral request/result records so the rest of the app never sees MInvoice JSON.</summary>
public interface IEInvoiceGateway
{
    Task<EInvoicePublishResult> PublishAsync(EInvoicePublishRequest request, CancellationToken ct);

    /// <summary>Reconcile: query current MInvoice state for an already-submitted invoice.</summary>
    Task<EInvoicePublishResult> GetStatusAsync(string series, int number, string keyApi, CancellationToken ct);

    Task<Result> CancelAsync(string invoiceGuid, CancellationToken ct);

    Task<Result<byte[]>> GetPdfAsync(string invoiceGuid, string keyApi, CancellationToken ct);
}

/// <summary>Neutral publish request built from a ticket snapshot.</summary>
public sealed record EInvoicePublishRequest(
    string Series,
    DateOnly IssuedDate,
    string PaymentMethodName,
    string BuyerType,                 // EInvoiceBuyerType.*
    string? BuyerDisplayName,         // individual
    string? BuyerLegalName,           // company
    string? BuyerTaxCode,             // company
    string? BuyerAddress,             // company
    string? BuyerEmail,
    string? BuyerPhone,
    string? BuyerCccd,
    decimal AmountWithoutVat,
    decimal VatAmount,
    decimal TotalAmount,
    decimal DiscountAmount,
    string KeyApi,                    // idempotency = EInvoice ticket id
    IReadOnlyList<EInvoiceLineData> Lines);

public sealed record EInvoiceLineData(
    int Ordinal,
    string ItemCode,
    string ItemName,
    string UnitName,
    decimal Quantity,
    decimal UnitPrice,
    decimal DiscountAmount,
    decimal AmountWithoutVat,
    string TaxRateCode,               // "10" | "8" | "5" | "0" | "-1" | "-2"
    decimal VatAmount,
    decimal TotalAmount);

/// <summary>Outcome of publish or status query, already normalized.</summary>
public sealed record EInvoicePublishResult(
    bool Ok,
    string MappedStatus,              // EInvoiceStatus.* (Published/Failed/Publishing/Cancelled)
    string? Mcqt,
    string? LookupCode,
    string? InvoiceGuid,
    int? InvoiceNumber,
    string? ErrorCode,
    string? ErrorMessage);
```

- [ ] **Step 2: Define lookup interface + record**

```csharp
// src/Rpom.Application/Abstraction/EInvoice/ITaxCodeLookup.cs
using Rpom.Domain.Common;

namespace Rpom.Application.Abstraction.EInvoice;

/// <summary>Looks up a company by tax code. Routed through QuickMasterAPI (whitelisted IP).</summary>
public interface ITaxCodeLookup
{
    Task<Result<TaxpayerInfo>> LookupAsync(string taxCode, CancellationToken ct);
}

public sealed record TaxpayerInfo(string TaxCode, string CompanyName, string Address);
```

- [ ] **Step 3: Build**

Run: `dotnet build`
Expected: PASS (interfaces compile).

- [ ] **Step 4: Commit**

```bash
git add src/Rpom.Application/Abstraction/EInvoice/
git commit -m "feat(einvoice): gateway + tax-code-lookup abstractions"
```

---

## Task 6: Payload builder (pure) + tests

**Files:**
- Create: `src/Rpom.Application/EInvoice/EInvoicePayloadBuilder.cs`
- Test: `tests/Rpom.Application.UnitTests/EInvoice/EInvoicePayloadBuilderTests.cs`

- [ ] **Step 1: Write the failing test**

```csharp
// tests/Rpom.Application.UnitTests/EInvoice/EInvoicePayloadBuilderTests.cs
using FluentAssertions;
using Rpom.Application.EInvoice;
using Rpom.Domain.Sales;
using Xunit;

namespace Rpom.Application.UnitTests.EInvoice;

public class EInvoicePayloadBuilderTests
{
    private static (EInvoice, TicketInvoice, List<TicketInvoiceLine>) Sample(string? taxCode)
    {
        var einv = new EInvoice
        {
            TicketId = 42, CustomerName = "Nguyễn Văn A",
            TaxCode = taxCode, Address = taxCode is null ? null : "Hà Nội",
            BuyerType = taxCode is null ? EInvoiceBuyerType.Individual : EInvoiceBuyerType.Company,
        };
        var snap = new TicketInvoice
        {
            TicketId = 42, TotalAmount = 129600, VatAmount = 9600,
            Subtotal = 120000, DiscountAmount = 0,
        };
        var lines = new List<TicketInvoiceLine>
        {
            new() { ItemCode = "HH001", ItemName = "Phở", UomName = "Phần",
                Quantity = 1, UnitPrice = 120000, TotalDiscount = 0,
                LineSubtotal = 120000, VatPercent = 8, VatAmount = 9600,
                TotalAmount = 129600, DisplayOrder = 1 }
        };
        return (einv, snap, lines);
    }

    [Fact]
    public void Company_buyer_maps_legal_name_and_taxcode()
    {
        var (einv, snap, lines) = Sample("0106026495");
        var req = EInvoicePayloadBuilder.Build(einv, snap, lines, series: "1C25MYY", paymentMethod: "TM/CK");

        req.BuyerType.Should().Be(EInvoiceBuyerType.Company);
        req.BuyerLegalName.Should().Be("Nguyễn Văn A");
        req.BuyerTaxCode.Should().Be("0106026495");
        req.BuyerDisplayName.Should().BeNull();
        req.KeyApi.Should().Be("42");
        req.Series.Should().Be("1C25MYY");
    }

    [Fact]
    public void Individual_buyer_maps_display_name_only()
    {
        var (einv, snap, lines) = Sample(null);
        var req = EInvoicePayloadBuilder.Build(einv, snap, lines, "1C25MYY", "TM/CK");

        req.BuyerType.Should().Be(EInvoiceBuyerType.Individual);
        req.BuyerDisplayName.Should().Be("Nguyễn Văn A");
        req.BuyerLegalName.Should().BeNull();
        req.BuyerTaxCode.Should().BeNull();
    }

    [Fact]
    public void Line_taxrate_maps_vat_percent_to_string_code()
    {
        var (einv, snap, lines) = Sample(null);
        var req = EInvoicePayloadBuilder.Build(einv, snap, lines, "1C25MYY", "TM/CK");

        req.Lines.Should().HaveCount(1);
        req.Lines[0].TaxRateCode.Should().Be("8");
        req.Lines[0].Ordinal.Should().Be(1);
        req.Lines[0].AmountWithoutVat.Should().Be(120000);
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/Rpom.Application.UnitTests --filter EInvoicePayloadBuilderTests`
Expected: FAIL — `EInvoicePayloadBuilder` not defined.

- [ ] **Step 3: Implement the builder**

```csharp
// src/Rpom.Application/EInvoice/EInvoicePayloadBuilder.cs
using System.Globalization;
using Rpom.Application.Abstraction.EInvoice;
using Rpom.Domain.Sales;

namespace Rpom.Application.EInvoice;

/// <summary>Pure mapping: EInvoice + immutable TicketInvoice snapshot → neutral publish request.
/// Buyer classification: has tax code ⇒ COMPANY (legal name + tax code + address),
/// else INDIVIDUAL (display name only).</summary>
public static class EInvoicePayloadBuilder
{
    public static EInvoicePublishRequest Build(
        EInvoice einvoice,
        TicketInvoice snapshot,
        IReadOnlyList<TicketInvoiceLine> lines,
        string series,
        string paymentMethod)
    {
        bool isCompany = einvoice.BuyerType == EInvoiceBuyerType.Company;

        var mappedLines = lines
            .OrderBy(l => l.DisplayOrder)
            .Select((l, i) => new EInvoiceLineData(
                Ordinal: i + 1,
                ItemCode: l.ItemCode,
                ItemName: l.ItemName,
                UnitName: l.UomName,
                Quantity: l.Quantity,
                UnitPrice: l.UnitPrice,
                DiscountAmount: l.TotalDiscount,
                AmountWithoutVat: l.LineSubtotal - l.TotalDiscount,
                TaxRateCode: MapTaxRate(l.VatPercent),
                VatAmount: l.VatAmount,
                TotalAmount: l.TotalAmount))
            .ToList();

        return new EInvoicePublishRequest(
            Series: series,
            IssuedDate: DateOnly.FromDateTime(snapshot.ClosedAt),
            PaymentMethodName: paymentMethod,
            BuyerType: einvoice.BuyerType,
            BuyerDisplayName: isCompany ? null : einvoice.CustomerName,
            BuyerLegalName: isCompany ? einvoice.CustomerName : null,
            BuyerTaxCode: isCompany ? einvoice.TaxCode : null,
            BuyerAddress: isCompany ? einvoice.Address : null,
            BuyerEmail: einvoice.Email,
            BuyerPhone: einvoice.PhoneNumber,
            BuyerCccd: einvoice.Cccd,
            AmountWithoutVat: snapshot.Subtotal - snapshot.DiscountAmount,
            VatAmount: snapshot.VatAmount,
            TotalAmount: snapshot.TotalAmount,
            DiscountAmount: snapshot.DiscountAmount,
            KeyApi: einvoice.TicketId.ToString(CultureInfo.InvariantCulture),
            Lines: mappedLines);
    }

    /// <summary>VAT percent → MInvoice ma_thue code. 0 stays "0"; negatives reserved for
    /// không chịu thuế (-1) / không kê khai (-2) — not produced here, standard rates only.</summary>
    private static string MapTaxRate(decimal vatPercent) =>
        ((int)Math.Round(vatPercent, MidpointRounding.AwayFromZero))
            .ToString(CultureInfo.InvariantCulture);
}
```

- [ ] **Step 4: Run test to verify it passes**

Run: `dotnet test tests/Rpom.Application.UnitTests --filter EInvoicePayloadBuilderTests`
Expected: PASS

- [ ] **Step 5: Commit**

```bash
git add src/Rpom.Application/EInvoice/EInvoicePayloadBuilder.cs \
        tests/Rpom.Application.UnitTests/EInvoice/EInvoicePayloadBuilderTests.cs
git commit -m "feat(einvoice): pure payload builder from ticket snapshot"
```

---

## Task 7: Status mapper (pure) + tests

**Files:**
- Create: `src/Rpom.Application/EInvoice/MInvoiceStatusMapper.cs`
- Test: `tests/Rpom.Application.UnitTests/EInvoice/MInvoiceStatusMapperTests.cs`

- [ ] **Step 1: Write the failing test**

```csharp
// tests/Rpom.Application.UnitTests/EInvoice/MInvoiceStatusMapperTests.cs
using FluentAssertions;
using Rpom.Application.EInvoice;
using Rpom.Domain.Sales;
using Xunit;

namespace Rpom.Application.UnitTests.EInvoice;

public class MInvoiceStatusMapperTests
{
    [Theory]
    [InlineData(4, 0, EInvoiceStatus.Published)]  // thành công
    [InlineData(5, 0, EInvoiceStatus.Failed)]     // có lỗi
    [InlineData(0, 0, EInvoiceStatus.Publishing)] // chờ duyệt
    [InlineData(1, 0, EInvoiceStatus.Publishing)] // chờ ký
    [InlineData(2, 0, EInvoiceStatus.Publishing)] // đã ký
    [InlineData(3, 0, EInvoiceStatus.Publishing)] // đã gửi
    [InlineData(6, 0, EInvoiceStatus.Publishing)] // đang ký
    public void Maps_trang_thai_to_status(int trangThai, int isTthdon, string expected)
    {
        MInvoiceStatusMapper.Map(trangThai, isTthdon).Should().Be(expected);
    }

    [Fact]
    public void Cancelled_invoice_type_wins()
    {
        MInvoiceStatusMapper.Map(trangThai: 4, isTthdon: 1).Should().Be(EInvoiceStatus.Cancelled);
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/Rpom.Application.UnitTests --filter MInvoiceStatusMapperTests`
Expected: FAIL — mapper not defined.

- [ ] **Step 3: Implement the mapper**

```csharp
// src/Rpom.Application/EInvoice/MInvoiceStatusMapper.cs
using Rpom.Domain.Sales;

namespace Rpom.Application.EInvoice;

/// <summary>Maps MInvoice response codes to EInvoiceStatus.
/// trang_thai: 0 chờ duyệt·1 chờ ký·2 đã ký·3 đã gửi·4 thành công·5 lỗi·6 đang ký.
/// is_tthdon: 0 gốc·1 hủy·2 điều chỉnh·3 thay thế.</summary>
public static class MInvoiceStatusMapper
{
    public static string Map(int trangThai, int isTthdon)
    {
        if (isTthdon == 1) return EInvoiceStatus.Cancelled;
        return trangThai switch
        {
            4 => EInvoiceStatus.Published,
            5 => EInvoiceStatus.Failed,
            _ => EInvoiceStatus.Publishing,
        };
    }
}
```

- [ ] **Step 4: Run test to verify it passes**

Run: `dotnet test tests/Rpom.Application.UnitTests --filter MInvoiceStatusMapperTests`
Expected: PASS

- [ ] **Step 5: Commit**

```bash
git add src/Rpom.Application/EInvoice/MInvoiceStatusMapper.cs \
        tests/Rpom.Application.UnitTests/EInvoice/MInvoiceStatusMapperTests.cs
git commit -m "feat(einvoice): pure MInvoice status mapper"
```

---

## Task 8: MInvoiceGateway + config reader (Infrastructure)

**Files:**
- Create: `src/Rpom.Infrastructure/EInvoice/IEInvoiceConfig.cs`
- Create: `src/Rpom.Infrastructure/EInvoice/EInvoiceConfig.cs`
- Create: `src/Rpom.Infrastructure/EInvoice/MInvoiceGateway.cs`

- [ ] **Step 1: Config reader (wraps IConfigValueService)**

```csharp
// src/Rpom.Infrastructure/EInvoice/IEInvoiceConfig.cs
namespace Rpom.Infrastructure.EInvoice;

public interface IEInvoiceConfig
{
    Task<bool> IsEnabledAsync(CancellationToken ct);
    Task<string> BaseUrlAsync(CancellationToken ct);
    Task<string> UsernameAsync(CancellationToken ct);
    Task<string> PasswordAsync(CancellationToken ct);
    Task<string> MaDvcsAsync(CancellationToken ct);
    Task<string> SeriesAsync(CancellationToken ct);
    Task<string> PaymentMethodAsync(CancellationToken ct);
    Task<int> PublishDelayMinutesAsync(CancellationToken ct);
    Task<int> MaxRetryAsync(CancellationToken ct);
    Task<string> TaxLookupUrlAsync(CancellationToken ct);
    Task<string> TaxLookupApiKeyAsync(CancellationToken ct);
}
```

```csharp
// src/Rpom.Infrastructure/EInvoice/EInvoiceConfig.cs
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Configuration;

namespace Rpom.Infrastructure.EInvoice;

internal sealed class EInvoiceConfig(IConfigValueService cfg) : IEInvoiceConfig
{
    public Task<bool> IsEnabledAsync(CancellationToken ct) => cfg.GetBoolAsync(ConfigCodes.EInvoiceEnabled, false, ct);
    public Task<string> BaseUrlAsync(CancellationToken ct) => cfg.GetStringAsync(ConfigCodes.EInvoiceMInvoiceBaseUrl, "", ct);
    public Task<string> UsernameAsync(CancellationToken ct) => cfg.GetStringAsync(ConfigCodes.EInvoiceUsername, "", ct);
    public Task<string> PasswordAsync(CancellationToken ct) => cfg.GetStringAsync(ConfigCodes.EInvoicePassword, "", ct);
    public Task<string> MaDvcsAsync(CancellationToken ct) => cfg.GetStringAsync(ConfigCodes.EInvoiceMaDvcs, "VP", ct);
    public Task<string> SeriesAsync(CancellationToken ct) => cfg.GetStringAsync(ConfigCodes.EInvoiceSeries, "", ct);
    public Task<string> PaymentMethodAsync(CancellationToken ct) => cfg.GetStringAsync(ConfigCodes.EInvoicePaymentMethodName, "TM/CK", ct);
    public Task<int> PublishDelayMinutesAsync(CancellationToken ct) => cfg.GetIntAsync(ConfigCodes.EInvoicePublishDelayMinutes, 5, ct);
    public Task<int> MaxRetryAsync(CancellationToken ct) => cfg.GetIntAsync(ConfigCodes.EInvoiceMaxRetry, 5, ct);
    public Task<string> TaxLookupUrlAsync(CancellationToken ct) => cfg.GetStringAsync(ConfigCodes.EInvoiceTaxLookupQuickMasterUrl, "", ct);
    public Task<string> TaxLookupApiKeyAsync(CancellationToken ct) => cfg.GetStringAsync(ConfigCodes.EInvoiceTaxLookupApiKey, "", ct);
}
```

- [ ] **Step 2: Implement the gateway**

MInvoice specifics: `POST /api/Account/Login` → token; publish `POST /api/InvoiceApi78/SaveSign` (create + sign + submit to CQT in one call — this is what a working MCQT integration uses; verified in F2 QuickMasterAPI `QuickMasterAPI2024/Lib/Invoice/MInvoice.cs:89-93`, method `Save78MCQTSign`. `Save` alone only creates a "Chờ ký" draft with no MCQT — do NOT use it for máy tính tiền). Auth header is literally `Bear <token>` (not `Bearer`) for InvoiceApi78 calls, per the same F2 file. Duplicate `key_api` returns code `88` → treat as already-issued and reconcile via `GetInfoInvoice`.

```csharp
// src/Rpom.Infrastructure/EInvoice/MInvoiceGateway.cs
using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Rpom.Application.Abstraction.EInvoice;
using Rpom.Application.EInvoice;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Infrastructure.EInvoice;

internal sealed class MInvoiceGateway(
    HttpClient http,
    IEInvoiceConfig config,
    ILogger<MInvoiceGateway> logger) : IEInvoiceGateway
{
    private async Task<string> LoginAsync(CancellationToken ct)
    {
        string baseUrl = await config.BaseUrlAsync(ct);
        var body = new
        {
            username = await config.UsernameAsync(ct),
            password = await config.PasswordAsync(ct),
            ma_dvcs = await config.MaDvcsAsync(ct),
        };
        using var resp = await http.PostAsJsonAsync($"{baseUrl}/api/Account/Login", body, ct);
        var json = await resp.Content.ReadFromJsonAsync<JsonNode>(cancellationToken: ct);
        string? token = json?["token"]?.GetValue<string>();
        if (string.IsNullOrEmpty(token))
            throw new InvalidOperationException($"MInvoice login failed: {json?["message"]}");
        return token;
    }

    public async Task<EInvoicePublishResult> PublishAsync(EInvoicePublishRequest r, CancellationToken ct)
    {
        try
        {
            string baseUrl = await config.BaseUrlAsync(ct);
            string token = await LoginAsync(ct);

            JsonObject payload = BuildSavePayload(r);
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/InvoiceApi78/SaveSign")
            { Content = new StringContent(payload.ToJsonString(), System.Text.Encoding.UTF8, "application/json") };
            req.Headers.TryAddWithoutValidation("Authorization", $"Bear {token}");

            using var resp = await http.SendAsync(req, ct);
            var json = await resp.Content.ReadFromJsonAsync<JsonNode>(cancellationToken: ct);
            string code = json?["code"]?.GetValue<string>() ?? "99";

            if (code == "88") // duplicate key_api → already issued; reconcile
                return await GetStatusAsync(r.Series, 0, r.KeyApi, ct);

            if (code != "00")
                return Fail(code, json?["message"]?.GetValue<string>());

            JsonNode? data = json!["data"];
            return ParseData(data);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "MInvoice publish error for key_api={Key}", r.KeyApi);
            return Fail("EXC", ex.Message);
        }
    }

    public async Task<EInvoicePublishResult> GetStatusAsync(string series, int number, string keyApi, CancellationToken ct)
    {
        try
        {
            string baseUrl = await config.BaseUrlAsync(ct);
            string token = await LoginAsync(ct);
            string url = number > 0
                ? $"{baseUrl}/api/InvoiceApi78/GetInfoInvoice?seri={Uri.EscapeDataString(series)}&number={number}"
                : $"{baseUrl}/api/InvoiceApi78/GetInfoInvoice?keyApi={Uri.EscapeDataString(keyApi)}";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("Authorization", $"Bear {token}");
            using var resp = await http.SendAsync(req, ct);
            var json = await resp.Content.ReadFromJsonAsync<JsonNode>(cancellationToken: ct);
            if ((json?["code"]?.GetValue<string>() ?? "99") != "00")
                return Fail(json?["code"]?.GetValue<string>(), json?["message"]?.GetValue<string>());
            return ParseData(json!["data"]);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "MInvoice GetInfo error key_api={Key}", keyApi);
            return Fail("EXC", ex.Message);
        }
    }

    public async Task<Result> CancelAsync(string invoiceGuid, CancellationToken ct)
    {
        try
        {
            string baseUrl = await config.BaseUrlAsync(ct);
            string token = await LoginAsync(ct);
            var body = new { id = invoiceGuid };
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/InvoiceApi78/HuyHoaDon")
            { Content = JsonContent.Create(body) };
            req.Headers.TryAddWithoutValidation("Authorization", $"Bear {token}");
            using var resp = await http.SendAsync(req, ct);
            var json = await resp.Content.ReadFromJsonAsync<JsonNode>(cancellationToken: ct);
            return (json?["code"]?.GetValue<string>() ?? "99") == "00"
                ? Result.Success()
                : Result.Failure(EInvoiceErrors.CancelNotAllowed);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "MInvoice cancel error guid={Guid}", invoiceGuid);
            return Result.Failure(EInvoiceErrors.PublishFailed);
        }
    }

    public async Task<Result<byte[]>> GetPdfAsync(string invoiceGuid, string keyApi, CancellationToken ct)
    {
        try
        {
            string baseUrl = await config.BaseUrlAsync(ct);
            string token = await LoginAsync(ct);
            using var req = new HttpRequestMessage(HttpMethod.Get,
                $"{baseUrl}/api/InvoiceApi78/PrintInvoice?id={Uri.EscapeDataString(invoiceGuid)}");
            req.Headers.TryAddWithoutValidation("Authorization", $"Bear {token}");
            using var resp = await http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return Result.Failure<byte[]>(EInvoiceErrors.PublishFailed);
            return Result.Success(await resp.Content.ReadAsByteArrayAsync(ct));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "MInvoice pdf error guid={Guid}", invoiceGuid);
            return Result.Failure<byte[]>(EInvoiceErrors.PublishFailed);
        }
    }

    private static JsonObject BuildSavePayload(EInvoicePublishRequest r)
    {
        var details = new JsonArray();
        foreach (var l in r.Lines)
        {
            details.Add(new JsonObject
            {
                ["tchat"] = 1,
                ["stt_rec0"] = l.Ordinal,
                ["inv_itemCode"] = l.ItemCode,
                ["inv_itemName"] = l.ItemName,
                ["inv_unitCode"] = l.UnitName,
                ["inv_quantity"] = l.Quantity,
                ["inv_unitPrice"] = l.UnitPrice,
                ["inv_discountPercentage"] = 0,
                ["inv_discountAmount"] = l.DiscountAmount,
                ["inv_TotalAmountWithoutVat"] = l.AmountWithoutVat,
                ["ma_thue"] = l.TaxRateCode,
                ["inv_vatAmount"] = l.VatAmount,
                ["inv_TotalAmount"] = l.TotalAmount,
            });
        }
        var header = new JsonObject
        {
            ["inv_invoiceSeries"] = r.Series,
            ["inv_invoiceIssuedDate"] = r.IssuedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["inv_currencyCode"] = "VND",
            ["inv_exchangeRate"] = 1,
            ["inv_paymentMethodName"] = r.PaymentMethodName,
            ["inv_buyerDisplayName"] = r.BuyerDisplayName,
            ["inv_buyerLegalName"] = r.BuyerLegalName,
            ["inv_buyerTaxCode"] = r.BuyerTaxCode,
            ["inv_buyerAddressLine"] = r.BuyerAddress,
            ["inv_buyerEmail"] = r.BuyerEmail,
            ["buyerTel"] = r.BuyerPhone,
            ["buyerIdentityCard"] = r.BuyerCccd,
            ["inv_discountAmount"] = r.DiscountAmount,
            ["inv_TotalAmountWithoutVat"] = r.AmountWithoutVat,
            ["inv_vatAmount"] = r.VatAmount,
            ["inv_TotalAmount"] = r.TotalAmount,
            ["key_api"] = r.KeyApi,
            ["details"] = new JsonArray(new JsonObject { ["data"] = details }),
        };
        return new JsonObject { ["editmode"] = 1, ["data"] = new JsonArray(header) };
    }

    private static EInvoicePublishResult ParseData(JsonNode? data)
    {
        if (data is null) return Fail("NODATA", "Empty MInvoice data");
        int trangThai = data["trang_thai"]?.GetValue<int>() ?? data["tthdon"]?.GetValue<int>() ?? 0;
        int isTthdon = ParseInt(data["is_tthdon"]) ?? data["trang_thai_hd"]?.GetValue<int>() ?? 0;
        string mapped = MInvoiceStatusMapper.Map(trangThai, isTthdon);
        return new EInvoicePublishResult(
            Ok: mapped == EInvoiceStatus.Published,
            MappedStatus: mapped,
            Mcqt: data["macqt"]?.GetValue<string>(),
            LookupCode: data["sobaomat"]?.GetValue<string>(),
            InvoiceGuid: data["hoadon68_id"]?.GetValue<string>() ?? data["id"]?.GetValue<string>(),
            InvoiceNumber: ParseInt(data["shdon"]),
            ErrorCode: null, ErrorMessage: null);
    }

    private static int? ParseInt(JsonNode? n) =>
        n is null ? null : int.TryParse(n.ToString(), out int v) ? v : null;

    private static EInvoicePublishResult Fail(string? code, string? msg) =>
        new(false, EInvoiceStatus.Failed, null, null, null, null, code, msg);
}
```

- [ ] **Step 3: Build**

Run: `dotnet build`
Expected: PASS.

- [ ] **Step 4: Commit**

```bash
git add src/Rpom.Infrastructure/EInvoice/IEInvoiceConfig.cs \
        src/Rpom.Infrastructure/EInvoice/EInvoiceConfig.cs \
        src/Rpom.Infrastructure/EInvoice/MInvoiceGateway.cs
git commit -m "feat(einvoice): MInvoice gateway + ConfigValue-backed config reader"
```

---

## Task 9: QuickMasterTaxCodeLookup (Infrastructure)

**Files:**
- Create: `src/Rpom.Infrastructure/EInvoice/QuickMasterTaxCodeLookup.cs`

- [ ] **Step 1: Implement lookup via QuickMasterAPI**

The QuickMasterAPI endpoint proxies MInvoice `SearchTaxCodeV2` and returns `{ten_cty, dia_chi}` (F2 side — see spec §9). We GET `{taxlookup_quickmaster_url}?tax={taxCode}` with optional API key header.

```csharp
// src/Rpom.Infrastructure/EInvoice/QuickMasterTaxCodeLookup.cs
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Rpom.Application.Abstraction.EInvoice;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Infrastructure.EInvoice;

internal sealed class QuickMasterTaxCodeLookup(
    HttpClient http,
    IEInvoiceConfig config,
    ILogger<QuickMasterTaxCodeLookup> logger) : ITaxCodeLookup
{
    public async Task<Result<TaxpayerInfo>> LookupAsync(string taxCode, CancellationToken ct)
    {
        string url = await config.TaxLookupUrlAsync(ct);
        if (string.IsNullOrWhiteSpace(url))
            return Result.Failure<TaxpayerInfo>(EInvoiceErrors.LookupUnavailable);

        try
        {
            string full = $"{url}?tax={Uri.EscapeDataString(taxCode)}";
            using var req = new HttpRequestMessage(HttpMethod.Get, full);
            string key = await config.TaxLookupApiKeyAsync(ct);
            if (!string.IsNullOrWhiteSpace(key))
                req.Headers.TryAddWithoutValidation("Authorization", key);

            using var resp = await http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
                return Result.Failure<TaxpayerInfo>(EInvoiceErrors.LookupUnavailable);

            var json = await resp.Content.ReadFromJsonAsync<JsonNode>(cancellationToken: ct);
            string? name = json?["ten_cty"]?.GetValue<string>();
            string? addr = json?["dia_chi"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(name))
                return Result.Failure<TaxpayerInfo>(EInvoiceErrors.LookupFailed);

            return Result.Success(new TaxpayerInfo(taxCode, name!, addr ?? ""));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Tax lookup error tax={Tax}", taxCode);
            return Result.Failure<TaxpayerInfo>(EInvoiceErrors.LookupUnavailable);
        }
    }
}
```

- [ ] **Step 2: Build + Commit**

```bash
dotnet build
git add src/Rpom.Infrastructure/EInvoice/QuickMasterTaxCodeLookup.cs
git commit -m "feat(einvoice): QuickMasterAPI tax-code lookup"
```

---

## Task 10: DI registration + HttpClients

**Files:**
- Modify: `src/Rpom.Infrastructure/DependencyInjection.cs`

- [ ] **Step 1: Add an `AddEInvoice` extension and call it**

In `DependencyInjection.cs`, add the call inside the top-level `AddInfrastructure(...)` chain (after `.AddPayments(configuration)`):

```csharp
            .AddPayments(configuration)
            .AddEInvoice()
```

Then add the method (mirror `AddPayments` shape):

```csharp
    private static IServiceCollection AddEInvoice(this IServiceCollection services)
    {
        services.AddScoped<EInvoice.IEInvoiceConfig, EInvoice.EInvoiceConfig>();
        services.AddHttpClient<
            Application.Abstraction.EInvoice.IEInvoiceGateway,
            EInvoice.MInvoiceGateway>();
        services.AddHttpClient<
            Application.Abstraction.EInvoice.ITaxCodeLookup,
            EInvoice.QuickMasterTaxCodeLookup>();
        services.AddScoped<
            Application.Abstraction.EInvoice.IEInvoicePublishService,
            EInvoice.// placeholder — the impl lives in Application (Task 11); see note>();
        return services;
    }
```

> NOTE: `IEInvoicePublishService` impl is in the Application layer (Task 11), registered there is not possible — register the concrete Application class here: `services.AddScoped<IEInvoicePublishService, EInvoicePublishService>();` using `Rpom.Application.EInvoice.PublishEInvoice`. Add the `using` and remove the placeholder line. Also register the Quartz job config: `services.ConfigureOptions<EInvoice.ConfigureEInvoicePublishJob>();` (added in Task 14).

- [ ] **Step 2: Build**

Run: `dotnet build`
Expected: PASS after Task 11 + 14 types exist. If building before those tasks, temporarily comment the publish-service + ConfigureOptions lines, then re-enable. (Recommended order: do Task 11 and 14 immediately after, then finalize this file.)

- [ ] **Step 3: Commit**

```bash
git add src/Rpom.Infrastructure/DependencyInjection.cs
git commit -m "feat(einvoice): DI registration for gateway, lookup, config"
```

---

## Task 11: EInvoicePublishService (publish-one orchestration) + tests

**Files:**
- Create: `src/Rpom.Application/Abstraction/EInvoice/IEInvoicePublishService.cs`
- Create: `src/Rpom.Application/EInvoice/PublishEInvoice/EInvoicePublishService.cs`
- Test: `tests/Rpom.Application.UnitTests/EInvoice/EInvoicePublishServiceTests.cs`

Shared by the worker (Task 13) and the manual button (Task 17). Loads one `EInvoice`, sets `PUBLISHING`, calls gateway, maps result, persists.

- [ ] **Step 1: Interface**

```csharp
// src/Rpom.Application/Abstraction/EInvoice/IEInvoicePublishService.cs
using Rpom.Domain.Common;

namespace Rpom.Application.Abstraction.EInvoice;

public interface IEInvoicePublishService
{
    /// <summary>Publish (or reconcile) the e-invoice of one ticket. Persists status.
    /// Safe to call repeatedly — idempotent via key_api on the MInvoice side.</summary>
    Task<Result> PublishAsync(long ticketId, CancellationToken ct);
}
```

- [ ] **Step 2: Write the failing test**

```csharp
// tests/Rpom.Application.UnitTests/EInvoice/EInvoicePublishServiceTests.cs
using FluentAssertions;
using NSubstitute;
using Rpom.Application.Abstraction.EInvoice;
using Rpom.Application.EInvoice.PublishEInvoice;
using Rpom.Domain.Sales;
using Xunit;
// Uses the in-memory IDbContext test double already used by other Application tests.

namespace Rpom.Application.UnitTests.EInvoice;

public class EInvoicePublishServiceTests
{
    [Fact]
    public async Task Successful_publish_sets_PUBLISHED_and_saves_mcqt()
    {
        await using var db = TestDb.Create();               // existing test helper
        db.TicketInvoices.Add(new TicketInvoice { TicketId = 7, ClosedAt = DateTime.UtcNow, TotalAmount = 100, VatAmount = 0, Subtotal = 100 });
        db.EInvoices.Add(new EInvoice { TicketId = 7, CustomerName = "Khách lẻ", Status = EInvoiceStatus.Pending });
        await db.SaveChangesAsync(default);

        var gateway = Substitute.For<IEInvoiceGateway>();
        gateway.PublishAsync(Arg.Any<EInvoicePublishRequest>(), Arg.Any<CancellationToken>())
            .Returns(new EInvoicePublishResult(true, EInvoiceStatus.Published, "M1-25-ABC", "SBM1", "guid-1", 10, null, null));
        var cfg = TestEInvoiceConfig.Enabled(series: "1C25MYY");   // helper returning stub IEInvoiceConfig-like values

        var svc = new EInvoicePublishService(db, gateway, cfg);
        var result = await svc.PublishAsync(7, default);

        result.IsSuccess.Should().BeTrue();
        var e = await db.EInvoices.FindAsync(7L);
        e!.Status.Should().Be(EInvoiceStatus.Published);
        e.Mcqt.Should().Be("M1-25-ABC");
        e.InvoiceNumber.Should().Be(10);
        e.PublishedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task Failed_publish_sets_FAILED_and_increments_retry()
    {
        await using var db = TestDb.Create();
        db.TicketInvoices.Add(new TicketInvoice { TicketId = 8, ClosedAt = DateTime.UtcNow, TotalAmount = 100, VatAmount = 0, Subtotal = 100 });
        db.EInvoices.Add(new EInvoice { TicketId = 8, CustomerName = "Khách lẻ", Status = EInvoiceStatus.Pending });
        await db.SaveChangesAsync(default);

        var gateway = Substitute.For<IEInvoiceGateway>();
        gateway.PublishAsync(Arg.Any<EInvoicePublishRequest>(), Arg.Any<CancellationToken>())
            .Returns(new EInvoicePublishResult(false, EInvoiceStatus.Failed, null, null, null, null, "296", "Ngày HĐ không hợp lệ"));

        var svc = new EInvoicePublishService(db, gateway, TestEInvoiceConfig.Enabled("1C25MYY"));
        var result = await svc.PublishAsync(8, default);

        result.IsFailure.Should().BeTrue();
        var e = await db.EInvoices.FindAsync(8L);
        e!.Status.Should().Be(EInvoiceStatus.Failed);
        e.RetryCount.Should().Be(1);
        e.LastError.Should().Contain("296");
    }
}
```

> If the repo has no `TestDb`/config stub helpers, create minimal ones in `tests/Rpom.Application.UnitTests/EInvoice/` mirroring how other Application tests build an in-memory `IDbContext` and stub scoped services. Inspect a sibling test (e.g. under `tests/Rpom.Application.UnitTests/Cashier/`) for the established helper before writing new ones.

- [ ] **Step 3: Run test to verify it fails**

Run: `dotnet test tests/Rpom.Application.UnitTests --filter EInvoicePublishServiceTests`
Expected: FAIL — `EInvoicePublishService` not defined.

- [ ] **Step 4: Implement the service**

The service needs read access to config values (series, payment method, max retry). To avoid an Infrastructure dependency, define a tiny Application-side config port. Reuse `IConfigValueService` directly (it is an Application abstraction):

```csharp
// src/Rpom.Application/EInvoice/PublishEInvoice/EInvoicePublishService.cs
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.EInvoice;
using Rpom.Application.Configuration;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.EInvoice.PublishEInvoice;

internal sealed class EInvoicePublishService(
    IDbContext db,
    IEInvoiceGateway gateway,
    IConfigValueService config) : IEInvoicePublishService
{
    public async Task<Result> PublishAsync(long ticketId, CancellationToken ct)
    {
        EInvoice? einv = await db.EInvoices.FirstOrDefaultAsync(e => e.TicketId == ticketId, ct);
        if (einv is null) return Result.Failure(EInvoiceErrors.NotFound);
        if (einv.Status is EInvoiceStatus.Published or EInvoiceStatus.Cancelled)
            return Result.Success(); // nothing to do

        TicketInvoice? snap = await db.TicketInvoices.FirstOrDefaultAsync(t => t.TicketId == ticketId, ct);
        if (snap is null) return Result.Failure(EInvoiceErrors.NotFound);
        var lines = await db.TicketInvoiceLines
            .Where(l => l.TicketInvoiceId == snap.Id)
            .OrderBy(l => l.DisplayOrder).ToListAsync(ct);

        string series = await config.GetStringAsync(ConfigCodes.EInvoiceSeries, "", ct);
        string payMethod = await config.GetStringAsync(ConfigCodes.EInvoicePaymentMethodName, "TM/CK", ct);

        einv.Status = EInvoiceStatus.Publishing;
        einv.InvoiceSeries = series;
        await db.SaveChangesAsync(ct);

        EInvoicePublishRequest req = EInvoicePayloadBuilder.Build(einv, snap, lines, series, payMethod);
        EInvoicePublishResult res = await gateway.PublishAsync(req, ct);

        einv.Status = res.MappedStatus;
        if (res.Ok)
        {
            einv.Mcqt = res.Mcqt;
            einv.LookupCode = res.LookupCode;
            einv.InvoiceGuid = res.InvoiceGuid;
            einv.InvoiceNumber = res.InvoiceNumber;
            einv.PublishedAt = DateTime.UtcNow;
            einv.LastError = null;
        }
        else
        {
            einv.RetryCount += 1;
            einv.LastError = $"[{res.ErrorCode}] {res.ErrorMessage}";
        }
        einv.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        return res.Ok ? Result.Success() : Result.Failure(EInvoiceErrors.PublishFailed);
    }
}
```

> NOTE: `IDbContext` must expose `EInvoices`, `TicketInvoices`, `TicketInvoiceLines` DbSets. Confirm they exist in `src/Rpom.Application/Abstraction/Data/IDbContext.cs`; `EInvoices` already exists (grep confirmed). Add `TicketInvoiceLines` if missing.

- [ ] **Step 5: Run test to verify it passes**

Run: `dotnet test tests/Rpom.Application.UnitTests --filter EInvoicePublishServiceTests`
Expected: PASS

- [ ] **Step 6: Register + Commit**

Ensure Task 10 registers `IEInvoicePublishService → EInvoicePublishService`.
```bash
git add src/Rpom.Application/Abstraction/EInvoice/IEInvoicePublishService.cs \
        src/Rpom.Application/EInvoice/PublishEInvoice/EInvoicePublishService.cs \
        tests/Rpom.Application.UnitTests/EInvoice/EInvoicePublishServiceTests.cs
git commit -m "feat(einvoice): publish-one orchestration service"
```

---

## Task 12: Extend CloseTicket to create the PENDING e-invoice

**Files:**
- Modify: `src/Rpom.Application/Cashier/CloseTicket/CloseTicket.cs`
- Test: `tests/Rpom.Application.UnitTests/Cashier/CloseTicketEInvoiceTests.cs`

- [ ] **Step 1: Write the failing test**

```csharp
// tests/Rpom.Application.UnitTests/Cashier/CloseTicketEInvoiceTests.cs
// Mirror the existing CloseTicket handler test setup (find it under tests/.../Cashier).
// Assert: when einvoice.enabled = "true", closing a ticket creates an EInvoice
// with Status = PENDING and ScheduledPublishAt = ClosedAt + delay minutes.
using FluentAssertions;
using Rpom.Domain.Sales;
using Xunit;

namespace Rpom.Application.UnitTests.Cashier;

public class CloseTicketEInvoiceTests
{
    [Fact]
    public async Task Close_with_einvoice_enabled_creates_pending_request()
    {
        // Arrange: build the same fixture the existing CloseTicket test uses,
        // seed config einvoice.enabled = "true", einvoice.publish_delay_minutes = "5".
        var fx = CloseTicketFixture.Build(einvoiceEnabled: true, delayMinutes: 5); // extend existing fixture

        // Act
        var result = await fx.Handle();

        // Assert
        result.IsSuccess.Should().BeTrue();
        var e = fx.Db.EInvoices.Single();
        e.Status.Should().Be(EInvoiceStatus.Pending);
        e.CustomerName.Should().Be("Khách lẻ");
        e.ScheduledPublishAt.Should().Be(fx.ClosedAt.AddMinutes(5));
    }

    [Fact]
    public async Task Close_with_einvoice_disabled_creates_no_request()
    {
        var fx = CloseTicketFixture.Build(einvoiceEnabled: false, delayMinutes: 5);
        await fx.Handle();
        fx.Db.EInvoices.Should().BeEmpty();
    }
}
```

> Extend the existing CloseTicket test fixture rather than inventing a new DB harness. If none exists, model it on the sibling handler tests in the same folder.

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/Rpom.Application.UnitTests --filter CloseTicketEInvoiceTests`
Expected: FAIL — no EInvoice created.

- [ ] **Step 3: Implement — inject config + create EInvoice before SaveChanges**

Add `IConfigValueService config` to the handler constructor parameter list. Then, immediately BEFORE `await db.SaveChangesAsync(ct);` (the first one, right after adding `TicketInvoice`), add:

```csharp
            // Auto-create e-invoice request (máy tính tiền model) when enabled.
            bool einvoiceEnabled = await config.GetBoolAsync(ConfigCodes.EInvoiceEnabled, false, ct);
            if (einvoiceEnabled)
            {
                int delay = await config.GetIntAsync(ConfigCodes.EInvoicePublishDelayMinutes, 5, ct);
                db.EInvoices.Add(new EInvoice
                {
                    TicketId = ticket.Id,
                    CustomerName = "Khách lẻ",           // walk-in default; cashier may overwrite
                    BuyerType = EInvoiceBuyerType.Individual,
                    Status = EInvoiceStatus.Pending,
                    ScheduledPublishAt = now.AddMinutes(delay),
                    CreatedAt = now,
                    UpdatedAt = now,
                });
            }
```

Add the `using Rpom.Application.Abstraction.Configuration;` import (already present: `Rpom.Application.Configuration` for `ConfigCodes`).

- [ ] **Step 4: Run test to verify it passes**

Run: `dotnet test tests/Rpom.Application.UnitTests --filter CloseTicketEInvoiceTests`
Expected: PASS. Also run the existing CloseTicket tests to confirm no regression:
`dotnet test tests/Rpom.Application.UnitTests --filter CloseTicket`

- [ ] **Step 5: Commit**

```bash
git add src/Rpom.Application/Cashier/CloseTicket/CloseTicket.cs \
        tests/Rpom.Application.UnitTests/Cashier/CloseTicketEInvoiceTests.cs
git commit -m "feat(einvoice): create PENDING e-invoice on ticket close when enabled"
```

---

## Task 13: ProcessPendingEInvoices worker command + test

**Files:**
- Create: `src/Rpom.Application/EInvoice/ProcessPendingEInvoices/ProcessPendingEInvoices.cs`
- Test: `tests/Rpom.Application.UnitTests/EInvoice/ProcessPendingEInvoicesTests.cs`

- [ ] **Step 1: Write the failing test**

```csharp
// tests/Rpom.Application.UnitTests/EInvoice/ProcessPendingEInvoicesTests.cs
using FluentAssertions;
using NSubstitute;
using Rpom.Application.Abstraction.EInvoice;
using Rpom.Application.EInvoice.ProcessPendingEInvoices;
using Rpom.Domain.Sales;
using Xunit;

namespace Rpom.Application.UnitTests.EInvoice;

public class ProcessPendingEInvoicesTests
{
    [Fact]
    public async Task Publishes_only_due_pending_rows()
    {
        await using var db = TestDb.Create();
        var now = new DateTime(2026, 7, 12, 10, 0, 0, DateTimeKind.Utc);
        db.EInvoices.Add(new EInvoice { TicketId = 1, CustomerName = "A", Status = EInvoiceStatus.Pending, ScheduledPublishAt = now.AddMinutes(-1) }); // due
        db.EInvoices.Add(new EInvoice { TicketId = 2, CustomerName = "B", Status = EInvoiceStatus.Pending, ScheduledPublishAt = now.AddMinutes(10) }); // not due
        db.EInvoices.Add(new EInvoice { TicketId = 3, CustomerName = "C", Status = EInvoiceStatus.Failed, ScheduledPublishAt = now.AddMinutes(-5), RetryCount = 1 }); // retry
        await db.SaveChangesAsync(default);

        var publisher = Substitute.For<IEInvoicePublishService>();
        var clock = FakeClock.At(now);
        var handler = new ProcessPendingEInvoices.Handler(db, publisher, clock, TestConfig.Enabled(maxRetry: 5));

        var result = await handler.Handle(new ProcessPendingEInvoices.Command(), default);

        result.Value.Processed.Should().Be(2);                       // ticket 1 + ticket 3
        await publisher.Received(1).PublishAsync(1, Arg.Any<CancellationToken>());
        await publisher.Received(1).PublishAsync(3, Arg.Any<CancellationToken>());
        await publisher.DidNotReceive().PublishAsync(2, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Skips_when_disabled()
    {
        await using var db = TestDb.Create();
        var publisher = Substitute.For<IEInvoicePublishService>();
        var handler = new ProcessPendingEInvoices.Handler(db, publisher, FakeClock.At(DateTime.UtcNow), TestConfig.Disabled());
        var result = await handler.Handle(new ProcessPendingEInvoices.Command(), default);
        result.Value.Processed.Should().Be(0);
        await publisher.DidNotReceiveWithAnyArgs().PublishAsync(default, default);
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/Rpom.Application.UnitTests --filter ProcessPendingEInvoicesTests`
Expected: FAIL — command not defined.

- [ ] **Step 3: Implement the command handler**

```csharp
// src/Rpom.Application/EInvoice/ProcessPendingEInvoices/ProcessPendingEInvoices.cs
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.EInvoice;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Configuration;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.EInvoice.ProcessPendingEInvoices;

public static class ProcessPendingEInvoices
{
    public sealed record Command : ICommand<Response>;

    public sealed record Response(int Processed);

    internal sealed class Handler(
        IDbContext db,
        IEInvoicePublishService publisher,
        IDateTimeProvider clock,
        IConfigValueService config) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            bool enabled = await config.GetBoolAsync(ConfigCodes.EInvoiceEnabled, false, ct);
            if (!enabled) return Result.Success(new Response(0));

            int maxRetry = await config.GetIntAsync(ConfigCodes.EInvoiceMaxRetry, 5, ct);
            DateTime now = clock.UtcNow;

            // Due PENDING, retryable FAILED, and stuck PUBLISHING (crash reconcile).
            var due = await db.EInvoices
                .Where(e =>
                    (e.Status == EInvoiceStatus.Pending && e.ScheduledPublishAt <= now)
                    || (e.Status == EInvoiceStatus.Failed && e.RetryCount < maxRetry)
                    || (e.Status == EInvoiceStatus.Publishing && e.UpdatedAt < now.AddMinutes(-2)))
                .OrderBy(e => e.TicketId)
                .Select(e => e.TicketId)
                .Take(50)
                .ToListAsync(ct);

            int processed = 0;
            foreach (long ticketId in due)
            {
                await publisher.PublishAsync(ticketId, ct); // persists status; idempotent via key_api
                processed++;
            }
            return Result.Success(new Response(processed));
        }
    }
}
```

- [ ] **Step 4: Run test to verify it passes**

Run: `dotnet test tests/Rpom.Application.UnitTests --filter ProcessPendingEInvoicesTests`
Expected: PASS

- [ ] **Step 5: Commit**

```bash
git add src/Rpom.Application/EInvoice/ProcessPendingEInvoices/ \
        tests/Rpom.Application.UnitTests/EInvoice/ProcessPendingEInvoicesTests.cs
git commit -m "feat(einvoice): worker command to publish due + retry + reconcile"
```

---

## Task 14: Quartz job + registration

**Files:**
- Create: `src/Rpom.Infrastructure/EInvoice/EInvoicePublishJob.cs`
- Create: `src/Rpom.Infrastructure/EInvoice/ConfigureEInvoicePublishJob.cs`
- Modify: `src/Rpom.Infrastructure/DependencyInjection.cs` (add `ConfigureOptions`)

- [ ] **Step 1: Job (mirrors MarkLateOrderItemsJob)**

```csharp
// src/Rpom.Infrastructure/EInvoice/EInvoicePublishJob.cs
using MediatR;
using Microsoft.Extensions.Logging;
using Quartz;
using Rpom.Application.EInvoice.ProcessPendingEInvoices;

namespace Rpom.Infrastructure.EInvoice;

[DisallowConcurrentExecution]
internal sealed class EInvoicePublishJob(ISender sender, ILogger<EInvoicePublishJob> logger) : IJob
{
    public async Task Execute(IJobExecutionContext context)
    {
        var result = await sender.Send(new ProcessPendingEInvoices.Command(), context.CancellationToken);
        if (result.IsSuccess && result.Value.Processed > 0)
            logger.LogInformation("EInvoice worker processed {Count} invoice(s)", result.Value.Processed);
        else if (result.IsFailure)
            logger.LogWarning("EInvoice worker failed: {Error}", result.Error.Code);
    }
}
```

- [ ] **Step 2: Configure schedule (fixed 15s; interval also mirrors config default)**

```csharp
// src/Rpom.Infrastructure/EInvoice/ConfigureEInvoicePublishJob.cs
using Quartz;

namespace Rpom.Infrastructure.EInvoice;

/// <summary>Schedules EInvoicePublishJob every 15 seconds (matches einvoice.poll_interval_seconds default).</summary>
internal sealed class ConfigureEInvoicePublishJob : IConfigureOptions<QuartzOptions>
{
    public void Configure(QuartzOptions options)
    {
        string jobName = typeof(EInvoicePublishJob).FullName!;
        options
            .AddJob<EInvoicePublishJob>(c => c.WithIdentity(jobName))
            .AddTrigger(c => c.ForJob(jobName)
                .WithSimpleSchedule(s => s.WithIntervalInSeconds(15).RepeatForever()));
    }
}
```
Add `using Microsoft.Extensions.Options;` at the top.

- [ ] **Step 3: Register in DI**

In `DependencyInjection.cs`, next to `services.ConfigureOptions<ConfigureMarkLateOrderItemsJob>();` add:
```csharp
        services.ConfigureOptions<EInvoice.ConfigureEInvoicePublishJob>();
```

- [ ] **Step 4: Build + Commit**

```bash
dotnet build
git add src/Rpom.Infrastructure/EInvoice/EInvoicePublishJob.cs \
        src/Rpom.Infrastructure/EInvoice/ConfigureEInvoicePublishJob.cs \
        src/Rpom.Infrastructure/DependencyInjection.cs
git commit -m "feat(einvoice): Quartz worker job + schedule"
```

---

## Task 15: LookupBuyerByTaxCode (query + endpoint)

**Files:**
- Create: `src/Rpom.Application/EInvoice/LookupBuyerByTaxCode/LookupBuyerByTaxCode.cs`
- Create: `src/Rpom.Api/Endpoints/Cashier/EInvoice/LookupBuyerByTaxCodeEndpoint.cs`

- [ ] **Step 1: Query + handler**

```csharp
// src/Rpom.Application/EInvoice/LookupBuyerByTaxCode/LookupBuyerByTaxCode.cs
using Rpom.Application.Abstraction.EInvoice;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;

namespace Rpom.Application.EInvoice.LookupBuyerByTaxCode;

public static class LookupBuyerByTaxCode
{
    public sealed record Query(string TaxCode) : IQuery<Response>;

    public sealed record Response(string TaxCode, string CompanyName, string Address);

    internal sealed class Handler(ITaxCodeLookup lookup) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            Result<TaxpayerInfo> r = await lookup.LookupAsync(request.TaxCode.Trim(), ct);
            return r.IsFailure
                ? Result.Failure<Response>(r.Error)
                : Result.Success(new Response(r.Value.TaxCode, r.Value.CompanyName, r.Value.Address));
        }
    }
}
```

- [ ] **Step 2: Endpoint**

```csharp
// src/Rpom.Api/Endpoints/Cashier/EInvoice/LookupBuyerByTaxCodeEndpoint.cs
using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.EInvoice.LookupBuyerByTaxCode;

namespace Rpom.Api.Endpoints.Cashier.EInvoice;

internal sealed class LookupBuyerByTaxCodeEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/cashier/einvoice/lookup",
            async (string taxCode, ISender sender, CancellationToken ct) =>
            {
                var result = await sender.Send(new LookupBuyerByTaxCode.Query(taxCode), ct);
                return result.MatchOk();
            })
            .RequireAuthorization(Permissions.EInvoiceUpdateBuyer)
            .Produces<ApiResult<LookupBuyerByTaxCode.Response>>(StatusCodes.Status200OK)
            .WithTags("EInvoice")
            .WithName("LookupBuyerByTaxCode")
            .WithSummary("Tra cứu thông tin công ty theo MST (qua QuickMasterAPI)");
    }
}
```

- [ ] **Step 3: Build + Commit**

```bash
dotnet build
git add src/Rpom.Application/EInvoice/LookupBuyerByTaxCode/ \
        src/Rpom.Api/Endpoints/Cashier/EInvoice/LookupBuyerByTaxCodeEndpoint.cs
git commit -m "feat(einvoice): lookup buyer by tax code endpoint"
```

---

## Task 16: UpdateEInvoiceBuyer (command + endpoint)

**Files:**
- Create: `src/Rpom.Application/EInvoice/UpdateEInvoiceBuyer/UpdateEInvoiceBuyer.cs`
- Create: `src/Rpom.Api/Endpoints/Cashier/EInvoice/UpdateEInvoiceBuyerEndpoint.cs`
- Test: `tests/Rpom.Application.UnitTests/EInvoice/UpdateEInvoiceBuyerTests.cs`

- [ ] **Step 1: Write the failing test**

```csharp
// tests/Rpom.Application.UnitTests/EInvoice/UpdateEInvoiceBuyerTests.cs
using FluentAssertions;
using Rpom.Application.EInvoice.UpdateEInvoiceBuyer;
using Rpom.Domain.Sales;
using Xunit;

namespace Rpom.Application.UnitTests.EInvoice;

public class UpdateEInvoiceBuyerTests
{
    [Fact]
    public async Task Setting_taxcode_makes_it_a_company_buyer()
    {
        await using var db = TestDb.Create();
        db.EInvoices.Add(new EInvoice { TicketId = 5, CustomerName = "Khách lẻ", Status = EInvoiceStatus.Pending });
        await db.SaveChangesAsync(default);

        var handler = new UpdateEInvoiceBuyer.Handler(db, FakeClock.At(DateTime.UtcNow));
        var cmd = new UpdateEInvoiceBuyer.Command(5, "Cty ABC", "0106026495", "Hà Nội", "a@b.com", null, null);
        var result = await handler.Handle(cmd, default);

        result.IsSuccess.Should().BeTrue();
        var e = await db.EInvoices.FindAsync(5L);
        e!.BuyerType.Should().Be(EInvoiceBuyerType.Company);
        e.TaxCode.Should().Be("0106026495");
        e.CustomerName.Should().Be("Cty ABC");
    }

    [Fact]
    public async Task Cannot_edit_after_published()
    {
        await using var db = TestDb.Create();
        db.EInvoices.Add(new EInvoice { TicketId = 6, CustomerName = "X", Status = EInvoiceStatus.Published });
        await db.SaveChangesAsync(default);

        var handler = new UpdateEInvoiceBuyer.Handler(db, FakeClock.At(DateTime.UtcNow));
        var result = await handler.Handle(new UpdateEInvoiceBuyer.Command(6, "Y", null, null, null, null, null), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(EInvoiceErrors.BuyerNotEditable);
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/Rpom.Application.UnitTests --filter UpdateEInvoiceBuyerTests`
Expected: FAIL.

- [ ] **Step 3: Implement command + handler**

```csharp
// src/Rpom.Application/EInvoice/UpdateEInvoiceBuyer/UpdateEInvoiceBuyer.cs
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.EInvoice.UpdateEInvoiceBuyer;

public static class UpdateEInvoiceBuyer
{
    public sealed record Command(
        long TicketId,
        string CustomerName,
        string? TaxCode,
        string? Address,
        string? Email,
        string? PhoneNumber,
        string? Cccd) : ICommand<Response>;

    public sealed record Response(long TicketId, string BuyerType);

    internal sealed class Handler(IDbContext db, IDateTimeProvider clock)
        : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            EInvoice? e = await db.EInvoices.FirstOrDefaultAsync(x => x.TicketId == request.TicketId, ct);
            if (e is null) return Result.Failure<Response>(EInvoiceErrors.NotFound);
            if (e.Status is not (EInvoiceStatus.Pending or EInvoiceStatus.Failed))
                return Result.Failure<Response>(EInvoiceErrors.BuyerNotEditable);

            bool isCompany = !string.IsNullOrWhiteSpace(request.TaxCode);
            e.CustomerName = request.CustomerName;
            e.TaxCode = isCompany ? request.TaxCode!.Trim() : null;
            e.Address = request.Address;
            e.Email = request.Email;
            e.PhoneNumber = request.PhoneNumber;
            e.Cccd = request.Cccd;
            e.BuyerType = isCompany ? EInvoiceBuyerType.Company : EInvoiceBuyerType.Individual;
            e.UpdatedAt = clock.UtcNow;

            await db.SaveChangesAsync(ct);
            return Result.Success(new Response(e.TicketId, e.BuyerType));
        }
    }
}
```

- [ ] **Step 4: Run test to verify it passes**

Run: `dotnet test tests/Rpom.Application.UnitTests --filter UpdateEInvoiceBuyerTests`
Expected: PASS

- [ ] **Step 5: Endpoint**

```csharp
// src/Rpom.Api/Endpoints/Cashier/EInvoice/UpdateEInvoiceBuyerEndpoint.cs
using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.EInvoice.UpdateEInvoiceBuyer;

namespace Rpom.Api.Endpoints.Cashier.EInvoice;

internal sealed class UpdateEInvoiceBuyerEndpoint : IEndpoint
{
    public sealed record Request(
        string CustomerName, string? TaxCode, string? Address,
        string? Email, string? PhoneNumber, string? Cccd);

    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPut("api/cashier/einvoice/{ticketId:long}/buyer",
            async (long ticketId, Request body, ISender sender, CancellationToken ct) =>
            {
                var result = await sender.Send(new UpdateEInvoiceBuyer.Command(
                    ticketId, body.CustomerName, body.TaxCode, body.Address,
                    body.Email, body.PhoneNumber, body.Cccd), ct);
                return result.MatchOk();
            })
            .RequireAuthorization(Permissions.EInvoiceUpdateBuyer)
            .Produces<ApiResult<UpdateEInvoiceBuyer.Response>>(StatusCodes.Status200OK)
            .WithTags("EInvoice")
            .WithName("UpdateEInvoiceBuyer")
            .WithSummary("Cập nhật thông tin người mua trên HĐĐT (chỉ khi chưa phát hành)");
    }
}
```

- [ ] **Step 6: Commit**

```bash
git add src/Rpom.Application/EInvoice/UpdateEInvoiceBuyer/ \
        src/Rpom.Api/Endpoints/Cashier/EInvoice/UpdateEInvoiceBuyerEndpoint.cs \
        tests/Rpom.Application.UnitTests/EInvoice/UpdateEInvoiceBuyerTests.cs
git commit -m "feat(einvoice): update buyer info command + endpoint"
```

---

## Task 17: PublishEInvoiceNow (command + endpoint)

**Files:**
- Create: `src/Rpom.Application/EInvoice/PublishEInvoiceNow/PublishEInvoiceNow.cs`
- Create: `src/Rpom.Api/Endpoints/Cashier/EInvoice/PublishEInvoiceNowEndpoint.cs`

- [ ] **Step 1: Command + handler (delegates to publish service)**

```csharp
// src/Rpom.Application/EInvoice/PublishEInvoiceNow/PublishEInvoiceNow.cs
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.EInvoice;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.EInvoice.PublishEInvoiceNow;

public static class PublishEInvoiceNow
{
    public sealed record Command(long TicketId) : ICommand<Response>;

    public sealed record Response(long TicketId, string Status);

    internal sealed class Handler(IDbContext db, IEInvoicePublishService publisher)
        : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            EInvoice? e = await db.EInvoices.FirstOrDefaultAsync(x => x.TicketId == request.TicketId, ct);
            if (e is null) return Result.Failure<Response>(EInvoiceErrors.NotFound);
            if (e.Status == EInvoiceStatus.Published)
                return Result.Failure<Response>(EInvoiceErrors.AlreadyPublished);

            Result r = await publisher.PublishAsync(request.TicketId, ct);
            EInvoice after = await db.EInvoices.AsNoTracking().FirstAsync(x => x.TicketId == request.TicketId, ct);
            return r.IsFailure
                ? Result.Failure<Response>(r.Error)
                : Result.Success(new Response(after.TicketId, after.Status));
        }
    }
}
```

- [ ] **Step 2: Endpoint**

```csharp
// src/Rpom.Api/Endpoints/Cashier/EInvoice/PublishEInvoiceNowEndpoint.cs
using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.EInvoice.PublishEInvoiceNow;

namespace Rpom.Api.Endpoints.Cashier.EInvoice;

internal sealed class PublishEInvoiceNowEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/cashier/einvoice/{ticketId:long}/publish",
            async (long ticketId, ISender sender, CancellationToken ct) =>
            {
                var result = await sender.Send(new PublishEInvoiceNow.Command(ticketId), ct);
                return result.MatchOk();
            })
            .RequireAuthorization(Permissions.EInvoicePublish)
            .Produces<ApiResult<PublishEInvoiceNow.Response>>(StatusCodes.Status200OK)
            .WithTags("EInvoice")
            .WithName("PublishEInvoiceNow")
            .WithSummary("Phát hành HĐĐT ngay (bỏ qua grace window / retry thủ công)");
    }
}
```

- [ ] **Step 3: Build + Commit**

```bash
dotnet build
git add src/Rpom.Application/EInvoice/PublishEInvoiceNow/ \
        src/Rpom.Api/Endpoints/Cashier/EInvoice/PublishEInvoiceNowEndpoint.cs
git commit -m "feat(einvoice): manual publish-now command + endpoint"
```

---

## Task 18: CancelEInvoice (command + endpoint)

**Files:**
- Create: `src/Rpom.Application/EInvoice/CancelEInvoice/CancelEInvoice.cs`
- Create: `src/Rpom.Api/Endpoints/Cashier/EInvoice/CancelEInvoiceEndpoint.cs`
- Test: `tests/Rpom.Application.UnitTests/EInvoice/CancelEInvoiceTests.cs`

- [ ] **Step 1: Write the failing test**

```csharp
// tests/Rpom.Application.UnitTests/EInvoice/CancelEInvoiceTests.cs
using FluentAssertions;
using NSubstitute;
using Rpom.Application.Abstraction.EInvoice;
using Rpom.Application.EInvoice.CancelEInvoice;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;
using Xunit;

namespace Rpom.Application.UnitTests.EInvoice;

public class CancelEInvoiceTests
{
    [Fact]
    public async Task Pending_cancel_does_not_call_gateway()
    {
        await using var db = TestDb.Create();
        db.EInvoices.Add(new EInvoice { TicketId = 1, CustomerName = "A", Status = EInvoiceStatus.Pending });
        await db.SaveChangesAsync(default);
        var gateway = Substitute.For<IEInvoiceGateway>();

        var handler = new CancelEInvoice.Handler(db, gateway, FakeClock.At(DateTime.UtcNow));
        var result = await handler.Handle(new CancelEInvoice.Command(1), default);

        result.IsSuccess.Should().BeTrue();
        (await db.EInvoices.FindAsync(1L))!.Status.Should().Be(EInvoiceStatus.Cancelled);
        await gateway.DidNotReceiveWithAnyArgs().CancelAsync(default!, default);
    }

    [Fact]
    public async Task Published_cancel_calls_gateway_HuyHoaDon()
    {
        await using var db = TestDb.Create();
        db.EInvoices.Add(new EInvoice { TicketId = 2, CustomerName = "A", Status = EInvoiceStatus.Published, InvoiceGuid = "guid-2" });
        await db.SaveChangesAsync(default);
        var gateway = Substitute.For<IEInvoiceGateway>();
        gateway.CancelAsync("guid-2", Arg.Any<CancellationToken>()).Returns(Result.Success());

        var handler = new CancelEInvoice.Handler(db, gateway, FakeClock.At(DateTime.UtcNow));
        var result = await handler.Handle(new CancelEInvoice.Command(2), default);

        result.IsSuccess.Should().BeTrue();
        (await db.EInvoices.FindAsync(2L))!.Status.Should().Be(EInvoiceStatus.Cancelled);
        await gateway.Received(1).CancelAsync("guid-2", Arg.Any<CancellationToken>());
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/Rpom.Application.UnitTests --filter CancelEInvoiceTests`
Expected: FAIL.

- [ ] **Step 3: Implement command + handler**

```csharp
// src/Rpom.Application/EInvoice/CancelEInvoice/CancelEInvoice.cs
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.EInvoice;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.EInvoice.CancelEInvoice;

public static class CancelEInvoice
{
    public sealed record Command(long TicketId) : ICommand<Response>;

    public sealed record Response(long TicketId, string Status);

    internal sealed class Handler(IDbContext db, IEInvoiceGateway gateway, IDateTimeProvider clock)
        : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            EInvoice? e = await db.EInvoices.FirstOrDefaultAsync(x => x.TicketId == request.TicketId, ct);
            if (e is null) return Result.Failure<Response>(EInvoiceErrors.NotFound);

            if (e.Status == EInvoiceStatus.Published)
            {
                if (string.IsNullOrEmpty(e.InvoiceGuid))
                    return Result.Failure<Response>(EInvoiceErrors.CancelNotAllowed);
                Result cancel = await gateway.CancelAsync(e.InvoiceGuid, ct);
                if (cancel.IsFailure) return Result.Failure<Response>(cancel.Error);
            }
            else if (e.Status is not (EInvoiceStatus.Pending or EInvoiceStatus.Failed))
            {
                return Result.Failure<Response>(EInvoiceErrors.CancelNotAllowed);
            }

            e.Status = EInvoiceStatus.Cancelled;
            e.UpdatedAt = clock.UtcNow;
            await db.SaveChangesAsync(ct);
            return Result.Success(new Response(e.TicketId, e.Status));
        }
    }
}
```

- [ ] **Step 4: Run test to verify it passes**

Run: `dotnet test tests/Rpom.Application.UnitTests --filter CancelEInvoiceTests`
Expected: PASS

- [ ] **Step 5: Endpoint**

```csharp
// src/Rpom.Api/Endpoints/Cashier/EInvoice/CancelEInvoiceEndpoint.cs
using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.EInvoice.CancelEInvoice;

namespace Rpom.Api.Endpoints.Cashier.EInvoice;

internal sealed class CancelEInvoiceEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("api/cashier/einvoice/{ticketId:long}/cancel",
            async (long ticketId, ISender sender, CancellationToken ct) =>
            {
                var result = await sender.Send(new CancelEInvoice.Command(ticketId), ct);
                return result.MatchOk();
            })
            .RequireAuthorization(Permissions.EInvoiceCancel)
            .Produces<ApiResult<CancelEInvoice.Response>>(StatusCodes.Status200OK)
            .WithTags("EInvoice")
            .WithName("CancelEInvoice")
            .WithSummary("Hủy HĐĐT (PENDING: nội bộ; PUBLISHED: gọi HuyHoaDon)");
    }
}
```

- [ ] **Step 6: Commit**

```bash
git add src/Rpom.Application/EInvoice/CancelEInvoice/ \
        src/Rpom.Api/Endpoints/Cashier/EInvoice/CancelEInvoiceEndpoint.cs \
        tests/Rpom.Application.UnitTests/EInvoice/CancelEInvoiceTests.cs
git commit -m "feat(einvoice): cancel command + endpoint"
```

---

## Task 19: GetEInvoiceStatus (query + endpoint) for FE polling

**Files:**
- Create: `src/Rpom.Application/EInvoice/GetEInvoiceStatus/GetEInvoiceStatus.cs`
- Create: `src/Rpom.Api/Endpoints/Cashier/EInvoice/GetEInvoiceStatusEndpoint.cs`

- [ ] **Step 1: Query + handler**

```csharp
// src/Rpom.Application/EInvoice/GetEInvoiceStatus/GetEInvoiceStatus.cs
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.EInvoice.GetEInvoiceStatus;

public static class GetEInvoiceStatus
{
    public sealed record Query(long TicketId) : IQuery<Response>;

    public sealed record Response(
        long TicketId,
        string Status,
        string BuyerType,
        string CustomerName,
        string? TaxCode,
        string? Mcqt,
        string? LookupCode,
        int? InvoiceNumber,
        string? InvoiceSeries,
        DateTime? ScheduledPublishAt,
        DateTime? PublishedAt,
        int RetryCount,
        string? LastError);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            Response? r = await db.EInvoices
                .Where(e => e.TicketId == request.TicketId)
                .Select(e => new Response(
                    e.TicketId, e.Status, e.BuyerType, e.CustomerName, e.TaxCode,
                    e.Mcqt, e.LookupCode, e.InvoiceNumber, e.InvoiceSeries,
                    e.ScheduledPublishAt, e.PublishedAt, e.RetryCount, e.LastError))
                .FirstOrDefaultAsync(ct);

            return r is null ? Result.Failure<Response>(EInvoiceErrors.NotFound) : Result.Success(r);
        }
    }
}
```

- [ ] **Step 2: Endpoint**

```csharp
// src/Rpom.Api/Endpoints/Cashier/EInvoice/GetEInvoiceStatusEndpoint.cs
using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.EInvoice.GetEInvoiceStatus;

namespace Rpom.Api.Endpoints.Cashier.EInvoice;

internal sealed class GetEInvoiceStatusEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/cashier/einvoice/{ticketId:long}",
            async (long ticketId, ISender sender, CancellationToken ct) =>
            {
                var result = await sender.Send(new GetEInvoiceStatus.Query(ticketId), ct);
                return result.MatchOk();
            })
            .RequireAuthorization(Permissions.EInvoiceView)
            .Produces<ApiResult<GetEInvoiceStatus.Response>>(StatusCodes.Status200OK)
            .WithTags("EInvoice")
            .WithName("GetEInvoiceStatus")
            .WithSummary("Trạng thái HĐĐT của ticket (FE polling)");
    }
}
```

- [ ] **Step 3: Build + full test run + Commit**

```bash
dotnet build
dotnet test
git add src/Rpom.Application/EInvoice/GetEInvoiceStatus/ \
        src/Rpom.Api/Endpoints/Cashier/EInvoice/GetEInvoiceStatusEndpoint.cs
git commit -m "feat(einvoice): get status query + endpoint"
```

---

## Task 20: End-to-end smoke against MInvoice test tenant

**Files:** none (manual verification).

- [ ] **Step 1: Configure**

Set ConfigValue rows (via Config admin screen or SQL): `einvoice.enabled=true`,
`einvoice.username`/`einvoice.password` (test creds), `einvoice.invoice_series` (an "M" series
from `GetTypeInvoiceSeries`), `einvoice.taxlookup_quickmaster_url` (QuickMasterAPI proxy).

- [ ] **Step 2: Drive the flow**

1. Open + fully pay + close a ticket → confirm one `EInvoice` row `PENDING` with `scheduled_publish_at`.
2. Call `PUT /api/cashier/einvoice/{ticketId}/buyer` with a company tax code (or `GET .../lookup?taxCode=`).
3. Wait for the worker (≤15s after `scheduled_publish_at`) OR `POST .../publish` → status `PUBLISHED`, `mcqt` populated.
4. `POST .../cancel` → status `CANCELLED`.

- [ ] **Step 3: Expected**

Row transitions PENDING → PUBLISHING → PUBLISHED with `mcqt`, `invoice_number`, `lookup_code` set.
(Test tenant will overwrite buyer name/taxcode/address with MInvoice's own — expected, per spec §3.6.)

- [ ] **Step 4: Update the knowledge base**

Per CLAUDE.md §21.1, after implementation add `docs/07-features/11-einvoice.md` (in `~/CapstoneProject/docs/`) describing the shipped behavior, and a `CHANGES.md` entry.

---

## Self-review notes

- **Spec coverage:** D1–D10 all mapped — D1/D2 (Task 8 gateway + Task 12 auto-create), D3/D4 (Task 13/14 worker), D5 scope (publish/poll/cancel/retry/pdf present; adjust/replace omitted per v2), D6 (Task 18 manual cancel), D7 (Task 12 ScheduledPublishAt + Task 13 due filter), D8 (Task 17 publish-now + retry via Task 13), D9 (Task 9 QuickMaster lookup), D10 (Task 3 config).
- **Publish endpoint RESOLVED:** use `SaveSign` (create+sign+submit one-shot) — verified against F2's working MCQT integration (`QuickMasterAPI2024/Lib/Invoice/MInvoice.cs:89-93`). `Save` alone only makes a "Chờ ký" draft (no MCQT) — not used.
- **Known integration-time confirmations (documented, not placeholders):** `HuyHoaDon` request body shape (Task 8) — confirm field name (`id` vs `hoadon68_id`) against the tenant (F2 sends a JSON body to `HuyHoaDon`; mirror F2's payload); `AccessSeeder` row shape (Task 4) — mirror the exact existing constructor.
- **Type consistency:** `IEInvoicePublishService.PublishAsync(long,ct)` used by Tasks 13/17; gateway records defined once in Task 5 and consumed by Tasks 6/8/11; `EInvoiceStatus.*`/`EInvoiceBuyerType.*` constants from Task 1 used throughout.
- **Test helpers:** `TestDb`, `FakeClock`, `TestConfig`/`TestEInvoiceConfig` referenced in tests — reuse the repo's existing Application-test harness; create thin equivalents only if none exist (see note in Task 11).
