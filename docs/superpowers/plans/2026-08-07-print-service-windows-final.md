# RPOM Print Service (Windows) — Implementation Plan (final)

> Supersedes and replaces `2026-07-01-print-service-windows-plan.md` and `2026-08-07-print-service-windows-amendment.md`, both deleted in the same commit that added this file (they remain in git history).

> **For the implementing developer:** This plan builds a standalone .NET Worker Service on Windows with DevExpress. It has **no dependency on the RPOM backend source** — only on a running RPOM API. Steps use checkbox (`- [ ]`) syntax. Follow them in order. Each task ends with a build + commit. This file is self-contained: you do not need any other document to complete it.

> **For agentic workers:** REQUIRED SUB-SKILL: use `superpowers:subagent-driven-development` (recommended) or `superpowers:executing-plans`.

**Goal:** Build `Rpom.PrintService`, a Windows Service that polls the RPOM API for print jobs, renders them into DevExpress `.repx` templates shipped on disk with the service, and prints to Windows printers via the spooler.

**Architecture:** .NET 8 Worker Service. A typed `HttpClient` wraps the API. A `BackgroundService` runs the poll loop. Printing is marshalled onto an STA thread and done with DevExpress `XtraReport`. Templates are static files next to the executable — there is no template download, no version cursor, no sync.

**Tech Stack:** .NET 8, `Microsoft.Extensions.Hosting.WindowsServices`, `DevExpress.Reporting.Core`, `System.Net.Http.Json`, `Serilog`, xUnit + NSubstitute + FluentAssertions for tests.

**Where this runs:** a Windows machine with DevExpress installed, not the Mac the backend was built on. Everything below assumes that machine. The backend itself targets `net10.0`; this service is a separate solution in its own repository and targets `net8.0-windows` — the two never share a project reference, only HTTP.

**Depends on:** the print backend alignment work (`2026-08-06-print-backend-alignment.md`), fully landed. The Operations FE print work is independent — this service does not need it.

---

## What you are building

**Install.** One Print Service runs on one machine at one counter, and its `appsettings.json` records that counter's id. A kitchen install records a kitchen-station id instead — exactly one of the two. On startup the service enumerates every Windows printer visible on its machine and pushes the whole list to the API against that scope. This is the only thing the service ever volunteers; it reports what exists and decides nothing.

**Configure.** Staff assign a printer per print type in the RPOM UI, from a dropdown of the printers this service just registered. That mapping lives in the backend's `PrintConfig` table. The service never reads it.

**Enqueue.** The backend inserts `PrintJob` rows, stamped at enqueue time with the scope and the resolved `printerName`. Two sources:

- `SendOrder` — one kitchen slip **per order item**, because items route to different stations and cannot share a slip. Each slip still carries its order context: order number, ticket code, table, area.
- Cashier buttons — item check, provisional bill, final receipt — one job each.

**Print.** The service polls for `PENDING` jobs matching its scope. Each job already carries everything needed. For each one it fetches the dataset, binds it into the matching `.repx`, and sends it to the Windows spooler through DevExpress using the job's `printerName`, then reports `PRINTED` or `FAILED`.

The division of labour: **the backend decides which printer**; the service reports available printers once at startup and thereafter only obeys. Scope in `appsettings.json` exists solely to filter the poll.

### The four print types

| Type | Scope | Trigger | Backend data source | EntityType |
|---|---|---|---|---|
| `BEP` | KitchenStation | auto on `SendOrder` | `OrderItem` / `OrderItemDetail` | `ORDER_ITEM`, `ORDER_ITEM_DETAIL` |
| `KIEM_MON` | Counter | cashier button ("In kiểm món") | `TicketItemSum`, **all money zeroed** | `TICKET` |
| `TAM_TINH` | Counter | cashier button ("In tạm tính") | `TicketItemSum` + `Ticket` header | `TICKET` |
| `KET_THUC` | Counter | on ticket close (config-gated), or cashier button / reprint | `TicketInvoice` + `TicketInvoiceLine` (frozen snapshot) | `TICKET` |

### Prerequisite on the API side — check this before Task 1

This service authenticates as the `print-service` account. **That account only exists if the API was
started with `Bootstrap__PrintServicePassword` set**, because `AccessSeeder.SeedPrintServiceAccountAsync`
skips the seed when the password is blank.

The deployed API at `https://rpomapi.tuyetlangsa.com` did **not** have this variable when this plan was
written — logging in returned `Access.InvalidCredentials`. `compose.prod.yaml` and `scripts/setup-env.sh`
now pass it, but `setup-env.sh` refuses to overwrite an existing `/etc/rpom/prod.env`, so a server that
was already provisioned needs the line added by hand:

```bash
# on the server
echo "Bootstrap__PrintServicePassword=<pick-one>" | sudo tee -a /etc/rpom/prod.env
# then redeploy so the API restarts and the seeder runs
```

Verify before starting, and use the same password in `appsettings.json` below:

```bash
curl -s -X POST https://rpomapi.tuyetlangsa.com/api/auth/login \
  -H 'Content-Type: application/json' \
  -d '{"username":"print-service","password":"<the-one-you-set>"}'
```

A token in the response means you are clear to proceed. `Access.InvalidCredentials` means the account is
still missing — fix that first, or every task from 4 onward will fail against the real API.

### The four API endpoints this service calls

All four require the `print:service_access` permission, which the `print-service` account holds and nothing else does.

| Verb | Route | Purpose |
|---|---|---|
| `POST` | `/api/print/printers/register` | startup: report the machine's printers for the configured scope |
| `GET` | `/api/print/jobs?counterId=\|kitchenStationId=&take=` | poll pending jobs |
| `GET` | `/api/print/data?type=&entityType=&entityId=` | fetch the bind payload for one job |
| `POST` | `/api/print/jobs/{id}/status` | report `PRINTED` or `FAILED` |

Plus `POST /api/auth/login` (anonymous) to obtain the JWT.

> **Do not confuse `GET /api/print/jobs` with `POST /api/print/jobs`.** They share a path but are different endpoints: the GET is this service's poll (`print:service_access`); the POST is the cashier's enqueue button (`print:trigger`), which this service must never call. The POST is a pure enqueue — it does not close a ticket — but that is the FE's concern, not this service's.

### Accepted trade-offs you are implementing on purpose

- **Duplicate prints.** If the service prints successfully and then fails to `POST .../status` (API restart, network blip), the job stays `PENDING` and the next poll prints it again. There is **no local printed-job store** and no server-side leasing. A second copy is a minor annoyance; the protection would cost a whole persistence mechanism.
- **Cashiers cannot see job state.** A failed print is silent — the cashier notices no paper and presses print again, queueing another job. There is no browser-print fallback.
- **Scope is self-declared.** The token proves "I am a print service", not "I am counter 1". A machine with the wrong `CounterId` in `appsettings.json` silently drains another counter's queue and prints its documents in the wrong room. Nothing server-side prevents this. Exactly one service per scope is a deployment requirement.
- **DevExpress trial watermark.** See the licensing note below.

### DevExpress licensing — read before you start

This runs on the **DevExpress 30-day trial**. Output carries a trial watermark, which is accepted for the capstone demo. **Install the trial close to the demo/defence date** so the 30-day clock does not expire before it. No DevExpress licence is held by this project; the NuGet package comes from `nuget.org`.

---

## Corrections applied

The July 2026 plan was written before the backend was finished. Where it contradicted the current backend source, the source won. These are the corrections already folded into the tasks below — you do not need to apply them yourself, they are listed so you know why this plan differs from anything you may have seen earlier.

