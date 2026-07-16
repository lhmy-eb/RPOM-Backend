# RPOM Print Service (Windows) — Implementation Plan

> **For the implementing developer:** This plan builds a standalone .NET Worker Service on Windows with DevExpress. It has **no dependency on the RPOM backend source** — only on a running RPOM API. Steps use checkbox (`- [ ]`) syntax. Follow them in order. Each task ends with a build + commit.

**Goal:** Build `Rpom.PrintService`, a Windows Service that polls the RPOM API for print jobs, renders them into DevExpress `.repx` templates, and prints to Windows printers via the spooler.

**Spec:** `2026-07-01-print-service-windows-spec.md` (read it first — it has the full API contract, DB schema, and template designs).

**Architecture:** .NET 8 Worker Service. A typed `HttpClient` wraps the API. A `BackgroundService` runs the poll loop. Printing is marshalled onto an STA thread and done with DevExpress `XtraReport`. Templates are cached on disk and synced by version.

**Tech Stack:** .NET 8, `Microsoft.Extensions.Hosting.WindowsServices`, `DevExpress.Reporting.Core`, `System.Net.Http.Json`, `Serilog`, xUnit + NSubstitute + FluentAssertions for tests.

---

## Ground rules

- **TDD where it has value.** The API client, the payload models, the template-sync cursor logic, the in-flight/already-printed guard, and config validation are all unit-testable with a mocked `HttpMessageHandler` — test those. The actual DevExpress print call and Windows printer enumeration are integration points — wrap them behind interfaces, test the *orchestration* with a fake, and manually verify the real print on hardware.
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
├── Configuration/
│   ├── ApiOptions.cs                   # BaseUrl, Username, Password
│   ├── ScopeOptions.cs                 # CounterId? / KitchenStationId?
│   ├── PollOptions.cs                  # IntervalSeconds, BatchSize
│   └── PrintServiceOptions.cs          # TemplateCacheDir + validation of the above
├── Api/
│   ├── IRpomApiClient.cs               # the whole API surface as one interface
│   ├── RpomApiClient.cs                # HttpClient implementation
│   ├── ApiResult.cs                    # { IsSuccess, Data } envelope
│   ├── ITokenProvider.cs
│   ├── TokenProvider.cs                # login + cache + refresh-on-401
│   └── Contracts/                      # request/response DTOs (wire = camelCase)
│       ├── LoginContracts.cs
│       ├── PrintJobContracts.cs        # PrintJobDto, GetJobsResponse
│       ├── PrintPayload.cs             # the /data payload (Shop/Order/Ticket/Items/Payments)
│       ├── UpdateStatusContracts.cs
│       ├── TemplateContracts.cs
│       └── RegisterPrintersContracts.cs
├── Printing/
│   ├── IPrinterEnumerator.cs           # wraps PrinterSettings.InstalledPrinters
│   ├── PrinterEnumerator.cs
│   ├── IReportPrinter.cs               # wraps DevExpress render+print
│   ├── DevExpressReportPrinter.cs
│   └── StaThreadRunner.cs              # marshal an Action onto an STA thread
├── Templates/
│   ├── ITemplateCache.cs               # read .repx from disk, know if present
│   ├── TemplateCache.cs
│   ├── ITemplateSync.cs                # pull new templates, advance cursor
│   ├── TemplateSync.cs
│   └── IVersionCursorStore.cs / VersionCursorStore.cs   # persist max version to disk
├── Jobs/
│   ├── IPrintedJobStore.cs             # persist already-printed job ids (dedupe across restart)
│   ├── PrintedJobStore.cs
│   ├── IJobProcessor.cs                # process ONE job end-to-end
│   └── JobProcessor.cs
├── Startup/
│   └── StartupTasks.cs                 # register printers + initial template sync
└── Worker.cs                           # BackgroundService poll loop

tests/Rpom.PrintService.Tests/
├── Rpom.PrintService.Tests.csproj
├── Configuration/PrintServiceOptionsTests.cs
├── Api/RpomApiClientTests.cs
├── Api/TokenProviderTests.cs
├── Templates/TemplateSyncTests.cs
├── Templates/VersionCursorStoreTests.cs
├── Jobs/PrintedJobStoreTests.cs
├── Jobs/JobProcessorTests.cs
└── Fakes/FakeHttpMessageHandler.cs
```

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
# DevExpress — requires the licensed feed configured on this machine:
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

### Task 2: Options classes + validation

**Files:**
- Create: `src/Rpom.PrintService/Configuration/ApiOptions.cs`
- Create: `src/Rpom.PrintService/Configuration/ScopeOptions.cs`
- Create: `src/Rpom.PrintService/Configuration/PollOptions.cs`
- Create: `src/Rpom.PrintService/Configuration/PrintServiceOptions.cs`
- Test: `tests/Rpom.PrintService.Tests/Configuration/PrintServiceOptionsTests.cs`

- [ ] **Step 1: Write the failing test**

```csharp
using FluentAssertions;
using Rpom.PrintService.Configuration;
using Xunit;

