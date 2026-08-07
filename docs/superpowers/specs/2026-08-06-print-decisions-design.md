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

### 1.1 The flow this design targets

Approved 2026-08-06. Everything in §2 serves this.

**Install.** A Print Service is installed on one machine at one counter, and its `appsettings.json`
records that counter's id. A kitchen install records a kitchen-station id instead. On startup the
service enumerates every Windows printer on its machine and pushes the list to the API against that
scope. This is the only thing the service ever volunteers; it reports what exists and decides nothing.

**Configure.** The cashier screen shows a dropdown of the printers registered for that counter — the
ones the service just inserted — and the cashier assigns one to each counter print type. The KDS does
the same for `BEP`, against the station the user logged into.

**Enqueue.** Two sources:

- `SendOrder` — one kitchen slip **per order item**, because items route to different stations and
  cannot share a slip. Each slip still carries its order context: order number, ticket code, table,
  area.
- Cashier buttons — food check, provisional bill, final receipt — insert one job each.

Either way the job is stamped at enqueue time with its scope and the resolved `printerName`.

**Print.** The service polls for pending jobs matching the scope in its `appsettings.json`. Each job
already carries everything needed. For each one it fetches the dataset, binds it into the matching
`.repx`, and sends it to the Windows spooler through DevExpress using the job's `printerName`.

The division of labour: **the backend decides which printer**; the service reports available printers
once at startup and thereafter only obeys. Scope in `appsettings.json` exists solely to filter the poll.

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

### 2.7 Printer discovery and per-type mapping stay in the database

The July design is kept as-is. A scope may have several printers, and which one serves which print
type is chosen by staff and stored centrally.

**Discovery.** On startup the Print Service enumerates **every** Windows printer visible on its machine
and pushes the whole list to `POST /api/print/printers/register`, tagged with the scope from its
`appsettings.json`. `RegisterPrinters` upserts them and marks any previously registered printer absent
from the list as `IsActive = false`, which is how an unplugged printer is detected. The service never
decides which printer to use — it only reports what exists.

**Mapping.** `PrintConfig` holds one row per `(scope, PrintType)` giving the `PrinterName`. Staff pick
from a dropdown populated by the registered printers for their scope:

- **Cashier** — a print-configuration screen in the Operations FE lists the counter's printers and lets
  the cashier assign one to each of `KIEM_MON`, `TAM_TINH`, `KET_THUC`.
- **Kitchen** — the KDS needs the same thing for `BEP`, scoped to the station the user logged into.
  The station is already known client-side: `authStore.ts` writes `SELECTED_KITCHEN` via
  `persistKitchenStationContext` at login, and `readKitchenStationContext()` reads it back.

**Resolution.** `PrinterName` is resolved from `PrintConfig` at enqueue time and stamped onto the
`PrintJob`, exactly as the current code does. `PrintJob.PrinterName` stays `NOT NULL`. The Print
Service never resolves a printer — it reads `job.printerName` and hands that string to the spooler.

Nothing in this section changes in the backend. `PrintConfig`, `Printer`, `RegisterPrinters`,
`SavePrintConfig` and `GetCounterPrinters` all stay. The gaps are two: there is **no kitchen equivalent
of `GetCounterPrinters`** (`GetCounterPrinters.cs:18` filters on `CounterId` only), and **neither
configuration screen exists in the FE**.

### 2.8 Templates live inside the Print Service

**Chosen:** the four `.repx` files ship with the service on disk. `PrintTemplate`, its version cursor,
and the ERP upload/list/delete endpoints are deleted.
**Rejected:** keeping templates in the DB and syncing them by `Version`.

This splits cleanly against §2.7 rather than contradicting it: **operational configuration lives in the
DB, static assets live with the service.** Printer registration and per-type mapping change as hardware
and staffing change, and must be visible and editable centrally. A bill layout is drawn once, and
editing it requires opening DevExpress Report Designer on a Windows machine — the same machine the file
already sits on.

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

**Add `KIEM_MON`:**