| # | July plan said | Source says | Where fixed |
|---|---|---|---|
| 1 | Three print types (`TAM_TINH`, `KET_THUC`, `BEP`) | Four — `KIEM_MON` added (`src/Rpom.Domain/Operations/PrintType.cs`) | Task 3, Task 12, Task 13 |
| 2 | `GET /api/print/templates?sinceVersion=` exists; templates sync from the DB | No template endpoint, no `PrintTemplate` table. Templates ship as files with the service | Tasks 3, 5, 6, 9, 10, 11 |
| 3 | Persist printed job ids to dedupe across restarts | Deliberately dropped; duplicate prints accepted | Task 8 |
| 4 | Credentials `printservice_quay1` | Username is `print-service`, seeded by `AccessSeeder.SeedPrintServiceAccountAsync`; its password is `Bootstrap:PrintServicePassword` in the API's appsettings | Task 4, Task 11, Task 13 |
| 5 | `PrintPayload.Items` non-nullable, `Payments` optional | `GetPrintData.Response` is `(Shop, OrderInfo?, TicketInfo?, IReadOnlyList<ItemLine>?, IReadOnlyList<PaymentLine>?)`; `Order` is populated only for `BEP`, `Ticket` only for the other three, `Payments` only for `KET_THUC` | Task 3 |
| 6 | `KET_THUC` renders live ticket rows | `GetPrintData.HandleFinalBillAsync` reads `TicketInvoice` + `TicketInvoiceLine` — the immutable close-time snapshot, so a reprint months later matches the reports | Task 12 |
| 7 | (no such type) | `GetPrintData.HandleKiemMonAsync` zeroes every money field on both the ticket header and each item line — `KIEM_MON` is not a bill | Task 3, Task 12 |
| 8 | `TemplateCacheDir`, a writable download target under `C:\ProgramData\` | Read-only `TemplateDir`, defaulting to `Templates` beside the executable | Task 2, Task 11 |
| 9 | DI note left the `TokenProvider` lifetime unresolved ("adjust", "double-check") | Resolved: named `HttpClient` from `IHttpClientFactory` + explicit singleton registration for both `ITokenProvider` and `IRpomApiClient`, so the token cache actually survives | Task 11 |
| 10 | — (confirmation, not a change) | `print_jobs.error_message` is `varchar(1000)`; truncating the reported message at 1000 chars is correct. `GET /api/print/jobs` clamps `take` to 1..100 and defaults to 20, so `Poll.BatchSize` validation of 1..100 matches | Tasks 2, 8 |

---

## Ground rules

- **TDD where it has value.** The API client, the payload models, the template lookup, and config validation are all unit-testable with a mocked `HttpMessageHandler` — test those. The actual DevExpress print call and Windows printer enumeration are integration points — wrap them behind interfaces, test the *orchestration* with a fake, and manually verify the real print on hardware.
- **Every network call goes through one typed client** (`IRpomApiClient`) so it can be faked in tests.
- **No business logic in the `BackgroundService`** beyond the loop skeleton — put testable logic in injectable services.
- **Commit after every task.**

---

## File structure

```
Rpom.PrintService.sln
src/Rpom.PrintService/
├── Rpom.PrintService.csproj
├── Program.cs                          # host builder, DI, Windows Service wiring
├── appsettings.json
├── Templates/                          # the four .repx files ship here, in the build output
│   ├── BEP.repx
│   ├── KIEM_MON.repx
│   ├── TAM_TINH.repx
│   └── KET_THUC.repx
├── Configuration/
│   ├── ApiOptions.cs                   # BaseUrl, Username, Password
│   ├── ScopeOptions.cs                 # CounterId? / KitchenStationId?
│   ├── PollOptions.cs                  # IntervalSeconds, BatchSize
│   └── PrintServiceOptions.cs          # TemplateDir + validation of the above
├── Api/
│   ├── IRpomApiClient.cs               # the whole API surface as one interface
│   ├── RpomApiClient.cs                # HttpClient implementation
│   ├── ApiResult.cs                    # { IsSuccess, Data } envelope
│   ├── ITokenProvider.cs
│   ├── TokenProvider.cs                # login + cache + refresh-on-401
│   └── Contracts/                      # request/response DTOs (wire = camelCase)
│       ├── LoginContracts.cs
│       ├── PrintJobContracts.cs        # PrintJobDto, GetPrintJobsResponse
│       ├── PrintPayload.cs             # the /data payload (Shop/Order/Ticket/Items/Payments)
│       ├── UpdateStatusContracts.cs
│       ├── RegisterPrintersContracts.cs
│       └── PrintConstants.cs
├── Printing/
│   ├── IPrinterEnumerator.cs           # wraps PrinterSettings.InstalledPrinters
│   ├── PrinterEnumerator.cs
│   ├── IReportPrinter.cs               # wraps DevExpress render+print
│   ├── DevExpressReportPrinter.cs
│   └── StaThreadRunner.cs              # marshal an Action onto an STA thread
├── Templates/
│   ├── ITemplateCache.cs               # locate a .repx on disk. No syncing.
│   └── TemplateCache.cs
├── Jobs/
│   ├── IJobProcessor.cs                # process ONE job end-to-end
│   └── JobProcessor.cs
├── Startup/
│   └── StartupTasks.cs                 # register printers + warn on missing templates
└── Worker.cs                           # BackgroundService poll loop

tests/Rpom.PrintService.Tests/
├── Rpom.PrintService.Tests.csproj
├── Configuration/PrintServiceOptionsTests.cs
├── Api/RpomApiClientTests.cs
├── Api/TokenProviderTests.cs
├── Templates/TemplateCacheTests.cs
├── Jobs/JobProcessorTests.cs
└── Fakes/FakeHttpMessageHandler.cs
```

There is deliberately no `TemplateContracts.cs`, no `ITemplateSync` / `TemplateSync`, no `IVersionCursorStore` / `VersionCursorStore`, and no `IPrintedJobStore` / `PrintedJobStore`. If you find yourself creating one of those, stop and re-read "What you are building".

---

## Phase 1 — Solution scaffold

### Task 1: Create solution + projects

- [ ] **Step 1: Create the solution and the two projects**

```bash
dotnet new sln -n Rpom.PrintService
dotnet new worker -n Rpom.PrintService -o src/Rpom.PrintService
dotnet new xunit -n Rpom.PrintService.Tests -o tests/Rpom.PrintService.Tests
dotnet sln add src/Rpom.PrintService/Rpom.PrintService.csproj
dotnet sln add tests/Rpom.PrintService.Tests/Rpom.PrintService.Tests.csproj
dotnet add tests/Rpom.PrintService.Tests reference src/Rpom.PrintService
```

- [ ] **Step 2: Add NuGet packages**

```bash
cd src/Rpom.PrintService
dotnet add package Microsoft.Extensions.Hosting.WindowsServices
dotnet add package Microsoft.Extensions.Http
dotnet add package Serilog.Extensions.Hosting
dotnet add package Serilog.Settings.Configuration
dotnet add package Serilog.Sinks.File
dotnet add package Serilog.Sinks.Console
# DevExpress — 30-day trial; install close to the demo date (see the licensing note above):
dotnet add package DevExpress.Reporting.Core
cd ../../tests/Rpom.PrintService.Tests
dotnet add package NSubstitute
dotnet add package FluentAssertions
```

- [ ] **Step 3: Set the app project to target Windows and enable WinExe**

Edit `src/Rpom.PrintService/Rpom.PrintService.csproj` `<PropertyGroup>`:
```xml
<TargetFramework>net8.0-windows</TargetFramework>
<OutputType>exe</OutputType>
<UseWindowsForms>true</UseWindowsForms>
<Nullable>enable</Nullable>
<ImplicitUsings>enable</ImplicitUsings>
```
`UseWindowsForms` is needed because DevExpress printing pulls in `System.Windows.Forms`/`System.Drawing` printing.

The test project stays `net8.0-windows` too (it references the app):
```xml
<TargetFramework>net8.0-windows</TargetFramework>
```

- [ ] **Step 4: Build**

Run: `dotnet build`
Expected: PASS (empty worker template builds).

- [ ] **Step 5: Commit**

```bash
git init
git add -A
git commit -m "chore: scaffold Rpom.PrintService worker + test projects"
```

---

## Phase 2 — Configuration

### Task 2: Options classes + validation (TDD)

**Files:**
- Create: `src/Rpom.PrintService/Configuration/ApiOptions.cs`
- Create: `src/Rpom.PrintService/Configuration/ScopeOptions.cs`
- Create: `src/Rpom.PrintService/Configuration/PollOptions.cs`
- Create: `src/Rpom.PrintService/Configuration/PrintServiceOptions.cs`
- Test: `tests/Rpom.PrintService.Tests/Configuration/PrintServiceOptionsTests.cs`

`TemplateDir` is **where the shipped `.repx` files live**, not a writable download cache. The service only ever reads from it, so validation checks that it is set and that it exists — never that it is writable.

- [ ] **Step 1: Write the failing test**

`tests/Rpom.PrintService.Tests/Configuration/PrintServiceOptionsTests.cs`:
```csharp
using FluentAssertions;
using Rpom.PrintService.Configuration;
using Xunit;

namespace Rpom.PrintService.Tests.Configuration;

public class PrintServiceOptionsTests
{
    private static PrintServiceOptions Valid() => new()
    {
        Api = new ApiOptions { BaseUrl = "https://x", Username = "print-service", Password = "p" },
        Scope = new ScopeOptions { CounterId = 1, KitchenStationId = null },
        Poll = new PollOptions { IntervalSeconds = 2, BatchSize = 5 },
        TemplateDir = Path.GetTempPath()   // exists on every machine
    };

    [Fact]
    public void Valid_config_passes()
    {
        Valid().Validate().Should().BeEmpty();
    }

    [Fact]
    public void Both_scopes_set_fails()
    {
        var o = Valid();
        o.Scope = new ScopeOptions { CounterId = 1, KitchenStationId = 9 };
        o.Validate().Should().ContainMatch("*exactly one*");
    }

    [Fact]
    public void Neither_scope_set_fails()
    {
        var o = Valid();
        o.Scope = new ScopeOptions { CounterId = null, KitchenStationId = null };
        o.Validate().Should().ContainMatch("*exactly one*");
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public void Missing_base_url_fails(string? url)
    {
        var o = Valid();
        o.Api.BaseUrl = url!;
        o.Validate().Should().ContainMatch("*BaseUrl*");
    }

    [Fact]
    public void Batch_size_out_of_range_fails()
    {
        var o = Valid();
        o.Poll.BatchSize = 0;
        o.Validate().Should().ContainMatch("*BatchSize*");
    }

    [Fact]
    public void Interval_below_one_fails()
    {
        var o = Valid();
        o.Poll.IntervalSeconds = 0;
        o.Validate().Should().ContainMatch("*IntervalSeconds*");
    }

    [Fact]
    public void Empty_template_dir_falls_back_to_the_folder_beside_the_executable()
    {
        var o = Valid();
        o.TemplateDir = "";
        o.ResolvedTemplateDir.Should().Be(Path.Combine(AppContext.BaseDirectory, "Templates"));
    }

    [Fact]
    public void Missing_template_dir_fails()
    {
        var o = Valid();
        o.TemplateDir = Path.Combine(Path.GetTempPath(), "definitely-not-here-" + Guid.NewGuid());
        o.Validate().Should().ContainMatch("*TemplateDir*");
    }
}
```

- [ ] **Step 2: Run — verify fail** (`dotnet test` → won't compile)

- [ ] **Step 3: Implement the options classes**

`Configuration/ApiOptions.cs`:
```csharp
namespace Rpom.PrintService.Configuration;

public sealed class ApiOptions
{
    public string BaseUrl { get; set; } = "";
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
}
```

`Configuration/ScopeOptions.cs`:
```csharp
namespace Rpom.PrintService.Configuration;

public sealed class ScopeOptions
{
    public int? CounterId { get; set; }
    public int? KitchenStationId { get; set; }

