# Print Service — Resolved Design Decisions

**Date:** 2026-08-06
**Status:** Approved
**Supersedes:** the open questions in `2026-06-30-print-service-design.md` §11, and the template-sync
portions of `2026-07-01-print-service-windows-spec.md` / `2026-07-01-print-service-windows-plan.md`.

This document closes every design question that was left hanging on the printing subsystem. The
backend API was built in July 2026 (15 commits, `fcc8b31` → `43b5317`) but the Windows client was
never written and several decisions were never made. Those decisions are made here.

---

## 1. Context — what already exists

| Layer | State |
|---|---|
| Backend API | Complete. Entities, EF configs, migration `20260701014005_AddPrintJobConfigTemplate`, 11 use cases, 5 service endpoints, 3 cashier endpoints, 3 ERP endpoints, 7 test files. |
| Windows Print Service | **Does not exist.** Only a 1053-line spec and a 1750-line plan. No `.csproj`, no code, nothing in git history on any branch. |
| `.repx` templates | **None exist.** No template has ever been designed. |
| FE Operations | Prints in-browser via `window.print()` — `ProvisionalBillPrintModal.tsx:32`, `FoodCheckPrintModal.tsx:32`. Never calls the print API. |
| NextERP | No printing UI beyond a "Printing" config group (`WinConfig.tsx:22`). |

---

## 2. Decisions

### 2.1 Rendering engine — DevExpress under a trial licence

**Chosen:** DevExpress XtraReports with `.repx` layouts, running on the 30-day trial.
**Rejected:** QuestPDF Community (MIT, free for academic use), raw ESC/POS byte streams.

The trial prints a watermark on output and expires after 30 days. Both are accepted. QuestPDF would
have been free and unlimited, but it is code-first: layouts become C# rather than files a designer can
edit, which is a different template story from the one the July spec was built around. Keeping
DevExpress keeps that spec intact.

**Operational note:** install the trial **close to the defence date**. Installing it now risks the
30-day clock expiring before the demo.

**Verified:** no DevExpress licence exists on this machine. `~/.nuget/NuGet/NuGet.Config` lists only
`nuget.org` — no internal DevExpress feed — and the cached `devexpress.reporting.core/25.2.4` package
records `"source": "https://api.nuget.org/v3/index.json"`. The `QuickCashierApp` project on this machine
builds against an F2TECH licence tied to a different machine; it is not available to this project.

### 2.2 One printing path — the queue

**Chosen:** every printed document goes through the `print_jobs` queue. Browser printing is removed.
**Rejected:** keeping `window.print()` for some document types; queue for kitchen only.

The two existing browser-print modals are deleted, along with `TicketPrint/printStyles.ts`, which
becomes dead code. Cashier print buttons call `POST /api/print/jobs` instead.

**Consequence accepted:** when the Print Service is down there is no fallback printing path. See §3.

### 2.3 Four print types — `KIEM_MON` added

`PrintType` gains a fourth constant, `KIEM_MON` (phiếu kiểm món), a counter-scope slip listing items
and quantities with no money on it. It carries item name, quantity, notes and set-menu components,
plus table / ticket code / guest count / open time.

It was previously implemented only in the FE (`FoodCheckPrintModal.tsx`) with no backend counterpart,
and appears in no requirement — `Features_and_Screens.md` has FE-47 (provisional bill) and FE-54
(receipt) but nothing for it. It is kept anyway because it reflects real restaurant practice.

| Type | Scope | Trigger | Data source | EntityType |
|---|---|---|---|---|
| `BEP` | KitchenStation | auto on `SendOrder` | `OrderItem` / `OrderItemDetail` | `ORDER_ITEM`, `ORDER_ITEM_DETAIL` |
| `KIEM_MON` | Counter | cashier button | `TicketItemSum` | `TICKET` |
| `TAM_TINH` | Counter | cashier button | `TicketItemSum` + `Ticket` header | `TICKET` |
| `KET_THUC` | Counter | auto on full payment, or cashier button | `TicketInvoice` + `TicketInvoiceLine` | `TICKET` |

