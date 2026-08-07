# Windows Print Service — Amendment to the 2026-07-01 Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build the Windows Print Service, following `2026-07-01-print-service-windows-plan.md` with the changes recorded here.

**Read this document first, then that plan.** The July plan is still the implementation guide — its 15 tasks, code samples and TDD cycles all stand except where this amendment overrides them. Nothing here replaces it wholesale.

**Why an amendment and not a rewrite:** four design decisions changed on 2026-08-06, and the backend changed under the plan across 10 commits. The July plan is 1750 lines of still-correct detail; only about 15% of it moved.

**Design spec:** `2026-08-06-print-decisions-design.md` — §2.1, §2.3, §2.6, §2.7, §2.8, §3.

**Depends on:** plan 1 (`2026-08-06-print-backend-alignment.md`), fully landed. Plan 2 (Operations FE) is independent — this service does not need it.

**Where this runs:** a Windows machine with a DevExpress licence, not the Mac the backend was built on. Everything below assumes that machine.

---

## 1. What changed since the July plan

| # | Change | Effect on the plan |
|---|---|---|
| 1 | **Templates ship on disk, not in the DB** (§2.8). `PrintTemplate`, `GetUpdatedTemplates` and the incremental-sync cursor were deleted from the backend in `20b567f`. | Task 6 and Task 7 are cut down to a single local cache. |
| 2 | **Duplicate prints are accepted** (§3). No local store of already-printed job ids. | Task 8 is deleted. |
| 3 | **A fourth print type, `KIEM_MON`** (§2.3) — the item-check slip. | Task 3 constants, Task 14 templates. |
| 4 | **`KET_THUC` renders from the invoice snapshot** (`66b19c8`). | No code change here — the payload shape is unchanged — but the template author must know the receipt is frozen at close time. |
| 5 | **The service account now exists** (`1849290`): username `print-service`, one permission `print:service_access`. | Task 2 / Task 13 config, Task 15 verification. |

Everything else in the July plan — the solution scaffold, options validation, `TokenProvider`, `RpomApiClient`, the STA thread runner, the DevExpress printer wrapper, `JobProcessor`, `Worker`, `Program.cs` — stands as written.

---

## 2. Revised file structure

Replace the "File structure" block at `2026-07-01-print-service-windows-plan.md:24-84` with this. Deletions are marked; everything else is unchanged from July.

```
Rpom.PrintService.sln
src/Rpom.PrintService/
├── Rpom.PrintService.csproj
├── Program.cs
├── appsettings.json
├── Templates/                          # the four .repx files ship here, in the build output
│   ├── BEP.repx
│   ├── KIEM_MON.repx
│   ├── TAM_TINH.repx
│   └── KET_THUC.repx
├── Configuration/
│   ├── ApiOptions.cs
│   ├── ScopeOptions.cs
│   ├── PollOptions.cs
│   └── PrintServiceOptions.cs
├── Api/
│   ├── IRpomApiClient.cs
│   ├── RpomApiClient.cs
│   ├── ApiResult.cs
│   ├── ITokenProvider.cs
│   ├── TokenProvider.cs
│   └── Contracts/
│       ├── LoginContracts.cs
│       ├── PrintJobContracts.cs
│       ├── PrintPayload.cs
│       ├── UpdateStatusContracts.cs
│       ├── RegisterPrintersContracts.cs
│       └── PrintConstants.cs
│       ✗ TemplateContracts.cs          — DELETED (no template endpoint)
├── Printing/
│   ├── IPrinterEnumerator.cs
│   ├── PrinterEnumerator.cs
│   ├── IReportPrinter.cs
│   ├── DevExpressReportPrinter.cs
│   └── StaThreadRunner.cs
├── Templates/
│   ├── ITemplateCache.cs               # now: locate a .repx on disk. No syncing.
│   └── TemplateCache.cs
│   ✗ ITemplateSync.cs / TemplateSync.cs              — DELETED
│   ✗ IVersionCursorStore.cs / VersionCursorStore.cs  — DELETED
├── Jobs/
│   ├── IJobProcessor.cs
│   └── JobProcessor.cs
│   ✗ IPrintedJobStore.cs / PrintedJobStore.cs        — DELETED
├── Startup/
│   └── StartupTasks.cs                 # register printers only
└── Worker.cs

tests/Rpom.PrintService.Tests/
├── Rpom.PrintService.Tests.csproj
├── Configuration/PrintServiceOptionsTests.cs
├── Api/RpomApiClientTests.cs
├── Api/TokenProviderTests.cs
├── Templates/TemplateCacheTests.cs     # NEW — replaces the two deleted template test files
├── Jobs/JobProcessorTests.cs
└── Fakes/FakeHttpMessageHandler.cs
    ✗ Templates/TemplateSyncTests.cs        — DELETED
    ✗ Templates/VersionCursorStoreTests.cs  — DELETED
    ✗ Jobs/PrintedJobStoreTests.cs          — DELETED
```