    public bool IsCounter => CounterId is not null;
}
```

`Configuration/PollOptions.cs`:
```csharp
namespace Rpom.PrintService.Configuration;

public sealed class PollOptions
{
    public int IntervalSeconds { get; set; } = 2;
    public int BatchSize { get; set; } = 5;
}
```

`Configuration/PrintServiceOptions.cs`:
```csharp
namespace Rpom.PrintService.Configuration;

public sealed class PrintServiceOptions
{
    public const string SectionName = ""; // bound from root

    public ApiOptions Api { get; set; } = new();
    public ScopeOptions Scope { get; set; } = new();
    public PollOptions Poll { get; set; } = new();

    /// <summary>
    ///     Where the shipped .repx layouts live. Read-only to this service —
    ///     templates are static files, never downloaded. Empty means the
    ///     "Templates" folder beside the executable.
    /// </summary>
    public string TemplateDir { get; set; } = "";

    public string ResolvedTemplateDir =>
        string.IsNullOrWhiteSpace(TemplateDir)
            ? Path.Combine(AppContext.BaseDirectory, "Templates")
            : TemplateDir;

    /// <summary>Returns human-readable errors; empty = valid.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(Api.BaseUrl)) errors.Add("Api.BaseUrl is required.");
        if (string.IsNullOrWhiteSpace(Api.Username)) errors.Add("Api.Username is required.");
        if (string.IsNullOrWhiteSpace(Api.Password)) errors.Add("Api.Password is required.");

        bool hasCounter = Scope.CounterId is not null;
        bool hasKitchen = Scope.KitchenStationId is not null;
        if (hasCounter == hasKitchen)
            errors.Add("Scope must set exactly one of CounterId or KitchenStationId.");

        if (Poll.IntervalSeconds < 1) errors.Add("Poll.IntervalSeconds must be >= 1.");
        // The API clamps `take` to 1..100, so anything outside that is a config error.
        if (Poll.BatchSize is < 1 or > 100) errors.Add("Poll.BatchSize must be between 1 and 100.");

        if (!Directory.Exists(ResolvedTemplateDir))
            errors.Add($"TemplateDir '{ResolvedTemplateDir}' does not exist.");

        return errors;
    }
}
```

- [ ] **Step 4: Run — verify pass** (`dotnet test`)

- [ ] **Step 5: Commit** — `feat: config options + validation`

---

## Phase 3 — API layer

### Task 3: API contracts (DTOs)

**Files:**
- Create everything under `src/Rpom.PrintService/Api/Contracts/` + `Api/ApiResult.cs`

These are pure data. No test needed beyond the client tests in Task 5.

- [ ] **Step 1: ApiResult envelope**

Every successful RPOM response is wrapped in `{ "isSuccess": true, "data": { ... } }`. Failures come back as RFC 7807 ProblemDetails with a 4xx status, which the client turns into an exception (or `null`, for a 404 on `/data`).

`Api/ApiResult.cs`:
```csharp
namespace Rpom.PrintService.Api;

public sealed class ApiResult<T>
{
    public bool IsSuccess { get; set; }
    public T? Data { get; set; }
}
```

- [ ] **Step 2: Login contracts**

`Api/Contracts/LoginContracts.cs`:
```csharp
namespace Rpom.PrintService.Api.Contracts;

public sealed record LoginRequest(string Username, string Password);

public sealed record LoginResponse(
    string AccessToken,
    DateTime ExpiresAt,
    int StaffAccountId,
    string Username,
    string FullName,
    string RoleCode);
```

- [ ] **Step 3: Print job contracts**

Mirrors `GetPrintJobs.Response(IReadOnlyList<Job> Jobs)` / `Job(long PrintJobId, string PrintType, string EntityType, long EntityId, string PrinterName, DateTime CreatedAt)`.

`Api/Contracts/PrintJobContracts.cs`:
```csharp
namespace Rpom.PrintService.Api.Contracts;

public sealed record PrintJobDto(
    long PrintJobId,
    string PrintType,
    string EntityType,
    long EntityId,
    string PrinterName,
    DateTime CreatedAt);

public sealed record GetPrintJobsResponse(IReadOnlyList<PrintJobDto> Jobs);
```

- [ ] **Step 4: The print-data payload**

This must match `GetPrintData.Response` field for field. Which parts are populated depends on the print type:

| Print type | `Shop` | `Order` | `Ticket` | `Items` | `Payments` |
|---|---|---|---|---|---|
| `BEP` | yes | yes | **null** | 1 line, money fields 0 | null |
| `KIEM_MON` | yes | null | yes, **all money 0** | all lines, **all money 0** | null |
| `TAM_TINH` | yes | null | yes, live totals | all lines with prices | null |
| `KET_THUC` | yes | null | yes, from the frozen invoice | invoice lines | yes |

`Api/Contracts/PrintPayload.cs`:
```csharp
namespace Rpom.PrintService.Api.Contracts;

public sealed class PrintPayload
{
    public ShopInfo Shop { get; set; } = new();

    /// <summary>Populated for BEP only; null for the three ticket-scoped types.</summary>
    public OrderInfo? Order { get; set; }

    /// <summary>Null for BEP; populated for KIEM_MON, TAM_TINH and KET_THUC.</summary>
    public TicketInfo? Ticket { get; set; }

    public List<ItemLine> Items { get; set; } = new();

    /// <summary>Populated for KET_THUC only — successful payments on the ticket.</summary>
    public List<PaymentLine>? Payments { get; set; }
}

public sealed class ShopInfo
{
    public string Name { get; set; } = "";
    public string? Address { get; set; }
    public string? Phone { get; set; }
    public string? TaxCode { get; set; }
}

public sealed class OrderInfo
{
    public short OrderNumber { get; set; }
    public DateTime? SentAt { get; set; }
    public string TicketCode { get; set; } = "";
    public string TableCode { get; set; } = "";
    public string AreaName { get; set; } = "";
}

public sealed class TicketInfo
{
    public string Code { get; set; } = "";
    public string TableCode { get; set; } = "";
    public string AreaName { get; set; } = "";
    public short GuestCount { get; set; }
    public DateTime? OpenedAt { get; set; }
    public string? WaiterName { get; set; }
    public decimal Subtotal { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal ServiceChargeAmount { get; set; }
    public decimal VatAmount { get; set; }
    public decimal TotalAmount { get; set; }
    public decimal RoundingAdjustment { get; set; }
    public decimal PaidAmount { get; set; }
    public decimal ChangeAmount { get; set; }
}

public sealed class ItemLine
{
    public string ItemName { get; set; } = "";
    public decimal Quantity { get; set; }
    public string? UomCode { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal TotalAmount { get; set; }
    public int DisplayOrder { get; set; }

    /// <summary>The parent combo name, set only on BEP slips for set-menu components.</summary>
    public string? SetMenuName { get; set; }

    public string? Notes { get; set; }
}

public sealed class PaymentLine
{
    public string MethodName { get; set; } = "";
    public decimal Amount { get; set; }
}
```
> `PrintPayload` and its children are **mutable classes with parameterless constructors** (not records) because DevExpress's Object Data Source binds to public properties and needs a default ctor.

- [ ] **Step 5: Remaining contracts**

`Api/Contracts/UpdateStatusContracts.cs`:
```csharp
namespace Rpom.PrintService.Api.Contracts;

public sealed record UpdateStatusRequest(string Status, string? ErrorMessage);
```

`Api/Contracts/RegisterPrintersContracts.cs`:
```csharp
namespace Rpom.PrintService.Api.Contracts;

public sealed record PrinterInfoDto(string PrinterName, string? IpAddress);

public sealed record RegisterPrintersRequest(
    int? CounterId, int? KitchenStationId, IReadOnlyList<PrinterInfoDto> Printers);
```

- [ ] **Step 6: Constants for the string enums**

Four print types. `KIEM_MON` is a first-class type everywhere the other three appear.

`Api/Contracts/PrintConstants.cs`:
```csharp
namespace Rpom.PrintService.Api.Contracts;

public static class PrintType
{
    public const string TamTinh = "TAM_TINH";
    public const string KetThuc = "KET_THUC";
    public const string Bep = "BEP";
    public const string KiemMon = "KIEM_MON";

    /// <summary>Every type the service ships a template for. Used by the startup check.</summary>
    public static readonly IReadOnlyList<string> All = new[] { TamTinh, KetThuc, Bep, KiemMon };
}

public static class PrintEntityType
{
    public const string Ticket = "TICKET";
    public const string OrderItem = "ORDER_ITEM";
    public const string OrderItemDetail = "ORDER_ITEM_DETAIL";
}

public static class PrintJobStatus
{
    public const string Printed = "PRINTED";
    public const string Failed = "FAILED";
}
```

- [ ] **Step 7: Build + commit** — `feat: API contract DTOs`

---

### Task 4: FakeHttpMessageHandler + TokenProvider (TDD)

**Files:**
- Create: `tests/Rpom.PrintService.Tests/Fakes/FakeHttpMessageHandler.cs`
- Create: `src/Rpom.PrintService/Api/ITokenProvider.cs`, `TokenProvider.cs`
- Test: `tests/Rpom.PrintService.Tests/Api/TokenProviderTests.cs`

The credentials are real: username `print-service`, seeded by `AccessSeeder.SeedPrintServiceAccountAsync`, holding exactly the `print:service_access` permission. Its password is whatever the API was seeded with under `Bootstrap:PrintServicePassword`. Verified behaviour against a running API: login returns a token, `GET /api/print/jobs` returns 200, `GET /api/items` returns 403.

- [ ] **Step 1: Fake handler for tests**

`tests/Rpom.PrintService.Tests/Fakes/FakeHttpMessageHandler.cs`:
```csharp
using System.Net;

namespace Rpom.PrintService.Tests.Fakes;

/// <summary>Queues responses and records requests, so we can unit-test HttpClient code.</summary>
public sealed class FakeHttpMessageHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;
    public List<HttpRequestMessage> Requests { get; } = new();