### 2.4 `KET_THUC` reads the immutable invoice snapshot

**Chosen:** `KET_THUC` renders from `TicketInvoice` + `TicketInvoiceLine`.
**Rejected:** keeping the current read from `TicketItemSum` (`GetPrintData.cs:205`).

`TicketInvoice` documents itself as "IMMUTABLE snapshot of the final bill at ticket close time …
source of truth for all reports" (`TicketInvoice.cs:5-10`). Reporting already reads it. Having the
printed receipt read the same rows means receipt and report agree structurally rather than by
coincidence.

Today both paths produce identical output — there is no `ReopenTicket` handler, and `AddRefundLine.cs:56`
rejects any ticket that is not `OPEN`, so `TicketItemSum` is frozen in practice once a ticket closes.
The change is therefore not a bug fix; it is insurance against a future reopen or post-close refund
feature, and it costs one rewritten branch in `GetPrintData` with no schema change.

`TicketInvoiceLine` carries every field `ItemLine` needs (`ItemName`, `UomCode`, `UnitPrice`,
`Quantity`, `TotalAmount`, `DisplayOrder`). `TicketInvoice` carries `TableCode` but only `AreaId`,
so rendering the area name needs a join to `Area`.

### 2.5 The receipt does not carry the e-invoice lookup code

**Chosen:** `KET_THUC` prints no `LookupCode` and no `MCQT`.
**Rejected:** printing a second "lookup slip" after the worker publishes; printing a QR pointing at an
RPOM lookup page.

The MInvoice reference model has the POS print the lookup code on the customer's receipt
(`11-einvoice.md:107`). RPOM deliberately publishes **asynchronously**: `ScheduledPublishAt =
ClosedAt + einvoice.publish_delay_minutes`, seeded at 5 minutes (`ConfigValueSeeder.cs:91`). At the
moment `KET_THUC` prints, `EInvoice.LookupCode` and `EInvoice.Mcqt` are still NULL — the codes do not
exist yet.

Forcing them onto the receipt would drag the design back to a synchronous model that
`11-einvoice.md:128-133` explicitly closed ("Do not re-open this"). The thermal receipt stays a payment
acknowledgement; the legal invoice reaches the customer through MInvoice's own delivery, using the
address already captured in `EInvoice.Email`.

### 2.6 Print Service authenticates as a service account over JWT

**Chosen:** a `StaffAccount` holding exactly one permission, `print:service_access`. The service logs
in like any user and caches the token, re-logging on 401.
**Rejected:** an API-key header.

Nothing new is needed on the backend: `CustomClaimsTransformation` already injects permissions from the
DB per request, and all five service endpoints already carry
`.RequireAuthorization(Permissions.PrintServiceAccess)`. The plan of 2026-07-01 already contains a
`TokenProvider` with login caching and 401 retry. An API-key path would mean writing a second
authentication handler and storing a never-expiring secret in `appsettings.json` on a counter machine.

**One shared account across all machines**, not one per counter. Anyone holding that password can read
any counter's jobs — accepted at capstone scale, recorded here as a deliberate trade-off. Only the
permission catalogue entry exists today (`AccessSeeder.cs:163`); the account itself must be seeded.

### 2.7 One printer per counter — `PrintConfig` is dropped

**Chosen:** each Counter and each KitchenStation has exactly one active printer. `PrinterName` resolves
directly from `Printer` by scope.
**Rejected:** keeping `PrintConfig` and its per-type mapping; moving the mapping into the service's
`appsettings.json`.

`PrintConfig` existed to answer "which of this counter's printers gets this print type". With one
printer per scope the question disappears, and with it the table, its two cashier endpoints, and the
NextERP configuration window that would have driven them.

Multiple copies of a document are still possible without a second printer: `Printer.PrintCopy` already
carries the copy count.

`Printer` and `RegisterPrinters` are **kept**, with one behavioural change.