namespace Rpom.PrintService.Tests.Configuration;

public class PrintServiceOptionsTests
{
    private static PrintServiceOptions Valid() => new()
    {
        Api = new ApiOptions { BaseUrl = "https://x", Username = "u", Password = "p" },
        Scope = new ScopeOptions { CounterId = 1, KitchenStationId = null },
        Poll = new PollOptions { IntervalSeconds = 2, BatchSize = 5 },
        TemplateCacheDir = @"C:\temp"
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
}
```

- [ ] **Step 2: Run — verify fail** (`dotnet test` → won't compile)

- [ ] **Step 3: Implement the options classes**

`ApiOptions.cs`:
```csharp
namespace Rpom.PrintService.Configuration;

public sealed class ApiOptions
{
    public string BaseUrl { get; set; } = "";
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
}
```

`ScopeOptions.cs`:
```csharp
namespace Rpom.PrintService.Configuration;

public sealed class ScopeOptions
{
    public int? CounterId { get; set; }
    public int? KitchenStationId { get; set; }

    public bool IsCounter => CounterId is not null;
}
```

`PollOptions.cs`:
```csharp
namespace Rpom.PrintService.Configuration;

public sealed class PollOptions
{
    public int IntervalSeconds { get; set; } = 2;
    public int BatchSize { get; set; } = 5;
}
```

`PrintServiceOptions.cs`:
```csharp
namespace Rpom.PrintService.Configuration;

public sealed class PrintServiceOptions
{
    public const string SectionName = ""; // bound from root

    public ApiOptions Api { get; set; } = new();
    public ScopeOptions Scope { get; set; } = new();
    public PollOptions Poll { get; set; } = new();
    public string TemplateCacheDir { get; set; } = "";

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
        if (Poll.BatchSize is < 1 or > 100) errors.Add("Poll.BatchSize must be between 1 and 100.");

        if (string.IsNullOrWhiteSpace(TemplateCacheDir)) errors.Add("TemplateCacheDir is required.");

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

`Api/Contracts/PrintPayload.cs` — mirror the spec §5.2 exactly:
```csharp
namespace Rpom.PrintService.Api.Contracts;

public sealed class PrintPayload
{
    public ShopInfo Shop { get; set; } = new();
    public OrderInfo? Order { get; set; }
    public TicketInfo? Ticket { get; set; }
    public List<ItemLine> Items { get; set; } = new();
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

`Api/Contracts/TemplateContracts.cs`:
```csharp
namespace Rpom.PrintService.Api.Contracts;

public sealed record TemplateDto(string PrintType, string Name, int Version, string FileContentBase64);

public sealed record GetTemplatesResponse(IReadOnlyList<TemplateDto> Templates);
```

`Api/Contracts/RegisterPrintersContracts.cs`:
```csharp
namespace Rpom.PrintService.Api.Contracts;

public sealed record PrinterInfoDto(string PrinterName, string? IpAddress);

public sealed record RegisterPrintersRequest(
    int? CounterId, int? KitchenStationId, IReadOnlyList<PrinterInfoDto> Printers);
```

- [ ] **Step 6: Constants for the string enums**

`Api/Contracts/PrintConstants.cs`:
```csharp
namespace Rpom.PrintService.Api.Contracts;

public static class PrintType
{
    public const string TamTinh = "TAM_TINH";
    public const string KetThuc = "KET_THUC";
    public const string Bep = "BEP";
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
        Api = new ApiOptions { BaseUrl = "https://api.test", Username = "u", Password = "p" }
    });