    public FakeHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        => _responder = responder;

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        return Task.FromResult(_responder(request));
    }

    public static HttpResponseMessage Json(HttpStatusCode code, string json)
        => new(code) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
}
```

- [ ] **Step 2: Write TokenProvider tests**

`tests/Rpom.PrintService.Tests/Api/TokenProviderTests.cs`:
```csharp
using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Rpom.PrintService.Api;
using Rpom.PrintService.Configuration;
using Rpom.PrintService.Tests.Fakes;
using Xunit;

namespace Rpom.PrintService.Tests.Api;

public class TokenProviderTests
{
    private static IOptions<PrintServiceOptions> Opts() => Options.Create(new PrintServiceOptions
    {
        Api = new ApiOptions { BaseUrl = "https://api.test", Username = "print-service", Password = "p" }
    });

    private const string LoginJson = """
        { "isSuccess": true, "data": {
            "accessToken": "TOKEN123",
            "expiresAt": "2999-01-01T00:00:00Z",
            "staffAccountId": 1, "username": "print-service",
            "fullName": "Print Service", "roleCode": "ADMIN_VENDOR" } }
        """;

    [Fact]
    public async Task First_call_logs_in_and_returns_token()
    {
        var handler = new FakeHttpMessageHandler(_ => FakeHttpMessageHandler.Json(HttpStatusCode.OK, LoginJson));
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.test") };
        var sut = new TokenProvider(http, Opts());

        var token = await sut.GetTokenAsync(CancellationToken.None);

        token.Should().Be("TOKEN123");
        handler.Requests.Should().ContainSingle(r => r.RequestUri!.AbsolutePath == "/api/auth/login");
    }

    [Fact]
    public async Task Second_call_reuses_cached_token_without_relogin()
    {
        var handler = new FakeHttpMessageHandler(_ => FakeHttpMessageHandler.Json(HttpStatusCode.OK, LoginJson));
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.test") };
        var sut = new TokenProvider(http, Opts());

        await sut.GetTokenAsync(CancellationToken.None);
        await sut.GetTokenAsync(CancellationToken.None);

        handler.Requests.Count(r => r.RequestUri!.AbsolutePath == "/api/auth/login").Should().Be(1);
    }

    [Fact]
    public async Task Invalidate_forces_relogin()
    {
        var handler = new FakeHttpMessageHandler(_ => FakeHttpMessageHandler.Json(HttpStatusCode.OK, LoginJson));
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.test") };
        var sut = new TokenProvider(http, Opts());

        await sut.GetTokenAsync(CancellationToken.None);
        sut.Invalidate();
        await sut.GetTokenAsync(CancellationToken.None);

        handler.Requests.Count(r => r.RequestUri!.AbsolutePath == "/api/auth/login").Should().Be(2);
    }
}
```

- [ ] **Step 3: Run — verify fail**

- [ ] **Step 4: Implement TokenProvider**

`Api/ITokenProvider.cs`:
```csharp
namespace Rpom.PrintService.Api;

public interface ITokenProvider
{
    Task<string> GetTokenAsync(CancellationToken ct);
    void Invalidate();
}
```

`Api/TokenProvider.cs`:
```csharp
using System.Net.Http.Json;
using Microsoft.Extensions.Options;
using Rpom.PrintService.Api.Contracts;
using Rpom.PrintService.Configuration;

namespace Rpom.PrintService.Api;

public sealed class TokenProvider(HttpClient http, IOptions<PrintServiceOptions> options) : ITokenProvider
{
    private readonly ApiOptions _api = options.Value.Api;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _token;
    private DateTime _expiresAt = DateTime.MinValue;