The July design had the service enumerate **every** Windows printer it could see and push the whole
list up, so that a cashier could pick from a dropdown. That dropdown no longer exists, and enumerating
everything would break the one-printer-per-scope rule immediately: a Windows machine reports
"Microsoft Print to PDF", "OneNote" and similar alongside the real device, so `Printer WHERE
CounterId = @id AND IsActive` would return several rows and the resolution would be ambiguous.

**Rule:** `appsettings.json` names the single Windows printer this service drives, and
`RegisterPrinters` is called with **only that printer**. The existing deactivation logic is unchanged —
any previously registered printer absent from the pushed list is marked `IsActive = false` — so
exactly one active `Printer` row per scope is guaranteed, and the lookup in §4.1 is unambiguous.

Swapping a printer therefore still works remotely-ish: point `appsettings.json` at the new device and
restart; the service re-registers and the old row deactivates on its own.

`PrintJob.PrinterName` stays `NOT NULL` and is still stamped at enqueue time — only the lookup source
changes, from `PrintConfig` to `Printer`. No migration is needed for that column.

### 2.8 Templates live inside the Print Service

**Chosen:** the four `.repx` files ship with the service on disk. `PrintTemplate`, its version cursor,
and the ERP upload/list/delete endpoints are deleted.
**Rejected:** keeping templates in the DB and syncing them by `Version`.

This splits cleanly against §2.7 rather than contradicting it: **operational configuration lives in the
DB, static assets live with the service.** Printer registration changes as hardware changes and must be
visible centrally. A bill layout is drawn once, and editing it requires opening DevExpress Report
Designer on a Windows machine — the same machine the file already sits on.

Cost: changing a layout means copying a file and restarting the service, not uploading through the ERP.

### 2.9 Scope of the poll

The service declares its scope in `appsettings.json` — exactly one of `CounterId` or
`KitchenStationId` — and passes it to `GET /api/print/jobs`. `GetPrintJobs.cs:27-29` filters
`WHERE Status = PENDING AND CounterId = @id` (or `KitchenStationId`).

The poll filters by **scope only, never by print type**. A counter service takes every job for its
counter and reads `printType` off each job to pick the `.repx` and the `GET /api/print/data` query.
Adding a type filter would only force three round trips where one suffices.

---

## 3. Accepted trade-offs

These are deliberate, not oversights.

**Duplicate prints.** If the service prints successfully and then fails to `POST .../status` (API
restart, network blip), the job stays `PENDING` and the next poll prints it again. No local
printed-job store, no server-side leasing. Accepted: a second copy is a minor annoyance, and the
protection costs a whole persistence mechanism.

**Cashiers cannot see job state.** `GetPrintJobs` returns only `PENDING` rows and no `Status` or
`ErrorMessage` field, and it requires `print:service_access`, which cashiers do not hold. A failed
print is therefore silent — the cashier notices no paper and presses print again. Since §2.2 removed
the browser fallback, this is the only recovery path. Consequence: pressing print three times while a
printer is offline queues three jobs, and all three print when it recovers.

**Scope is self-declared.** The token proves "I am a print service", not "I am counter 1". A machine
with the wrong `CounterId` in `appsettings.json` silently drains another counter's queue, printing its
documents in the wrong room. Nothing server-side prevents this;
`2026-07-01-print-service-windows-spec.md` §6.7 already stated correctness depends on exactly one
service per scope. Note that `PosTerminal` and `CustomerDisplay` solve exactly this with a
`DeviceToken` bound to a scope — the Print Service is the one device type that never adopted the
pattern. Tightening it later means registering print services from the ERP and deriving scope from the
token instead of the query string.

**Trial watermark.** DevExpress trial output is watermarked. See §2.1.

---

## 4. Work implied

### 4.1 Backend

- Add `PrintType.KiemMon = "KIEM_MON"`.
- `EnqueuePrintJob.cs:29-33` rejects anything that is not `TAM_TINH` / `KET_THUC` — allow `KIEM_MON`.
- `EnqueuePrintJob.cs:45-53` — resolve `PrinterName` from `Printer` (by `CounterId`, `IsActive`)
  instead of `PrintConfig`. Exactly one row is expected per §2.7; if none, fail with the reworded
  `PrintJobErrors.ConfigMissing`.