Net: 6 source files and 3 test files removed, 1 test file added, 4 `.repx` files added.

---

## 3. Per-task amendments

Work through the July plan task by task. These are the deltas.

### Task 1 — Solution scaffold: **unchanged**

### Task 2 — Options: **one change**

`PrintServiceOptions` keeps `TemplateCacheDir`, but its meaning changes: it is no longer a writable cache the service downloads into, it is **where the shipped `.repx` files live**. Default it to a `Templates` folder beside the executable rather than `C:\ProgramData\...`:

```csharp
public string TemplateDir { get; set; } =
    Path.Combine(AppContext.BaseDirectory, "Templates");
```

Rename the property `TemplateCacheDir` → `TemplateDir` throughout, and drop any validation that the directory is writable — the service only reads from it. Keep the validation that it **exists**.

### Task 3 — API contracts: **two changes**

- [ ] **Add `KIEM_MON`** to `PrintConstants.cs` (July plan lines 466-490):

```csharp
public static class PrintType
{
    public const string TamTinh = "TAM_TINH";
    public const string KetThuc = "KET_THUC";
    public const string Bep = "BEP";
    public const string KiemMon = "KIEM_MON";
}
```

- [ ] **Delete `TemplateContracts.cs`** and its step in the plan. The endpoint it modelled no longer exists.

The `PrintPayload` shape is unchanged. Note for whoever writes the templates: for `KIEM_MON`, every money field on both the ticket header and the item lines is zero by design (`GetPrintData.HandleKiemMonAsync`) — the slip is not a bill. The template must not print totals for it.

### Task 4 — `FakeHttpMessageHandler` + `TokenProvider`: **unchanged**

The credentials are now real: username `print-service`, seeded by `AccessSeeder.SeedPrintServiceAccountAsync`, holding exactly `print:service_access`. Verified working: login returns a token, `GET /api/print/jobs` returns 200, `GET /api/items` returns 403.

### Task 5 — `RpomApiClient`: **one method removed**

Drop `GetUpdatedTemplatesAsync` from `IRpomApiClient` and its implementation and test. The remaining four calls stand:

| Method | Route |
|---|---|
| `RegisterPrintersAsync` | `POST /api/print/printers/register` |
| `GetPendingJobsAsync` | `GET /api/print/jobs?counterId=\|kitchenStationId=&take=` |
| `GetPrintDataAsync` | `GET /api/print/data?type=&entityType=&entityId=` |
| `UpdateJobStatusAsync` | `POST /api/print/jobs/{id}/status` |

### Task 6 — `VersionCursorStore`: **DELETED**

Skip this task entirely. There is no version cursor.

### Task 7 — `TemplateCache` + `TemplateSync`: **replaced**

Replace the whole task with the one below. `TemplateSync` is gone; `TemplateCache` becomes a read-only lookup.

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
///     files on disk — there is no download or sync (design spec §2.8).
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

### Task 8 — `PrintedJobStore`: **DELETED**

Skip entirely. Duplicate prints after a failed status report are an accepted trade-off (design spec §3): if the service prints successfully and then cannot reach the API to mark the job `PRINTED`, the job stays `PENDING` and the next poll prints it again.

Keep the **in-memory** `inFlight` guard inside `JobProcessor`/`Worker` — that still stops the same job being handled twice within one poll cycle. It simply does not survive a restart, which is fine.

### Task 9 — STA runner + DevExpress printer: **unchanged**

Note on licensing (design spec §2.1): this runs on the **DevExpress 30-day trial**. Output carries a trial watermark, which is accepted. **Install the trial close to the demo date** so the 30-day clock does not expire first.

### Task 10 — `JobProcessor`: **two changes**

- [ ] Remove the `IPrintedJobStore` dependency and every branch that consults or writes it.
- [ ] Remove any "resync templates and retry" path. If `TryGetPath` returns false, the job fails immediately and permanently:

```csharp
if (!templateCache.TryGetPath(job.PrintType, out string? templatePath))
{
    await api.UpdateJobStatusAsync(job.PrintJobId, PrintJobStatus.Failed,
        $"No template file for {job.PrintType}", ct);
    return;
}
```

The rest of the task — fetch payload, bind, print on an STA thread, report status, catch and report failures — is unchanged.

### Tasks 11-13 — Startup, Worker, Program.cs: **template sync removed**

- [ ] **Task 11 `StartupTasks`:** drop the initial template sync. Startup is now: log in, then register printers. Add a startup check that logs a warning for each of the four print types whose `.repx` is missing — cheap, and turns a silent runtime failure into an obvious startup message.
- [ ] **Task 12 `Worker`:** drop the per-cycle template sync from the loop. Each cycle is: poll jobs → for each, process.
- [ ] **Task 13 `Program.cs`:** drop the `ITemplateSync` and `IVersionCursorStore` DI registrations; keep `ITemplateCache`, registered with `PrintServiceOptions.TemplateDir`.

Revised `appsettings.json`:

```json
{
  "Api": {
    "BaseUrl": "https://api.example.com",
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
  "TemplateDir": ""
}
```

`TemplateDir` empty means "the `Templates` folder beside the executable". Exactly one of `CounterId` / `KitchenStationId` must be set — the existing options validation already enforces this.

### Task 14 — Templates: **now four, not three**

- [ ] Design **four** `.repx` layouts in the DevExpress Report Designer, 80mm width, named exactly after the print type: `BEP.repx`, `KIEM_MON.repx`, `TAM_TINH.repx`, `KET_THUC.repx`.
- [ ] Set them to **Copy to Output Directory: Copy if newer** in the `.csproj` so they land in `Templates/` next to the executable.

What each must render, from the `GetPrintData` payload:

| Template | Header | Lines | Totals | Payments |
|---|---|---|---|---|
| `BEP` | shop, order number, sent time, ticket code, table, area | the single item + notes; set-menu component shows its combo name | none | none |
| `KIEM_MON` | shop, ticket code, table, area, guest count, opened at | all items: name, quantity, uom | **none — every money field is zero** | none |
| `TAM_TINH` | shop, ticket code, table, area, guest count, opened at, waiter | all items with unit price and line total | subtotal, discount, service charge, VAT, total | none |
| `KET_THUC` | as above | as above, **from the frozen invoice snapshot** | as above + rounding, paid, change | method name + amount per successful payment |

`KET_THUC` reads `TicketInvoice` + `TicketInvoiceLine`, so a reprint months later renders exactly what was charged, matching the reports. It carries **no e-invoice lookup code** — that was decided against (§2.5); the legal invoice reaches the customer through MInvoice.

### Task 15 — End-to-end verification: **revised checklist**

Replace the July checklist with this.

- [ ] Printer driver installed, Windows test page prints.
- [ ] Printer installed **machine-wide**, visible from session 0.
- [ ] `appsettings.json` has the API URL, the `print-service` credentials, and **exactly one** of `CounterId` / `KitchenStationId`.
- [ ] All four `.repx` files present in the output `Templates/` folder.
- [ ] Service installed (`sc create ... start= auto`) and started.
- [ ] Startup log shows: logged in ✓, printers registered ✓, no missing-template warnings.
- [ ] The machine's printers appear in the Operations-FE printer picker (plan 2), or via
      `GET /api/cashier/printers?counterId=`.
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

---

## 4. Documentation

Per `CLAUDE.md` §21.1. `/Users/tuyetlangsa/CapstoneProject/docs` is a **separate git repo**.

- [ ] Update `docs/07-features/12-printing-devices.md`: the Print Service now exists — record its configuration surface, the startup sequence, and where the templates live.
- [ ] Update `Rpom-backend/CHANGES.md` with a dated section for the service.
- [ ] Reassess FE-18 in `docs/01-requirements/Features_and_Screens.md` once the service is running end to end.

---

## 5. Done criteria

- [ ] `dotnet build` and `dotnet test` pass in the `Rpom.PrintService` solution.
- [ ] No reference to template syncing or printed-job dedupe remains:
      `grep -ri "TemplateSync\|VersionCursor\|PrintedJobStore" src/ tests/` returns nothing.
- [ ] All four print types round-trip to paper on real hardware.
- [ ] A failed print is visible as `FAILED` with a readable `error_message` in `print_jobs`.
- [ ] Docs updated and committed in both repos.