    public async Task<string> GetTokenAsync(CancellationToken ct)
    {
        // Refresh a minute before expiry to avoid edge races.
        if (_token is not null && DateTime.UtcNow < _expiresAt.AddMinutes(-1))
            return _token;

        await _gate.WaitAsync(ct);
        try
        {
            if (_token is not null && DateTime.UtcNow < _expiresAt.AddMinutes(-1))
                return _token;

            var resp = await http.PostAsJsonAsync("api/auth/login",
                new LoginRequest(_api.Username, _api.Password), ct);
            resp.EnsureSuccessStatusCode();

            var body = await resp.Content.ReadFromJsonAsync<ApiResult<LoginResponse>>(cancellationToken: ct)
                       ?? throw new InvalidOperationException("Empty login response.");
            if (!body.IsSuccess || body.Data is null)
                throw new InvalidOperationException("Login failed.");

            _token = body.Data.AccessToken;
            _expiresAt = body.Data.ExpiresAt;
            return _token;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Invalidate()
    {
        _token = null;
        _expiresAt = DateTime.MinValue;
    }
}
```

- [ ] **Step 5: Run — verify pass. Commit** — `feat: TokenProvider with login caching + tests`

---

### Task 5: RpomApiClient (TDD)

**Files:**
- Create: `src/Rpom.PrintService/Api/IRpomApiClient.cs`, `RpomApiClient.cs`
- Test: `tests/Rpom.PrintService.Tests/Api/RpomApiClientTests.cs`

Four methods, one per service endpoint. There is no template call — templates are files on disk.

| Method | Verb + route |
|---|---|
| `RegisterPrintersAsync` | `POST /api/print/printers/register` |
| `GetPendingJobsAsync` | `GET /api/print/jobs?counterId=\|kitchenStationId=&take=` |
| `GetPrintDataAsync` | `GET /api/print/data?type=&entityType=&entityId=` |
| `UpdateJobStatusAsync` | `POST /api/print/jobs/{id}/status` |

- [ ] **Step 1: Define the interface**

`Api/IRpomApiClient.cs`:
```csharp
using Rpom.PrintService.Api.Contracts;

namespace Rpom.PrintService.Api;

public interface IRpomApiClient
{
    Task<IReadOnlyList<PrintJobDto>> GetPendingJobsAsync(
        int? counterId, int? kitchenStationId, int take, CancellationToken ct);

    Task<PrintPayload?> GetPrintDataAsync(
        string printType, string entityType, long entityId, CancellationToken ct);

    Task UpdateJobStatusAsync(long printJobId, string status, string? errorMessage, CancellationToken ct);

    Task RegisterPrintersAsync(
        int? counterId, int? kitchenStationId, IReadOnlyList<PrinterInfoDto> printers, CancellationToken ct);
}
```

- [ ] **Step 2: Write the tests**

`tests/Rpom.PrintService.Tests/Api/RpomApiClientTests.cs` — cover:
1. `GetPendingJobsAsync` builds the right URL (`/api/print/jobs?counterId=1&take=5`) and parses the `jobs` array.
2. `GetPendingJobsAsync` with a kitchen scope builds `/api/print/jobs?kitchenStationId=3&take=5`.
3. `GetPrintDataAsync` parses a full `TAM_TINH` payload and populates `Ticket` + `Items`, leaves `Order`/`Payments` null.
4. `GetPrintDataAsync` returns `null` on a 404 (the backend returns `PrintJob.EntityNotFound` as a 404 ProblemDetails when the ticket/order item is gone).
5. `UpdateJobStatusAsync` POSTs to `/api/print/jobs/{id}/status` with `{status, errorMessage}`.
6. Every request carries `Authorization: Bearer <token>` (assert the header — use a fake `ITokenProvider` returning "T").
7. A `401` on a data call triggers `ITokenProvider.Invalidate()` and one retry.

```csharp
using System.Net;
using FluentAssertions;
using NSubstitute;
using Rpom.PrintService.Api;
using Rpom.PrintService.Api.Contracts;
using Rpom.PrintService.Tests.Fakes;
using Xunit;

namespace Rpom.PrintService.Tests.Api;

public class RpomApiClientTests
{
    private static (RpomApiClient sut, FakeHttpMessageHandler handler, ITokenProvider tokens) Make(
        Func<HttpRequestMessage, HttpResponseMessage> responder)
    {
        var handler = new FakeHttpMessageHandler(responder);
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.test") };
        var token = Substitute.For<ITokenProvider>();
        token.GetTokenAsync(Arg.Any<CancellationToken>()).Returns("T");
        return (new RpomApiClient(http, token), handler, token);
    }

    [Fact]
    public async Task GetPendingJobs_builds_url_and_parses()
    {
        const string json = """
            { "isSuccess": true, "data": { "jobs": [
                { "printJobId": 1, "printType": "BEP", "entityType": "ORDER_ITEM",
                  "entityId": 55, "printerName": "P1", "createdAt": "2026-07-01T10:00:00Z" } ] } }
            """;
        var (sut, handler, _) = Make(_ => FakeHttpMessageHandler.Json(HttpStatusCode.OK, json));

        var jobs = await sut.GetPendingJobsAsync(counterId: 1, kitchenStationId: null, take: 5, CancellationToken.None);

        jobs.Should().ContainSingle();
        jobs[0].PrinterName.Should().Be("P1");
        var req = handler.Requests.Single();
        req.RequestUri!.PathAndQuery.Should().Be("/api/print/jobs?counterId=1&take=5");
        req.Headers.Authorization!.ToString().Should().Be("Bearer T");
    }

    [Fact]
    public async Task GetPendingJobs_uses_kitchen_scope_when_counter_is_null()
    {
        const string json = """{ "isSuccess": true, "data": { "jobs": [] } }""";
        var (sut, handler, _) = Make(_ => FakeHttpMessageHandler.Json(HttpStatusCode.OK, json));

        await sut.GetPendingJobsAsync(counterId: null, kitchenStationId: 3, take: 5, CancellationToken.None);

        handler.Requests.Single().RequestUri!.PathAndQuery
            .Should().Be("/api/print/jobs?kitchenStationId=3&take=5");
    }

    [Fact]
    public async Task GetPrintData_parses_a_tam_tinh_payload()
    {
        const string json = """
            { "isSuccess": true, "data": {
                "shop": { "name": "Nha Hang A", "address": "1 Le Loi", "phone": "0900", "taxCode": "123" },
                "order": null,
                "ticket": { "code": "T-001", "tableCode": "B01", "areaName": "Tang 1",
                            "guestCount": 4, "openedAt": "2026-08-07T10:00:00Z", "waiterName": "An",
                            "subtotal": 100000, "discountAmount": 0, "serviceChargeAmount": 5000,
                            "vatAmount": 10500, "totalAmount": 115500, "roundingAdjustment": 0,
                            "paidAmount": 0, "changeAmount": 0 },
                "items": [ { "itemName": "Pho bo", "quantity": 2, "uomCode": "TO",
                             "unitPrice": 50000, "totalAmount": 100000, "displayOrder": 1,
                             "setMenuName": null, "notes": null } ],
                "payments": null } }
            """;
        var (sut, handler, _) = Make(_ => FakeHttpMessageHandler.Json(HttpStatusCode.OK, json));

        var payload = await sut.GetPrintDataAsync(
            PrintType.TamTinh, PrintEntityType.Ticket, 42, CancellationToken.None);

        payload.Should().NotBeNull();
        payload!.Shop.Name.Should().Be("Nha Hang A");
        payload.Ticket!.TotalAmount.Should().Be(115500);
        payload.Items.Should().ContainSingle(i => i.ItemName == "Pho bo");
        payload.Order.Should().BeNull();
        payload.Payments.Should().BeNull();
        handler.Requests.Single().RequestUri!.PathAndQuery
            .Should().Be("/api/print/data?type=TAM_TINH&entityType=TICKET&entityId=42");
    }

    [Fact]
    public async Task GetPrintData_returns_null_on_404()
    {
        var (sut, _, _) = Make(_ => new HttpResponseMessage(HttpStatusCode.NotFound));

        var payload = await sut.GetPrintDataAsync(
            PrintType.KiemMon, PrintEntityType.Ticket, 999, CancellationToken.None);

        payload.Should().BeNull();
    }

    [Fact]
    public async Task UpdateJobStatus_posts_to_the_status_route()
    {
        const string json = """{ "isSuccess": true, "data": { "ok": true } }""";
        var (sut, handler, _) = Make(_ => FakeHttpMessageHandler.Json(HttpStatusCode.OK, json));

        await sut.UpdateJobStatusAsync(1001, PrintJobStatus.Failed, "Printer offline", CancellationToken.None);

        var req = handler.Requests.Single();
        req.Method.Should().Be(HttpMethod.Post);
        req.RequestUri!.AbsolutePath.Should().Be("/api/print/jobs/1001/status");
        (await req.Content!.ReadAsStringAsync()).Should().Contain("Printer offline");
    }

    [Fact]
    public async Task RegisterPrinters_posts_the_scope_and_the_list()
    {
        const string json = """{ "isSuccess": true, "data": { "activeCount": 2 } }""";
        var (sut, handler, _) = Make(_ => FakeHttpMessageHandler.Json(HttpStatusCode.OK, json));

        await sut.RegisterPrintersAsync(counterId: 1, kitchenStationId: null,
            new[] { new PrinterInfoDto("P1", null), new PrinterInfoDto("P2", "10.0.0.5") },
            CancellationToken.None);

        var req = handler.Requests.Single();
        req.Method.Should().Be(HttpMethod.Post);
        req.RequestUri!.AbsolutePath.Should().Be("/api/print/printers/register");
        (await req.Content!.ReadAsStringAsync()).Should().Contain("P2");
    }

    [Fact]
    public async Task Unauthorized_invalidates_the_token_and_retries_once()
    {
        int calls = 0;
        var (sut, handler, tokens) = Make(_ =>
        {
            calls++;
            return calls == 1
                ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
                : FakeHttpMessageHandler.Json(HttpStatusCode.OK,
                    """{ "isSuccess": true, "data": { "jobs": [] } }""");
        });

        await sut.GetPendingJobsAsync(1, null, 5, CancellationToken.None);

        tokens.Received(1).Invalidate();
        handler.Requests.Should().HaveCount(2);
    }
}
```

- [ ] **Step 3: Run — verify fail**

- [ ] **Step 4: Implement the client**

`Api/RpomApiClient.cs`:
```csharp
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Rpom.PrintService.Api.Contracts;

namespace Rpom.PrintService.Api;

public sealed class RpomApiClient(HttpClient http, ITokenProvider tokens) : IRpomApiClient
{
    public async Task<IReadOnlyList<PrintJobDto>> GetPendingJobsAsync(
        int? counterId, int? kitchenStationId, int take, CancellationToken ct)
    {
        var scope = counterId is not null ? $"counterId={counterId}" : $"kitchenStationId={kitchenStationId}";
        var url = $"api/print/jobs?{scope}&take={take}";
        var body = await SendAsync<ApiResult<GetPrintJobsResponse>>(HttpMethod.Get, url, null, ct);
        return body?.Data?.Jobs ?? Array.Empty<PrintJobDto>();
    }

    public async Task<PrintPayload?> GetPrintDataAsync(
        string printType, string entityType, long entityId, CancellationToken ct)
    {
        var url = $"api/print/data?type={printType}&entityType={entityType}&entityId={entityId}";
        var body = await SendAsync<ApiResult<PrintPayload>>(HttpMethod.Get, url, null, ct, allow404: true);
        return body?.Data;
    }

    public async Task UpdateJobStatusAsync(long printJobId, string status, string? errorMessage, CancellationToken ct)
    {
        var url = $"api/print/jobs/{printJobId}/status";
        await SendAsync<ApiResult<object>>(HttpMethod.Post, url,
            new UpdateStatusRequest(status, errorMessage), ct);
    }

    public async Task RegisterPrintersAsync(
        int? counterId, int? kitchenStationId, IReadOnlyList<PrinterInfoDto> printers, CancellationToken ct)
    {
        await SendAsync<ApiResult<object>>(HttpMethod.Post, "api/print/printers/register",
            new RegisterPrintersRequest(counterId, kitchenStationId, printers), ct);
    }

    private async Task<T?> SendAsync<T>(
        HttpMethod method, string url, object? body, CancellationToken ct, bool allow404 = false)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            using var req = new HttpRequestMessage(method, url);
            if (body is not null) req.Content = JsonContent.Create(body);
            var token = await tokens.GetTokenAsync(ct);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using var resp = await http.SendAsync(req, ct);

            if (resp.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
            {
                tokens.Invalidate();
                continue; // retry once with a fresh token
            }
            if (allow404 && resp.StatusCode == HttpStatusCode.NotFound)
                return default;

            resp.EnsureSuccessStatusCode();
            if (resp.Content.Headers.ContentLength == 0) return default;
            return await resp.Content.ReadFromJsonAsync<T>(cancellationToken: ct);
        }
        throw new HttpRequestException($"Unauthorized after retry: {method} {url}");
    }
}
```

- [ ] **Step 5: Run — verify pass. Commit** — `feat: RpomApiClient + tests`

---

## Phase 4 — Templates on disk

### Task 6: TemplateCache — read-only disk lookup (TDD)

**Files:**
- Create: `src/Rpom.PrintService/Templates/ITemplateCache.cs`, `TemplateCache.cs`
- Test: `tests/Rpom.PrintService.Tests/Templates/TemplateCacheTests.cs`

The `.repx` files ship with the build. This type does one thing: turn a print type into a file path, or report that there isn't one. It never writes, downloads, or versions anything.

- [ ] **Step 1: Write the failing test**

`tests/Rpom.PrintService.Tests/Templates/TemplateCacheTests.cs`:
```csharp
using FluentAssertions;
using Rpom.PrintService.Templates;

namespace Rpom.PrintService.Tests.Templates;

public sealed class TemplateCacheTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

    public TemplateCacheTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Resolves_the_repx_path_for_a_print_type()
    {
        string expected = Path.Combine(_dir, "BEP.repx");
        File.WriteAllText(expected, "<XtraReportsLayoutSerializer />");

        var sut = new TemplateCache(_dir);

        sut.TryGetPath("BEP", out string? path).Should().BeTrue();
        path.Should().Be(expected);
    }

    [Fact]
    public void Reports_a_missing_template_rather_than_throwing()
    {
        var sut = new TemplateCache(_dir);

        sut.TryGetPath("KIEM_MON", out string? path).Should().BeFalse();
        path.Should().BeNull();
    }
}
```

- [ ] **Step 2: Run — verify it fails** (`dotnet test` → won't compile, `TemplateCache` does not exist)

- [ ] **Step 3: Implement**

`src/Rpom.PrintService/Templates/ITemplateCache.cs`:
```csharp
namespace Rpom.PrintService.Templates;

/// <summary>
///     Locates the .repx layout shipped with the service. Templates are static
///     files on disk — there is no download or sync.
/// </summary>
public interface ITemplateCache
{
    /// <summary>True when a layout exists for this print type.</summary>
    bool TryGetPath(string printType, out string? path);
}
```

`src/Rpom.PrintService/Templates/TemplateCache.cs`:
```csharp
namespace Rpom.PrintService.Templates;