- `PrintJobEnqueuer.cs:22-30` — same swap, by `KitchenStationId`. Note the current behaviour silently
  skips an item whose station has no config; after the change every item with a station enqueues.
- `GetPrintData` — add the `KIEM_MON` branch; repoint `KET_THUC` at `TicketInvoice` /
  `TicketInvoiceLine`, joining `Area` for the area name.
- Delete `PrintConfig` (entity, EF config, DbSet) and `PrintTemplate` (entity, EF config, DbSet,
  `PrintTemplateErrors`).
- Delete use cases: `SavePrintConfig`, `GetCounterPrinters`, `UploadPrintTemplate`,
  `ListPrintTemplates`, `DeletePrintTemplate`, `GetUpdatedTemplates` — and their six endpoints.
- Keep `PrintConfigErrors.InvalidScope`; `RegisterPrinters.cs:25` still uses it. The class is now
  misnamed and should move to a printer-scoped errors file. `PrintJobErrors.ConfigMissing` now means
  "no active printer registered for this scope" — reword its message.
- Migration: drop `print_configs`, drop `print_templates`, extend `ck_print_job_type` with `KIEM_MON`.
- Seed the print-service `StaffAccount` with `print:service_access`.
- Tests: delete `SavePrintConfigTests`, `PrintTemplateTests`; update `EnqueuePrintJobTests`,
  `KitchenPrintEnqueueTests`, `GetPrintDataTests`, `RegisterPrintersTests`.

Untouched: `RegisterPrinters`, `GetPrintJobs`, `UpdatePrintJobStatus`, `CloseTicket` auto-enqueue,
`SendOrder` enqueue hook, `Printer`, `PrintJob`.

### 4.2 Print Service (new)

Follow `2026-07-01-print-service-windows-plan.md`, minus the template-sync phase (`VersionCursorStore`,
`TemplateSync`, `GetUpdatedTemplates` client) and minus `PrintedJobStore` (§3). Ship four `.repx`
files. Print sequentially on an STA thread.

`appsettings.json` holds: API base URL, service credentials, scope (exactly one of `CounterId` /
`KitchenStationId`), **the Windows printer name this service drives** (§2.7), poll interval, batch size,
and the template directory.

The plan's startup step "enumerate installed printers and register them all" changes to "register the
single configured printer" per §2.7.

### 4.3 FE Operations

Delete `ProvisionalBillPrintModal`, `FoodCheckPrintModal`, `TicketPrint/printStyles.ts`. Wire the
cashier print buttons — provisional bill, food check, final receipt — to `POST /api/print/jobs`. No
job-status UI.

### 4.4 NextERP

No work. The print-configuration window is unnecessary once `PrintConfig` is gone.

### 4.5 Documentation

Rewrite `docs/07-features/12-printing-devices.md` around this design. Fix the drift already found:

| Location | Problem |
|---|---|
| `CHANGES.md:153-159` | Lists routes that do not exist (`/api/print/jobs/poll`, `/printers/sync`, `/api/erp/print-templates`) and claims `auto_close_after_payment` defaults to `true`; `ConfigValueSeeder.cs:68` seeds `"false"`. |
| `12-printing-devices.md` §6.2.2 | Omits the config gate on `CloseTicket` auto-print. |
| `.dbml` | `PrintJob` status listed as `PENDING\|DONE\|FAILED`; code uses `PRINTED`. |
| `Business_Flows.md` | Printer routes wrong — see `TODO-Business_Flows.md:39-47`. |
| KF3 | Handler path given as `Rpom.Application/PrintTemplates/`; actual is `Rpom.Application/Printing/`. |
| `Features_and_Screens.md:70` | FE-18 describes printer management as partial with a missing UI; restate against this design. |
| `Features_and_Screens.md:45` | FE-05 claims a printable shift report. No such feature exists — no print call or print CSS anywhere in the shift-close screens. |