- `PrintType.KiemMon = "KIEM_MON"`.
- `EnqueuePrintJob.cs:29-33` rejects anything that is not `TAM_TINH` / `KET_THUC` — allow `KIEM_MON`.
- `GetPrintData` — new `KIEM_MON` branch: items and quantities from `TicketItemSum`, no money.
- Migration: extend `ck_print_job_type` and `ck_print_config_type` with `KIEM_MON`.

**Repoint the final bill:**

- `GetPrintData` — `KET_THUC` reads `TicketInvoice` + `TicketInvoiceLine` instead of
  `TicketItemSum` (`:205`), joining `Area` for the area name since `TicketInvoice` stores only `AreaId`.

**Kitchen printer picker needs a backend query:**

- New use case `GetKitchenStationPrinters` mirroring `GetCounterPrinters` but filtering on
  `KitchenStationId`. Per the CQRS rule, a separate use case with its own `Response` — do not
  generalise `GetCounterPrinters`.
- `SavePrintConfig` already accepts either scope, so no change there. Check that kitchen staff hold
  `print:config_manage`; grant it, or introduce a kitchen-scoped permission.

**Drop templates from the DB (§2.8):**

- Delete `PrintTemplate` (entity, EF config, DbSet, `PrintTemplateErrors`).
- Delete use cases `UploadPrintTemplate`, `ListPrintTemplates`, `DeletePrintTemplate`,
  `GetUpdatedTemplates` and their four endpoints.
- Migration: drop `print_templates`.
- Delete `PrintTemplateTests`.

**Service account:**

- Seed a `StaffAccount` holding `print:service_access`. The permission itself already exists
  (`AccessSeeder.cs:163`); only the account is missing.

**Tests:** update `EnqueuePrintJobTests` and `GetPrintDataTests` for the two changes above; add
coverage for `GetKitchenStationPrinters`.

**Untouched:** `PrintConfig`, `Printer`, `RegisterPrinters`, `SavePrintConfig`, `GetCounterPrinters`,
`GetPrintJobs`, `UpdatePrintJobStatus`, `PrintJobEnqueuer`, `PrintJob`, the `SendOrder` and
`CloseTicket` enqueue hooks, and the whole `BEP` payload — `GetPrintData.HandleBepAsync` already
returns order number, sent time, ticket code, table code, area name and the single item with its notes,
which is exactly what a kitchen slip needs.

### 4.2 Print Service (new)

Follow `2026-07-01-print-service-windows-plan.md`, minus the template-sync phase (`VersionCursorStore`,
`TemplateSync`, `GetUpdatedTemplates` client) and minus `PrintedJobStore` (§3). Ship four `.repx`
files. Print sequentially on an STA thread.

`appsettings.json` holds: API base URL, service credentials, scope (exactly one of `CounterId` /
`KitchenStationId`), poll interval, batch size, and the template directory. No printer name — the
service enumerates and reports all printers (§2.7), and every job tells it where to print.

Startup and loop, unchanged from the July plan minus template sync:

1. Log in, cache the JWT.
2. Enumerate Windows printers → `POST /api/print/printers/register` with the configured scope.
3. Loop: `GET /api/print/jobs?{scope}&take=N` → for each job, `GET /api/print/data?type=&entityType=&entityId=`
   → load `{printType}.repx` from disk → bind the payload → set `report.PrinterName = job.printerName`
   → `report.Print()` on an STA thread → `POST /api/print/jobs/{id}/status`.

### 4.3 FE Operations

**Cashier printing.** Delete `ProvisionalBillPrintModal`, `FoodCheckPrintModal` and
`TicketPrint/printStyles.ts`. Wire the three print buttons — food check, provisional bill, final
receipt — to `POST /api/print/jobs`. No job-status UI (§3).

**Cashier print configuration.** New screen: for each of `KIEM_MON`, `TAM_TINH`, `KET_THUC`, pick a
printer from a dropdown fed by `GET /api/cashier/printers?counterId=`, save via
`PUT /api/cashier/print-config`.

**Kitchen print configuration.** Same idea in the KDS for `BEP`, scoped to the station from
`readKitchenStationContext()`. Fed by the new `GetKitchenStationPrinters` query, saved through the same
`PUT /api/cashier/print-config`.

### 4.4 NextERP

No work.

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