public sealed class TemplateCache(string templateDir) : ITemplateCache
{
    public bool TryGetPath(string printType, out string? path)
    {
        string candidate = Path.Combine(templateDir, $"{printType}.repx");
        if (File.Exists(candidate))
        {
            path = candidate;
            return true;
        }

        path = null;
        return false;
    }
}
```

- [ ] **Step 4: Run — verify both tests pass**

- [ ] **Step 5: Commit** — `feat: template lookup from disk`

---

## Phase 5 — Printing + job processing

### Task 7: STA runner + DevExpress printer (integration wrappers)

These wrap non-testable Windows/DevExpress calls behind interfaces. No unit test — verified on hardware in Task 13. Keep them tiny.

Reminder: DevExpress runs under the **30-day trial** here, so every page carries a trial watermark, and the clock starts the day you install it. Install close to the demo date.

**Files:**
- Create: `src/Rpom.PrintService/Printing/StaThreadRunner.cs`
- Create: `src/Rpom.PrintService/Printing/IReportPrinter.cs`, `DevExpressReportPrinter.cs`
- Create: `src/Rpom.PrintService/Printing/IPrinterEnumerator.cs`, `PrinterEnumerator.cs`

- [ ] **Step 1: STA runner**

`Printing/StaThreadRunner.cs`:
```csharp
namespace Rpom.PrintService.Printing;

public static class StaThreadRunner
{
    /// <summary>Runs an action on a dedicated STA thread and rethrows any exception.</summary>
    public static void Run(Action action)
    {
        Exception? captured = null;
        var t = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { captured = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (captured is not null) throw captured;
    }
}
```

- [ ] **Step 2: Report printer**

`Printing/IReportPrinter.cs`:
```csharp
using Rpom.PrintService.Api.Contracts;

namespace Rpom.PrintService.Printing;

public interface IReportPrinter
{
    /// <summary>Loads the .repx at repxPath, binds payload, prints to printerName. Throws on failure.</summary>
    void Print(string repxPath, PrintPayload payload, string printerName);
}
```

`Printing/DevExpressReportPrinter.cs`:
```csharp
using DevExpress.XtraReports.UI;
using Rpom.PrintService.Api.Contracts;

namespace Rpom.PrintService.Printing;

public sealed class DevExpressReportPrinter : IReportPrinter
{
    public void Print(string repxPath, PrintPayload payload, string printerName)
    {
        StaThreadRunner.Run(() =>
        {
            using var report = new XtraReport();
            report.LoadLayoutFromXml(repxPath);

            // One-element list so header bands bind directly (Shop.Name, Ticket.Code, ...)
            // and Items/Payments detail bands iterate their collections.
            report.DataSource = new List<PrintPayload> { payload };
            report.DataMember = string.Empty;

            report.PrinterName = printerName;
            report.CreateDocument();
            report.Print(); // to the Windows spooler
        });
    }
}
```
> If `LoadLayoutFromXml` throws on your DevExpress version because the `.repx` was saved in a different format, use `report.LoadLayout(stream)` with a `FileStream` instead. Confirm against your installed DevExpress version's docs.

- [ ] **Step 3: Printer enumerator**

`Printing/IPrinterEnumerator.cs`:
```csharp
namespace Rpom.PrintService.Printing;

public interface IPrinterEnumerator
{
    IReadOnlyList<string> GetInstalledPrinterNames();
}
```

`Printing/PrinterEnumerator.cs`:
```csharp
using System.Drawing.Printing;

namespace Rpom.PrintService.Printing;

public sealed class PrinterEnumerator : IPrinterEnumerator
{
    public IReadOnlyList<string> GetInstalledPrinterNames()
        => PrinterSettings.InstalledPrinters.Cast<string>().ToList();
}
```

- [ ] **Step 4: Build + commit** — `feat: DevExpress print + STA runner + printer enumeration wrappers`

---

### Task 8: JobProcessor (TDD — the heart of the loop)

Processes exactly one job end-to-end. This is where the logic that deserves testing lives.

There is **no persistent printed-job store**. If the print succeeds and the status report then fails, the job stays `PENDING` server-side and will print again on a later poll. That duplicate is an accepted trade-off. The only dedupe is the in-memory in-flight guard in `Worker` (Task 10), which stops the same job being handled twice inside one process.

A missing template is a **permanent** failure: report `FAILED` and move on. Never retry, never try to fetch a template — there is nowhere to fetch it from.

**Files:**
- Create: `src/Rpom.PrintService/Jobs/IJobProcessor.cs`, `JobProcessor.cs`
- Test: `tests/Rpom.PrintService.Tests/Jobs/JobProcessorTests.cs`

- [ ] **Step 1: Write the tests**

Cover:
1. **Happy path:** fetch data → print → report `PRINTED`.
2. **Data 404:** `GetPrintDataAsync` returns null → report `FAILED`, do not print.
3. **Missing template:** `TryGetPath` returns false → report `FAILED` with a clear message, do not print, do not fetch again.
4. **Printer throws:** `IReportPrinter.Print` throws → report `FAILED` with the exception message.
5. **`KIEM_MON` flows through the same path** as any other type, using its own template.

`tests/Rpom.PrintService.Tests/Jobs/JobProcessorTests.cs`:
```csharp
using FluentAssertions;
using NSubstitute;
using Rpom.PrintService.Api;
using Rpom.PrintService.Api.Contracts;
using Rpom.PrintService.Jobs;
using Rpom.PrintService.Printing;
using Rpom.PrintService.Templates;
using Xunit;

namespace Rpom.PrintService.Tests.Jobs;

public class JobProcessorTests
{
    private static PrintJobDto Job(string type = PrintType.Bep, string et = PrintEntityType.OrderItem)
        => new(1001, type, et, 55, "P1", DateTime.UtcNow);

    private static (JobProcessor sut, IRpomApiClient api, IReportPrinter printer, ITemplateCache cache) Make()
    {
        var api = Substitute.For<IRpomApiClient>();
        var printer = Substitute.For<IReportPrinter>();
        var cache = Substitute.For<ITemplateCache>();
        var sut = new JobProcessor(api, printer, cache,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<JobProcessor>.Instance);
        return (sut, api, printer, cache);
    }

    /// <summary>NSubstitute helper for the TryGetPath(out) pattern.</summary>
    private static void HasTemplate(ITemplateCache cache, string printType, string path)
        => cache.TryGetPath(printType, out Arg.Any<string?>())
            .Returns(call => { call[1] = path; return true; });

    private static void NoTemplate(ITemplateCache cache, string printType)
        => cache.TryGetPath(printType, out Arg.Any<string?>())
            .Returns(call => { call[1] = null; return false; });