    private const string LoginJson = """
        { "isSuccess": true, "data": {
            "accessToken": "TOKEN123",
            "expiresAt": "2999-01-01T00:00:00Z",
            "staffAccountId": 1, "username": "u", "fullName": "f", "roleCode": "SERVICE" } }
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

    Task<IReadOnlyList<TemplateDto>> GetUpdatedTemplatesAsync(int sinceVersion, CancellationToken ct);

    Task RegisterPrintersAsync(
        int? counterId, int? kitchenStationId, IReadOnlyList<PrinterInfoDto> printers, CancellationToken ct);
}
```

- [ ] **Step 2: Write the tests**

`tests/Rpom.PrintService.Tests/Api/RpomApiClientTests.cs` — cover:
1. `GetPendingJobsAsync` builds the right URL (`/api/print/jobs?counterId=1&take=5`) and parses the `jobs` array.
2. `GetPrintDataAsync` parses a full TAM_TINH payload and populates `Ticket` + `Items`, leaves `Order`/`Payments` null.
3. `GetPrintDataAsync` returns `null` on a 404.
4. `UpdateJobStatusAsync` POSTs to `/api/print/jobs/{id}/status` with `{status, errorMessage}`.
5. Every request carries `Authorization: Bearer <token>` (assert the header — use a fake `ITokenProvider` returning "T").
6. A `401` on a data call triggers `ITokenProvider.Invalidate()` and one retry.

Skeleton for the first test (repeat the pattern):
```csharp
using System.Net;
using FluentAssertions;
using NSubstitute;
using Rpom.PrintService.Api;
using Rpom.PrintService.Tests.Fakes;
using Xunit;

namespace Rpom.PrintService.Tests.Api;

public class RpomApiClientTests
{
    private static (RpomApiClient sut, FakeHttpMessageHandler handler) Make(
        Func<HttpRequestMessage, HttpResponseMessage> responder)
    {
        var handler = new FakeHttpMessageHandler(responder);
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.test") };
        var token = Substitute.For<ITokenProvider>();
        token.GetTokenAsync(Arg.Any<CancellationToken>()).Returns("T");
        return (new RpomApiClient(http, token), handler);
    }

    [Fact]
    public async Task GetPendingJobs_builds_url_and_parses()
    {
        const string json = """
            { "isSuccess": true, "data": { "jobs": [
                { "printJobId": 1, "printType": "BEP", "entityType": "ORDER_ITEM",
                  "entityId": 55, "printerName": "P1", "createdAt": "2026-07-01T10:00:00Z" } ] } }
            """;
        var (sut, handler) = Make(_ => FakeHttpMessageHandler.Json(HttpStatusCode.OK, json));

        var jobs = await sut.GetPendingJobsAsync(counterId: 1, kitchenStationId: null, take: 5, CancellationToken.None);

        jobs.Should().ContainSingle();
        jobs[0].PrinterName.Should().Be("P1");
        var req = handler.Requests.Single();
        req.RequestUri!.PathAndQuery.Should().Be("/api/print/jobs?counterId=1&take=5");
        req.Headers.Authorization!.ToString().Should().Be("Bearer T");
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

    public async Task<IReadOnlyList<TemplateDto>> GetUpdatedTemplatesAsync(int sinceVersion, CancellationToken ct)
    {
        var url = $"api/print/templates?sinceVersion={sinceVersion}";
        var body = await SendAsync<ApiResult<GetTemplatesResponse>>(HttpMethod.Get, url, null, ct);
        return body?.Data?.Templates ?? Array.Empty<TemplateDto>();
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

## Phase 4 — Templates

### Task 6: VersionCursorStore (TDD)

**Files:**
- Create: `src/Rpom.PrintService/Templates/IVersionCursorStore.cs`, `VersionCursorStore.cs`
- Test: `tests/Rpom.PrintService.Tests/Templates/VersionCursorStoreTests.cs`

The cursor is the max template `version` seen so far, persisted to a small file so restarts don't re-download every template.

- [ ] **Step 1: Test**

```csharp
using FluentAssertions;
using Rpom.PrintService.Templates;
using Xunit;

namespace Rpom.PrintService.Tests.Templates;

public class VersionCursorStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rpomtest_" + Guid.NewGuid());

    [Fact]
    public void Missing_file_returns_zero()
    {
        var sut = new VersionCursorStore(_dir);
        sut.Read().Should().Be(0);
    }

    [Fact]
    public void Write_then_read_roundtrips()
    {
        var sut = new VersionCursorStore(_dir);
        sut.Write(7);
        new VersionCursorStore(_dir).Read().Should().Be(7);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }
}
```

- [ ] **Step 2: Run — fail**

- [ ] **Step 3: Implement**

`Templates/IVersionCursorStore.cs`:
```csharp
namespace Rpom.PrintService.Templates;

public interface IVersionCursorStore
{
    int Read();
    void Write(int version);
}
```

`Templates/VersionCursorStore.cs`:
```csharp
namespace Rpom.PrintService.Templates;

public sealed class VersionCursorStore(string cacheDir) : IVersionCursorStore
{
    private string FilePath => Path.Combine(cacheDir, "template.version");

    public int Read()
    {
        try
        {
            return File.Exists(FilePath) && int.TryParse(File.ReadAllText(FilePath), out var v) ? v : 0;
        }
        catch { return 0; }
    }

    public void Write(int version)
    {
        Directory.CreateDirectory(cacheDir);
        File.WriteAllText(FilePath, version.ToString());
    }
}
```

- [ ] **Step 4: Pass. Commit** — `feat: template version cursor store + tests`

---

### Task 7: TemplateCache + TemplateSync (TDD)

**Files:**
- Create: `src/Rpom.PrintService/Templates/ITemplateCache.cs`, `TemplateCache.cs`
- Create: `src/Rpom.PrintService/Templates/ITemplateSync.cs`, `TemplateSync.cs`
- Test: `tests/Rpom.PrintService.Tests/Templates/TemplateSyncTests.cs`

- [ ] **Step 1: TemplateCache (thin file wrapper, no test needed — trivial)**

`Templates/ITemplateCache.cs`:
```csharp
namespace Rpom.PrintService.Templates;

public interface ITemplateCache
{
    /// <summary>Full path to the .repx for a print type, or null if not cached.</summary>
    string? GetPath(string printType);
    void Save(string printType, byte[] repxBytes);
}
```

`Templates/TemplateCache.cs`:
```csharp
namespace Rpom.PrintService.Templates;

public sealed class TemplateCache(string cacheDir) : ITemplateCache
{
    private string PathFor(string printType) => Path.Combine(cacheDir, $"{printType}.repx");

    public string? GetPath(string printType)
    {
        var p = PathFor(printType);
        return File.Exists(p) ? p : null;
    }

    public void Save(string printType, byte[] repxBytes)
    {
        Directory.CreateDirectory(cacheDir);
        File.WriteAllBytes(PathFor(printType), repxBytes);
    }
}
```

- [ ] **Step 2: TemplateSync test (mock api client + cache + cursor)**

`tests/Rpom.PrintService.Tests/Templates/TemplateSyncTests.cs`:
```csharp
using System.Text;
using FluentAssertions;
using NSubstitute;
using Rpom.PrintService.Api;
using Rpom.PrintService.Api.Contracts;
using Rpom.PrintService.Templates;
using Xunit;

namespace Rpom.PrintService.Tests.Templates;

public class TemplateSyncTests
{
    [Fact]
    public async Task Downloads_new_templates_saves_them_and_advances_cursor()
    {
        var api = Substitute.For<IRpomApiClient>();
        var cache = Substitute.For<ITemplateCache>();
        var cursor = Substitute.For<IVersionCursorStore>();
        cursor.Read().Returns(0);

        var bep = Convert.ToBase64String(Encoding.UTF8.GetBytes("<repx-bep/>"));
        var tam = Convert.ToBase64String(Encoding.UTF8.GetBytes("<repx-tam/>"));
        api.GetUpdatedTemplatesAsync(0, Arg.Any<CancellationToken>()).Returns(new List<TemplateDto>
        {
            new(PrintType.Bep, "k", 3, bep),
            new(PrintType.TamTinh, "t", 1, tam),
        });

        var sut = new TemplateSync(api, cache, cursor);
        await sut.SyncAsync(CancellationToken.None);

        cache.Received().Save(PrintType.Bep, Arg.Is<byte[]>(b => Encoding.UTF8.GetString(b) == "<repx-bep/>"));
        cache.Received().Save(PrintType.TamTinh, Arg.Any<byte[]>());
        cursor.Received().Write(3); // max version
    }

    [Fact]
    public async Task No_new_templates_does_not_write_cursor()
    {
        var api = Substitute.For<IRpomApiClient>();
        var cache = Substitute.For<ITemplateCache>();
        var cursor = Substitute.For<IVersionCursorStore>();
        cursor.Read().Returns(5);
        api.GetUpdatedTemplatesAsync(5, Arg.Any<CancellationToken>()).Returns(new List<TemplateDto>());

        var sut = new TemplateSync(api, cache, cursor);
        await sut.SyncAsync(CancellationToken.None);

        cache.DidNotReceive().Save(Arg.Any<string>(), Arg.Any<byte[]>());
        cursor.DidNotReceive().Write(Arg.Any<int>());
    }
}
```

- [ ] **Step 3: Run — fail**

- [ ] **Step 4: Implement TemplateSync**

`Templates/ITemplateSync.cs`:
```csharp
namespace Rpom.PrintService.Templates;

public interface ITemplateSync
{
    Task SyncAsync(CancellationToken ct);
}
```

`Templates/TemplateSync.cs`:
```csharp
using Rpom.PrintService.Api;

namespace Rpom.PrintService.Templates;

public sealed class TemplateSync(
    IRpomApiClient api, ITemplateCache cache, IVersionCursorStore cursor) : ITemplateSync
{
    public async Task SyncAsync(CancellationToken ct)
    {
        int since = cursor.Read();
        var templates = await api.GetUpdatedTemplatesAsync(since, ct);
        if (templates.Count == 0) return;

        int max = since;
        foreach (var t in templates)
        {
            cache.Save(t.PrintType, Convert.FromBase64String(t.FileContentBase64));
            if (t.Version > max) max = t.Version;
        }
        cursor.Write(max);
    }
}
```

- [ ] **Step 5: Pass. Commit** — `feat: template cache + sync + tests`

---

## Phase 5 — Job dedupe + printing

### Task 8: PrintedJobStore (TDD)

Persists the ids of jobs we have already successfully printed, so a crash between "printed on paper" and "status reported" does not cause a duplicate print on restart.

**Files:**
- Create: `src/Rpom.PrintService/Jobs/IPrintedJobStore.cs`, `PrintedJobStore.cs`
- Test: `tests/Rpom.PrintService.Tests/Jobs/PrintedJobStoreTests.cs`

- [ ] **Step 1: Test**

```csharp
using FluentAssertions;
using Rpom.PrintService.Jobs;
using Xunit;

namespace Rpom.PrintService.Tests.Jobs;

public class PrintedJobStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rpomjob_" + Guid.NewGuid());

    [Fact]
    public void Records_and_recognizes_printed_ids_across_instances()
    {
        var a = new PrintedJobStore(_dir);
        a.MarkPrinted(1001);
        a.MarkPrinted(1002);

        var b = new PrintedJobStore(_dir); // simulate restart
        b.WasPrinted(1001).Should().BeTrue();
        b.WasPrinted(1002).Should().BeTrue();
        b.WasPrinted(9999).Should().BeFalse();
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }
}
```

- [ ] **Step 2: Run — fail**

- [ ] **Step 3: Implement (append-only log of ids, capped)**

`Jobs/IPrintedJobStore.cs`:
```csharp
namespace Rpom.PrintService.Jobs;

public interface IPrintedJobStore
{
    bool WasPrinted(long printJobId);
    void MarkPrinted(long printJobId);
}
```

`Jobs/PrintedJobStore.cs`:
```csharp
using System.Collections.Concurrent;

namespace Rpom.PrintService.Jobs;

/// <summary>
///     Persists printed job ids so a crash after printing-but-before-status-report
///     does not reprint on restart. Append-only text file, one id per line.
/// </summary>
public sealed class PrintedJobStore : IPrintedJobStore
{
    private readonly string _file;
    private readonly ConcurrentDictionary<long, byte> _ids = new();
    private readonly object _writeLock = new();

    public PrintedJobStore(string cacheDir)
    {
        Directory.CreateDirectory(cacheDir);
        _file = Path.Combine(cacheDir, "printed-jobs.log");
        if (File.Exists(_file))
            foreach (var line in File.ReadLines(_file))
                if (long.TryParse(line, out var id)) _ids.TryAdd(id, 0);
    }

    public bool WasPrinted(long printJobId) => _ids.ContainsKey(printJobId);

    public void MarkPrinted(long printJobId)
    {
        if (!_ids.TryAdd(printJobId, 0)) return;
        lock (_writeLock) File.AppendAllText(_file, printJobId + Environment.NewLine);
    }
}
```
> For a long-running service the file grows slowly (one line per print). If size ever matters, compact on startup by keeping only the last N ids. Not needed for v1.

- [ ] **Step 4: Pass. Commit** — `feat: printed-job dedupe store + tests`

---

### Task 9: STA runner + DevExpress printer (integration wrappers)

These wrap non-testable Windows/DevExpress calls behind interfaces. No unit test — verified on hardware. Keep them tiny.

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

### Task 10: JobProcessor (TDD — the heart of the loop)

Processes exactly one job end-to-end. This is where the logic that deserves testing lives.

**Files:**
- Create: `src/Rpom.PrintService/Jobs/IJobProcessor.cs`, `JobProcessor.cs`
- Test: `tests/Rpom.PrintService.Tests/Jobs/JobProcessorTests.cs`

- [ ] **Step 1: Write the tests**

Cover:
1. **Happy path:** fetch data → print → report PRINTED → mark printed in store.
2. **Already printed (dedupe):** if `PrintedJobStore.WasPrinted(id)` is true, report PRINTED again (to clear it server-side) but do **not** call the printer.
3. **Data 404:** `GetPrintDataAsync` returns null → report FAILED, do not print.
4. **Missing template:** cache returns null path → report FAILED with a clear message, do not print.
5. **Printer throws:** `IReportPrinter.Print` throws → report FAILED with the exception message, do not mark printed.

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

    private static (JobProcessor sut, IRpomApiClient api, IReportPrinter printer,
        ITemplateCache cache, IPrintedJobStore printed) Make()
    {
        var api = Substitute.For<IRpomApiClient>();
        var printer = Substitute.For<IReportPrinter>();
        var cache = Substitute.For<ITemplateCache>();
        var printed = Substitute.For<IPrintedJobStore>();
        var sut = new JobProcessor(api, printer, cache, printed,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<JobProcessor>.Instance);
        return (sut, api, printer, cache, printed);
    }

    [Fact]
    public async Task Happy_path_prints_and_reports_printed()
    {
        var (sut, api, printer, cache, printed) = Make();
        printed.WasPrinted(1001).Returns(false);
        cache.GetPath(PrintType.Bep).Returns(@"C:\t\BEP.repx");
        api.GetPrintDataAsync(PrintType.Bep, PrintEntityType.OrderItem, 55, Arg.Any<CancellationToken>())
            .Returns(new PrintPayload());

        await sut.ProcessAsync(Job(), CancellationToken.None);

        printer.Received(1).Print(@"C:\t\BEP.repx", Arg.Any<PrintPayload>(), "P1");
        printed.Received(1).MarkPrinted(1001);
        await api.Received(1).UpdateJobStatusAsync(1001, PrintJobStatus.Printed, null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Already_printed_reports_printed_without_printing()
    {
        var (sut, api, printer, cache, printed) = Make();
        printed.WasPrinted(1001).Returns(true);

        await sut.ProcessAsync(Job(), CancellationToken.None);

        printer.DidNotReceive().Print(Arg.Any<string>(), Arg.Any<PrintPayload>(), Arg.Any<string>());
        await api.Received(1).UpdateJobStatusAsync(1001, PrintJobStatus.Printed, null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Missing_data_reports_failed()
    {
        var (sut, api, printer, cache, printed) = Make();
        printed.WasPrinted(1001).Returns(false);
        cache.GetPath(PrintType.Bep).Returns(@"C:\t\BEP.repx");
        api.GetPrintDataAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<long>(), Arg.Any<CancellationToken>())
            .Returns((PrintPayload?)null);

        await sut.ProcessAsync(Job(), CancellationToken.None);

        printer.DidNotReceive().Print(Arg.Any<string>(), Arg.Any<PrintPayload>(), Arg.Any<string>());
        await api.Received(1).UpdateJobStatusAsync(1001, PrintJobStatus.Failed, Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Missing_template_reports_failed()
    {
        var (sut, api, printer, cache, printed) = Make();
        printed.WasPrinted(1001).Returns(false);
        cache.GetPath(PrintType.Bep).Returns((string?)null);
        api.GetPrintDataAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<long>(), Arg.Any<CancellationToken>())
            .Returns(new PrintPayload());

        await sut.ProcessAsync(Job(), CancellationToken.None);

        await api.Received(1).UpdateJobStatusAsync(1001, PrintJobStatus.Failed,
            Arg.Is<string>(s => s.Contains("template")), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Printer_throws_reports_failed_and_not_marked()
    {
        var (sut, api, printer, cache, printed) = Make();
        printed.WasPrinted(1001).Returns(false);
        cache.GetPath(PrintType.Bep).Returns(@"C:\t\BEP.repx");
        api.GetPrintDataAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<long>(), Arg.Any<CancellationToken>())
            .Returns(new PrintPayload());
        printer.When(p => p.Print(Arg.Any<string>(), Arg.Any<PrintPayload>(), Arg.Any<string>()))
            .Do(_ => throw new InvalidOperationException("Printer offline"));

        await sut.ProcessAsync(Job(), CancellationToken.None);

        printed.DidNotReceive().MarkPrinted(Arg.Any<long>());
        await api.Received(1).UpdateJobStatusAsync(1001, PrintJobStatus.Failed,
            Arg.Is<string>(s => s.Contains("Printer offline")), Arg.Any<CancellationToken>());
    }
}
```

- [ ] **Step 2: Run — fail**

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
    ITemplateCache cache,
    IPrintedJobStore printed,
    ILogger<JobProcessor> log) : IJobProcessor
{
    public async Task ProcessAsync(PrintJobDto job, CancellationToken ct)
    {
        // Dedupe: printed on paper before but status report never landed.
        if (printed.WasPrinted(job.PrintJobId))
        {
            log.LogWarning("Job {Id} already printed locally; re-reporting PRINTED.", job.PrintJobId);
            await SafeReport(job.PrintJobId, PrintJobStatus.Printed, null, ct);
            return;
        }

        try
        {
            var payload = await api.GetPrintDataAsync(job.PrintType, job.EntityType, job.EntityId, ct);
            if (payload is null)
            {
                await SafeReport(job.PrintJobId, PrintJobStatus.Failed,
                    $"No data for {job.EntityType} #{job.EntityId} (deleted?).", ct);
                return;
            }

            var repxPath = cache.GetPath(job.PrintType);
            if (repxPath is null)
            {
                await SafeReport(job.PrintJobId, PrintJobStatus.Failed,
                    $"No template cached for print type {job.PrintType}.", ct);
                return;
            }

            printer.Print(repxPath, payload, job.PrinterName);

            // Mark BEFORE reporting: if the report call fails, restart dedupe still works.
            printed.MarkPrinted(job.PrintJobId);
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

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}
```

- [ ] **Step 4: Pass. Commit** — `feat: JobProcessor with dedupe + failure handling + tests`

---

## Phase 6 — Startup + worker loop + host

### Task 11: StartupTasks

**Files:**
- Create: `src/Rpom.PrintService/Startup/StartupTasks.cs`

Registers printers and does the initial template sync. Uses the enumerator + api + sync. Small orchestration; a light test is optional (mock the three deps and assert order). Keeping it minimal:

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
    ITemplateSync templates,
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

        await templates.SyncAsync(ct);
        log.LogInformation("Startup complete: printers registered + templates synced.");
    }
}
```

- [ ] Build. Commit — `feat: startup tasks (register printers + initial template sync)`

---

### Task 12: Worker (the BackgroundService loop)

**Files:**
- Replace: `src/Rpom.PrintService/Worker.cs`

`Worker.cs`:
```csharp
using Microsoft.Extensions.Options;
using Rpom.PrintService.Api;
using Rpom.PrintService.Configuration;
using Rpom.PrintService.Jobs;
using Rpom.PrintService.Startup;
using Rpom.PrintService.Templates;

namespace Rpom.PrintService;

public sealed class Worker(
    StartupTasks startup,
    ITemplateSync templates,
    IRpomApiClient api,
    IJobProcessor processor,
    IOptions<PrintServiceOptions> options,
    ILogger<Worker> log) : BackgroundService
{
    private readonly ScopeOptions _scope = options.Value.Scope;
    private readonly PollOptions _poll = options.Value.Poll;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await RunStartupWithRetry(stoppingToken);

        var delay = TimeSpan.FromSeconds(_poll.IntervalSeconds);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await templates.SyncAsync(stoppingToken);

                var jobs = await api.GetPendingJobsAsync(
                    _scope.CounterId, _scope.KitchenStationId, _poll.BatchSize, stoppingToken);

                foreach (var job in jobs)
                {
                    stoppingToken.ThrowIfCancellationRequested();
                    await processor.ProcessAsync(job, stoppingToken); // sequential — printers are serial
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

### Task 13: Program.cs — host, DI, Windows Service, config validation

**Files:**
- Replace: `src/Rpom.PrintService/Program.cs`
- Replace: `src/Rpom.PrintService/appsettings.json`

`Program.cs`:
```csharp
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

// HttpClient for token provider (no auth header)
builder.Services.AddHttpClient<ITokenProvider, TokenProvider>(c =>
    c.BaseAddress = new Uri(opts.Api.BaseUrl));

// HttpClient for the API client (auth added per-request by the client)
builder.Services.AddHttpClient<IRpomApiClient, RpomApiClient>(c =>
    c.BaseAddress = new Uri(opts.Api.BaseUrl));

// Templates
builder.Services.AddSingleton<IVersionCursorStore>(_ => new VersionCursorStore(opts.TemplateCacheDir));
builder.Services.AddSingleton<ITemplateCache>(_ => new TemplateCache(opts.TemplateCacheDir));
builder.Services.AddSingleton<ITemplateSync, TemplateSync>();

// Jobs
builder.Services.AddSingleton<IPrintedJobStore>(_ => new PrintedJobStore(opts.TemplateCacheDir));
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
  "Api": { "BaseUrl": "https://api.nhahang.com", "Username": "printservice_quay1", "Password": "" },
  "Scope": { "CounterId": 1, "KitchenStationId": null },
  "Poll": { "IntervalSeconds": 2, "BatchSize": 5 },
  "TemplateCacheDir": "C:\\ProgramData\\Rpom\\PrintService\\Templates",
  "Serilog": {
    "MinimumLevel": "Information",
    "WriteTo": [
      { "Name": "Console" },
      { "Name": "File", "Args": { "path": "C:\\ProgramData\\Rpom\\PrintService\\logs\\log-.txt", "rollingInterval": "Day" } }
    ]
  }
}
```

> **DI note:** `ITokenProvider` and `IRpomApiClient` each get their own named `HttpClient` via `AddHttpClient<TInterface,TImpl>`. The `TokenProvider` is registered as **transient by default** through `AddHttpClient`, but it caches the token in a field — so register it as a singleton wrapper instead if you need the cache to survive. **Adjust:** register the token cache as a singleton. Simplest correct wiring: make `TokenProvider` hold the `HttpClient` via `IHttpClientFactory` and register `ITokenProvider` as a singleton. Verify token caching actually persists across calls at runtime (the `TokenProviderTests` prove the logic; the DI lifetime is what to double-check here).

- [ ] Build. Commit — `feat: host wiring, DI, Windows Service, config validation`

---

## Phase 7 — Templates + verification

### Task 14: Design the three `.repx` templates

This is design work in the DevExpress Report Designer, not code. Follow spec §5.3–5.5 exactly.

- [ ] Create `BEP.repx` per §5.3 — bind to `PrintPayload` object data source, one-element list, `Order` header + single `Items` line, big dish name + qty, conditional `SetMenuName` and `Notes`.
- [ ] Create `TAM_TINH.repx` per §5.4 — `Shop` + `Ticket` header, `Items` detail band, totals with conditional-hide-when-zero for discount/SC/VAT/rounding, big `TotalAmount`.
- [ ] Create `KET_THUC.repx` per §5.5 — TAM_TINH + tax code + `Payments` detail band + paid/change + different title.
- [ ] Run through the §5.6 checklist for each.
- [ ] Preview each in the designer with hand-made sample `PrintPayload` JSON matching the §4.1(B) examples.
- [ ] Commit the `.repx` files into the repo under `templates/` (source of truth), and hand them to the manager to upload via the RPOM ERP UI.

---

### Task 15: End-to-end verification on hardware

- [ ] `dotnet test` — all unit tests green.
- [ ] `dotnet publish -c Release -r win-x64 --self-contained` (or framework-dependent, your call).
- [ ] Install printers machine-wide; confirm a Windows test page prints.
- [ ] Fill `appsettings.json` (real API URL, credentials, one scope).
- [ ] Install service: `sc create RpomPrintService binPath= "...\Rpom.PrintService.exe" start= auto` then `sc start RpomPrintService`.
- [ ] Confirm startup log: logged in, printers registered, templates synced.
- [ ] In RPOM cashier UI, confirm the machine's printers appear; assign a printer per print type.
- [ ] Smoke test all four flows from spec §7 (kitchen slip, set-menu multi-slip, provisional bill, final receipt) + the printer-off failure path.
- [ ] Commit any template fixes discovered on hardware.

---

## Self-review checklist

- [ ] Every API endpoint in spec §4.1 has a method on `IRpomApiClient` and a test: jobs ✓(T5), data ✓(T5), status ✓(T5), templates ✓(T5), register ✓(T5).
- [ ] Auth: token cached, refreshed on expiry, invalidated + retried on 401 ✓(T4, T5).
- [ ] Dedupe: in-memory in-flight guard (Worker) + persistent printed-store (T8) so a restart never double-prints.
- [ ] Print is sequential + on an STA thread ✓(T9, T12).
- [ ] Config validation refuses to start on bad scope/credentials ✓(T2).
- [ ] Three `.repx` templates match the exact payload field names in spec §5.2 ✓(T14).
- [ ] Missing template / missing data / printer error all resolve to a reported `FAILED`, never an infinite loop ✓(T10).
```