    [Fact]
    public async Task Happy_path_prints_and_reports_printed()
    {
        var (sut, api, printer, cache) = Make();
        HasTemplate(cache, PrintType.Bep, @"C:\t\BEP.repx");
        api.GetPrintDataAsync(PrintType.Bep, PrintEntityType.OrderItem, 55, Arg.Any<CancellationToken>())
            .Returns(new PrintPayload());

        await sut.ProcessAsync(Job(), CancellationToken.None);

        printer.Received(1).Print(@"C:\t\BEP.repx", Arg.Any<PrintPayload>(), "P1");
        await api.Received(1).UpdateJobStatusAsync(1001, PrintJobStatus.Printed, null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Kiem_mon_uses_its_own_template()
    {
        var (sut, api, printer, cache) = Make();
        HasTemplate(cache, PrintType.KiemMon, @"C:\t\KIEM_MON.repx");
        api.GetPrintDataAsync(PrintType.KiemMon, PrintEntityType.Ticket, 55, Arg.Any<CancellationToken>())
            .Returns(new PrintPayload());

        await sut.ProcessAsync(Job(PrintType.KiemMon, PrintEntityType.Ticket), CancellationToken.None);

        printer.Received(1).Print(@"C:\t\KIEM_MON.repx", Arg.Any<PrintPayload>(), "P1");
        await api.Received(1).UpdateJobStatusAsync(1001, PrintJobStatus.Printed, null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Missing_template_reports_failed_without_fetching_data()
    {
        var (sut, api, printer, cache) = Make();
        NoTemplate(cache, PrintType.Bep);

        await sut.ProcessAsync(Job(), CancellationToken.None);

        printer.DidNotReceive().Print(Arg.Any<string>(), Arg.Any<PrintPayload>(), Arg.Any<string>());
        await api.DidNotReceive().GetPrintDataAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<long>(), Arg.Any<CancellationToken>());
        await api.Received(1).UpdateJobStatusAsync(1001, PrintJobStatus.Failed,
            Arg.Is<string>(s => s.Contains("No template file")), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Missing_data_reports_failed()
    {
        var (sut, api, printer, cache) = Make();
        HasTemplate(cache, PrintType.Bep, @"C:\t\BEP.repx");
        api.GetPrintDataAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<long>(), Arg.Any<CancellationToken>())
            .Returns((PrintPayload?)null);

        await sut.ProcessAsync(Job(), CancellationToken.None);

        printer.DidNotReceive().Print(Arg.Any<string>(), Arg.Any<PrintPayload>(), Arg.Any<string>());
        await api.Received(1).UpdateJobStatusAsync(1001, PrintJobStatus.Failed,
            Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Printer_throws_reports_failed_with_the_message()
    {
        var (sut, api, printer, cache) = Make();
        HasTemplate(cache, PrintType.Bep, @"C:\t\BEP.repx");
        api.GetPrintDataAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<long>(), Arg.Any<CancellationToken>())
            .Returns(new PrintPayload());
        printer.When(p => p.Print(Arg.Any<string>(), Arg.Any<PrintPayload>(), Arg.Any<string>()))
            .Do(_ => throw new InvalidOperationException("Printer offline"));

        await sut.ProcessAsync(Job(), CancellationToken.None);

        await api.Received(1).UpdateJobStatusAsync(1001, PrintJobStatus.Failed,
            Arg.Is<string>(s => s.Contains("Printer offline")), Arg.Any<CancellationToken>());
    }
}
```

- [ ] **Step 2: Run — verify fail**

- [ ] **Step 3: Implement JobProcessor**

`Jobs/IJobProcessor.cs`:
```csharp
using Rpom.PrintService.Api.Contracts;

namespace Rpom.PrintService.Jobs;

public interface IJobProcessor
{
    Task ProcessAsync(PrintJobDto job, CancellationToken ct);
}
```

`Jobs/JobProcessor.cs`:
```csharp
using Microsoft.Extensions.Logging;
using Rpom.PrintService.Api;
using Rpom.PrintService.Api.Contracts;
using Rpom.PrintService.Printing;
using Rpom.PrintService.Templates;

namespace Rpom.PrintService.Jobs;

public sealed class JobProcessor(
    IRpomApiClient api,
    IReportPrinter printer,
    ITemplateCache templateCache,
    ILogger<JobProcessor> log) : IJobProcessor
{
    public async Task ProcessAsync(PrintJobDto job, CancellationToken ct)
    {
        try
        {
            // No template on disk is permanent: there is nowhere to fetch one from.
            if (!templateCache.TryGetPath(job.PrintType, out string? templatePath))
            {
                await SafeReport(job.PrintJobId, PrintJobStatus.Failed,
                    $"No template file for {job.PrintType}", ct);
                return;
            }

            var payload = await api.GetPrintDataAsync(job.PrintType, job.EntityType, job.EntityId, ct);
            if (payload is null)
            {
                await SafeReport(job.PrintJobId, PrintJobStatus.Failed,
                    $"No data for {job.EntityType} #{job.EntityId} (deleted?).", ct);
                return;
            }

            printer.Print(templatePath!, payload, job.PrinterName);

            // If this report fails the job stays PENDING and prints again later —
            // an accepted duplicate, not a bug.
            await SafeReport(job.PrintJobId, PrintJobStatus.Printed, null, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            log.LogError(ex, "Job {Id} failed.", job.PrintJobId);
            await SafeReport(job.PrintJobId, PrintJobStatus.Failed, Truncate(ex.Message, 1000), ct);
        }
    }

    private async Task SafeReport(long id, string status, string? error, CancellationToken ct)
    {
        try { await api.UpdateJobStatusAsync(id, status, error, ct); }
        catch (Exception ex) { log.LogError(ex, "Failed to report status for job {Id}.", id); }
    }

    // print_jobs.error_message is varchar(1000).
    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}
```

- [ ] **Step 4: Run — verify pass. Commit** — `feat: JobProcessor with failure handling + tests`

---

## Phase 6 — Startup + worker loop + host

### Task 9: StartupTasks

**Files:**
- Create: `src/Rpom.PrintService/Startup/StartupTasks.cs`

Startup does two things: register the machine's printers for the configured scope, and warn about any of the four templates that is missing. The template check is cheap and turns a silent runtime failure into an obvious startup message. There is no template sync.

`Startup/StartupTasks.cs`:
```csharp
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Rpom.PrintService.Api;
using Rpom.PrintService.Api.Contracts;
using Rpom.PrintService.Configuration;
using Rpom.PrintService.Printing;
using Rpom.PrintService.Templates;

namespace Rpom.PrintService.Startup;

public sealed class StartupTasks(
    IRpomApiClient api,
    IPrinterEnumerator printers,
    ITemplateCache templates,
    IOptions<PrintServiceOptions> options,
    ILogger<StartupTasks> log)
{
    private readonly ScopeOptions _scope = options.Value.Scope;

    public async Task RunAsync(CancellationToken ct)
    {
        var names = printers.GetInstalledPrinterNames();
        log.LogInformation("Registering {Count} printers for scope counter={C} kitchen={K}.",
            names.Count, _scope.CounterId, _scope.KitchenStationId);

        var infos = names.Select(n => new PrinterInfoDto(n, null)).ToList();
        await api.RegisterPrintersAsync(_scope.CounterId, _scope.KitchenStationId, infos, ct);

        foreach (string printType in PrintType.All)
        {
            if (!templates.TryGetPath(printType, out _))
                log.LogWarning("No {PrintType}.repx found — jobs of this type will fail.", printType);
        }

        log.LogInformation("Startup complete: printers registered, templates checked.");
    }
}
```

- [ ] Build. Commit — `feat: startup tasks (register printers + template presence check)`

---

### Task 10: Worker (the BackgroundService loop)

**Files:**
- Replace: `src/Rpom.PrintService/Worker.cs`

Each cycle is: poll jobs → process each one sequentially (printers are serial). No template sync in the loop. The `_inFlight` set stops the same job id being processed twice inside this process — for example when a cycle overruns the poll interval and the same still-`PENDING` job comes back. It is in-memory only and does not survive a restart, which is fine.

`Worker.cs`:
```csharp
using Microsoft.Extensions.Options;
using Rpom.PrintService.Api;
using Rpom.PrintService.Configuration;
using Rpom.PrintService.Jobs;
using Rpom.PrintService.Startup;

namespace Rpom.PrintService;

public sealed class Worker(
    StartupTasks startup,
    IRpomApiClient api,
    IJobProcessor processor,
    IOptions<PrintServiceOptions> options,
    ILogger<Worker> log) : BackgroundService
{
    private readonly ScopeOptions _scope = options.Value.Scope;
    private readonly PollOptions _poll = options.Value.Poll;
    private readonly HashSet<long> _inFlight = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await RunStartupWithRetry(stoppingToken);

        var delay = TimeSpan.FromSeconds(_poll.IntervalSeconds);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var jobs = await api.GetPendingJobsAsync(
                    _scope.CounterId, _scope.KitchenStationId, _poll.BatchSize, stoppingToken);

                foreach (var job in jobs)
                {
                    stoppingToken.ThrowIfCancellationRequested();

                    if (!_inFlight.Add(job.PrintJobId))
                        continue; // already handled in this process

                    try
                    {
                        await processor.ProcessAsync(job, stoppingToken); // sequential — printers are serial
                    }
                    finally
                    {
                        _inFlight.Remove(job.PrintJobId);
                    }
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Poll cycle failed; will retry next tick.");
            }

            try { await Task.Delay(delay, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task RunStartupWithRetry(CancellationToken ct)
    {
        var backoff = TimeSpan.FromSeconds(5);
        while (!ct.IsCancellationRequested)
        {
            try { await startup.RunAsync(ct); return; }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Startup failed; retrying in {Backoff}s.", backoff.TotalSeconds);
                try { await Task.Delay(backoff, ct); } catch (OperationCanceledException) { return; }
                backoff = TimeSpan.FromSeconds(Math.Min(60, backoff.TotalSeconds * 2));
            }
        }
    }
}
```

- [ ] Build. Commit — `feat: worker poll loop with startup retry`

---

### Task 11: Program.cs — host, DI, Windows Service, config validation

**Files:**
- Replace: `src/Rpom.PrintService/Program.cs`
- Replace: `src/Rpom.PrintService/appsettings.json`

`ITokenProvider` and `IRpomApiClient` are registered as **explicit singletons** over named `HttpClient`s from `IHttpClientFactory`. This matters: `AddHttpClient<TInterface,TImpl>` registers the implementation as transient, which would throw the cached JWT away on every call and re-login constantly. Registering them as singletons pins one handler for the process lifetime — acceptable for a service talking to a single fixed base URL on a LAN.

`Program.cs`:
```csharp
using Microsoft.Extensions.Options;
using Rpom.PrintService;
using Rpom.PrintService.Api;
using Rpom.PrintService.Configuration;
using Rpom.PrintService.Jobs;
using Rpom.PrintService.Printing;
using Rpom.PrintService.Startup;
using Rpom.PrintService.Templates;
using Serilog;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddWindowsService(o => o.ServiceName = "RpomPrintService");

// Serilog
builder.Services.AddSerilog((sp, lc) => lc.ReadFrom.Configuration(builder.Configuration));

// Options + validation
builder.Services.Configure<PrintServiceOptions>(builder.Configuration);
var opts = builder.Configuration.Get<PrintServiceOptions>() ?? new PrintServiceOptions();
var errors = opts.Validate();
if (errors.Count > 0)
    throw new InvalidOperationException("Invalid configuration:\n - " + string.Join("\n - ", errors));

// Two named clients on the same base address: one anonymous (login),
// one that the API client decorates with a Bearer header per request.
builder.Services.AddHttpClient("rpom-auth", c => c.BaseAddress = new Uri(opts.Api.BaseUrl));
builder.Services.AddHttpClient("rpom-api", c => c.BaseAddress = new Uri(opts.Api.BaseUrl));

// Singletons — the token cache must survive across calls.
builder.Services.AddSingleton<ITokenProvider>(sp => new TokenProvider(
    sp.GetRequiredService<IHttpClientFactory>().CreateClient("rpom-auth"),
    sp.GetRequiredService<IOptions<PrintServiceOptions>>()));

builder.Services.AddSingleton<IRpomApiClient>(sp => new RpomApiClient(
    sp.GetRequiredService<IHttpClientFactory>().CreateClient("rpom-api"),
    sp.GetRequiredService<ITokenProvider>()));

// Templates — read-only lookup of the .repx files shipped beside the exe.
builder.Services.AddSingleton<ITemplateCache>(_ => new TemplateCache(opts.ResolvedTemplateDir));

// Jobs
builder.Services.AddSingleton<IJobProcessor, JobProcessor>();

// Printing
builder.Services.AddSingleton<IPrinterEnumerator, PrinterEnumerator>();
builder.Services.AddSingleton<IReportPrinter, DevExpressReportPrinter>();

// Startup + worker
builder.Services.AddSingleton<StartupTasks>();
builder.Services.AddHostedService<Worker>();

var host = builder.Build();
host.Run();
```

`appsettings.json`:
```json
{
  "Api": {
    "BaseUrl": "https://rpomapi.tuyetlangsa.com",
    "Username": "print-service",
    "Password": ""
  },
  "Scope": {
    "CounterId": 1,
    "KitchenStationId": null
  },
  "Poll": {
    "IntervalSeconds": 2,
    "BatchSize": 5
  },
  "TemplateDir": "",
  "Serilog": {
    "MinimumLevel": "Information",
    "WriteTo": [
      { "Name": "Console" },
      { "Name": "File", "Args": { "path": "C:\\ProgramData\\Rpom\\PrintService\\logs\\log-.txt", "rollingInterval": "Day" } }
    ]
  }
}
```

- `Username` is `print-service`; `Password` is the value the API was seeded with under `Bootstrap:PrintServicePassword`. Leave it empty in the committed file and fill it in on the machine.
- `TemplateDir` empty means "the `Templates` folder beside the executable".
- Exactly one of `CounterId` / `KitchenStationId` must be set; a kitchen install sets `"CounterId": null` and a station id instead. Validation refuses to start otherwise.

- [ ] Build. Commit — `feat: host wiring, DI, Windows Service, config validation`

---

## Phase 7 — Templates, verification, documentation

### Task 12: Design the four `.repx` templates

This is design work in the DevExpress Report Designer, not code.

- [ ] Design **four** `.repx` layouts, 80mm width, named exactly after the print type: `BEP.repx`, `KIEM_MON.repx`, `TAM_TINH.repx`, `KET_THUC.repx`. The file name is the contract — `TemplateCache` looks up `{printType}.repx` and nothing else.
- [ ] Put them in `src/Rpom.PrintService/Templates/` and set **Copy to Output Directory: Copy if newer** in the `.csproj` so they land in `Templates/` beside the executable:

```xml
<ItemGroup>
  <None Update="Templates\*.repx">
    <CopyToOutputDirectory>PreserveNewest</CopyToOutputDirectory>
  </None>
</ItemGroup>
```

- [ ] Bind each report to a `PrintPayload` object data source (one-element list — see Task 7). Header bands read `Shop.*`, `Order.*`, `Ticket.*`; detail bands iterate `Items` and, for `KET_THUC`, `Payments`.

What each must render:

| Template | Header | Lines | Totals | Payments |
|---|---|---|---|---|
| `BEP` | `Shop.Name`, `Order.OrderNumber`, `Order.SentAt`, `Order.TicketCode`, `Order.TableCode`, `Order.AreaName` | the single item — `ItemName` big, `Quantity`, `Notes`; when `SetMenuName` is non-null show it as the parent combo | none | none |
| `KIEM_MON` | `Shop.Name`, `Ticket.Code`, `Ticket.TableCode`, `Ticket.AreaName`, `Ticket.GuestCount`, `Ticket.OpenedAt` | all items: `ItemName`, `Quantity`, `UomCode` | **none — every money field is zero** | none |
| `TAM_TINH` | as `KIEM_MON`, plus `Ticket.WaiterName` | all items with `UnitPrice` and `TotalAmount` | `Subtotal`, `DiscountAmount`, `ServiceChargeAmount`, `VatAmount`, `TotalAmount` | none |
| `KET_THUC` | as `TAM_TINH`, plus `Shop.TaxCode` | as `TAM_TINH`, **from the frozen invoice snapshot** | as `TAM_TINH` plus `RoundingAdjustment`, `PaidAmount`, `ChangeAmount` | `Payments` detail band: `MethodName` + `Amount` |

Notes the template author must know:

- **`KIEM_MON` prints no money at all.** The backend zeroes every money field on both the ticket header and each item line — it is an item-check slip, not a bill. A totals block on that layout would print a row of zeros.
- **`KET_THUC` reads `TicketInvoice` + `TicketInvoiceLine`**, the immutable snapshot taken at ticket close. A reprint months later renders exactly what was charged and matches the reports. Do not design it as "TAM_TINH plus payments computed live".
- **`KET_THUC` carries no e-invoice lookup code and no MCQT.** RPOM publishes e-invoices asynchronously, so those codes do not exist yet at print time; the legal invoice reaches the customer through MInvoice. The thermal receipt is a payment acknowledgement.
- **`BEP` slips are per order item.** One physical slip = one dish. For a set-menu component the payload's `SetMenuName` holds the parent combo name; print it so the kitchen knows which combo the dish belongs to.
- **Trial watermark.** Expect one on every page; do not spend time trying to remove it.

- [ ] Hide-when-zero: on `TAM_TINH` and `KET_THUC`, set the discount / service charge / VAT / rounding rows to collapse when their amount is zero, so a plain bill does not print four zero rows.
- [ ] Preview each layout in the designer with a hand-made sample `PrintPayload` matching the shapes in the Task 3 table (`BEP` has `Ticket == null`; the other three have `Order == null`; only `KET_THUC` has `Payments`).
- [ ] Verify at 80mm: nothing clipped on the right, item names wrap rather than truncate, totals right-aligned.
- [ ] Commit the four `.repx` files — `feat: four .repx layouts (BEP, KIEM_MON, TAM_TINH, KET_THUC)`

---

### Task 13: End-to-end verification on hardware

- [ ] `dotnet test` — all unit tests green.
- [ ] `dotnet publish -c Release -r win-x64` (self-contained or framework-dependent, your call).
- [ ] Printer driver installed, Windows test page prints.
- [ ] Printer installed **machine-wide**, visible from session 0 (a service does not see per-user printers).
- [ ] `appsettings.json` has the API URL, the `print-service` credentials, and **exactly one** of `CounterId` / `KitchenStationId`.
- [ ] All four `.repx` files present in the output `Templates/` folder.
- [ ] Service installed and started:
      `sc create RpomPrintService binPath= "...\Rpom.PrintService.exe" start= auto`
      then `sc start RpomPrintService`.
- [ ] Startup log shows: logged in ✓, printers registered ✓, no missing-template warnings.
- [ ] The machine's printers appear in the Operations-FE printer picker, or via
      `GET /api/cashier/printers?counterId=` (kitchen: `GET /api/kitchen/printers?kitchenStationId=`).
- [ ] A printer is assigned for every print type this scope uses.
- [ ] Send an order to the kitchen → one slip per order item, each showing order number, ticket code and table.
- [ ] Send an order containing a **set menu** → one slip per component, each showing the combo name.
- [ ] Press "In kiểm món" → the item-check slip prints **with no prices on it**.
- [ ] Press "In tạm tính" → the provisional bill prints with totals.
- [ ] Pay and close a ticket → the final receipt prints with the payments block.
- [ ] Reprint that closed ticket → identical output (it reads the frozen snapshot).
- [ ] Turn the printer off, trigger a print → the job goes `FAILED` with a sensible message:
      `SELECT id, print_type, status, error_message FROM print_jobs ORDER BY id DESC LIMIT 5;`
- [ ] Delete one `.repx`, trigger that type → job `FAILED` with "No template file for …", and the service does not loop.
- [ ] Commit any template fixes discovered on hardware.

---

### Task 14: Documentation

`/Users/tuyetlangsa/CapstoneProject/docs` is a **separate git repo** from the print service and from `Rpom-backend`. Commit there separately.

- [ ] Update `docs/07-features/12-printing-devices.md`: the Print Service now exists — record its configuration surface (`Api`, `Scope`, `Poll`, `TemplateDir`), the startup sequence (login → register printers → template presence check), the poll loop, and that the four `.repx` templates ship on disk with the service rather than in the database.
- [ ] Update `Rpom-backend/CHANGES.md` with a dated section for the service.
- [ ] Reassess FE-18 in `docs/01-requirements/Features_and_Screens.md` once the service is running end to end.

---

## Done criteria

- [ ] `dotnet build` and `dotnet test` pass in the `Rpom.PrintService` solution.
- [ ] No reference to template syncing or printed-job dedupe remains:
      `grep -ri "TemplateSync\|VersionCursor\|PrintedJobStore" src/ tests/` returns nothing.
- [ ] All four print types round-trip to paper on real hardware.
- [ ] A failed print is visible as `FAILED` with a readable `error_message` in `print_jobs`.
- [ ] Docs updated and committed in both repos.

---

## Self-review checklist

- [ ] Every endpoint the service uses has a method on `IRpomApiClient` and a test: register ✓(T5), jobs ✓(T5), data ✓(T5), status ✓(T5). No template endpoint exists, and none is called.
- [ ] Auth: token cached across calls (singleton registration ✓T11), refreshed before expiry, invalidated + retried on 401 ✓(T4, T5).
- [ ] Dedupe: in-memory in-flight guard in `Worker` only (T10). Duplicate prints after a failed status report are accepted by design — no persistent store anywhere.
- [ ] Print is sequential and on an STA thread ✓(T7, T10).
- [ ] Config validation refuses to start on bad scope, missing credentials, or a missing template directory ✓(T2).
- [ ] Four `.repx` templates, named for the four print types, matching the exact payload field names from `GetPrintData` ✓(T3, T12).
- [ ] `KIEM_MON` is handled everywhere the other three are: constants (T3), processor test (T8), startup warning (T9), template (T12), verification (T13).
- [ ] Missing template / missing data / printer error all resolve to a reported `FAILED`, never an infinite loop ✓(T8).
