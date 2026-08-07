# Final Bill: Close, Print, Reprint — Design

**Date:** 2026-08-07
**Status:** Approved
**Supersedes:** the `print.auto_close_after_payment` behaviour described in
`2026-08-06-print-decisions-design.md` §2.2 and `docs/07-features/12-printing-devices.md` §6.2.2.

Separates three things the current code conflates: closing a ticket, printing its final bill, and
reprinting a bill that is already closed.

---

## 1. The problem

### 1.1 One config, wrong name, wrong job

`print.auto_close_after_payment` reads as "auto-close the ticket once payment is complete". It does not
do that. Its only consumer is `CloseTicket.cs:238` — **inside** `CloseTicket`, after the ticket is
already closing. It gates whether to enqueue the print job, nothing else.

Verified: no payment handler closes a ticket. `CreateCashPayment` and `HandleSePayWebhook` contain no
reference to `CloseTicket`; the only two callers of `CloseTicket` are the `/close` endpoint and the
print endpoint's close-then-print branch. The behaviour the name promises **does not exist anywhere**.

The seeder description repeated the error ("Auto tạo lệnh in KET_THUC **+ close ticket** sau khi thanh
toán đủ"). Neither FE reads the config; only NextERP's generic config CRUD window can edit it.

### 1.2 Reprint is impossible

`EnqueuePrintJobEndpoint.cs:24-33` always calls `CloseTicket` first for `KET_THUC`. A ticket being
reprinted is already `CLOSED`, and `CloseTicket.cs:53` rejects any ticket that is not `OPEN` with
`Ticket.NotOpen`. So the one endpoint that could enqueue a reprint refuses to.

---

## 2. Target design

Three independent decisions, three independent mechanisms.

| Decision | Who makes it | Mechanism |
|---|---|---|
| Close the ticket when fully paid | the FE payment screen | new config `pos.auto_close_on_full_payment` |
| Print the final bill when a ticket closes | `CloseTicket` | renamed config `print.auto_print_on_close` |
| Print a final bill on demand (manual / reprint) | the cashier | `POST /api/print/jobs`, no close |

### 2.1 Auto-close on full payment (new)

**Config:** `pos.auto_close_on_full_payment`, Bool, group `Printing`, seeded **`false`**.

Seeded off deliberately: closing is destructive and irreversible (no reopen handler exists), so the
default keeps it a deliberate cashier action. Turning it on is an opt-in convenience.

The **FE** owns this decision, not the backend. When the payment screen observes the ticket fully paid
and the flag is on, it calls `POST /api/cashier/tickets/{id}/close` — the same call the "Kết thúc"
button makes today. No backend logic changes; payment handlers stay unaware of closing.

Rationale for putting it in the FE: the backend would have to close inside a payment handler, which
buries an irreversible state change inside an unrelated transaction and makes partial/split payments
hard to reason about. The FE already knows the remaining balance and already owns the close action.

### 2.2 Auto-print on close (renamed)

**Config:** `print.auto_print_on_close`, Bool, group `Printing`, seeded **`true`**.

Behaviour is exactly what `CloseTicket.cs:236-245` already does — only the code and description change.
`print.auto_close_after_payment` is retired.

Existing databases keep the old row as an orphan; the seeder is additive and never deletes. Anyone who
had deliberately set the old flag must set the new one. This is called out in §5.

When enqueueing, a missing `PrintConfig` for `(CounterId, KET_THUC)` is skipped silently — the ticket
still closes. That silence is deliberate (`2026-08-06-print-decisions-design.md` §3): a missing printer
must never block closing a bill.

### 2.3 Manual print and reprint

`POST /api/print/jobs` becomes a **pure enqueue**: it stamps the printer from `PrintConfig` and inserts
a `PENDING` job. It never closes anything.

The close-then-print branch is deleted. It has no callers — grep confirms no FE anywhere sends
`KET_THUC` to this endpoint; the real flow goes through `closeTicket` plus §2.2. Keeping it would make
the endpoint do two jobs and would keep blocking reprint.

Both new buttons use it unchanged:

- **"In kết thúc"** on the payment screen — prints the final bill without closing.
- **"In lại"** in the ticket list — reprints a closed ticket.

Reprints are ordinary new jobs. There is no reprint counter and no audit distinction: a reprint is
indistinguishable from a first print in `print_jobs`. Accepted — `AuditLog` already records the close,
and the print queue is an operational queue, not an audit trail.

### 2.4 Reading config from the POS

**New endpoint:** `GET /api/cashier/pos-settings`, permission `print:config_manage`.

Returns only the flags the POS needs:

```json
{ "autoCloseOnFullPayment": false }
```

The existing `GET /api/configs` is unusable here: it requires `config:view`, which is a Manager/Owner
permission, and it returns all 69 rows including `azure_openai.api_key`, `einvoice.password` and
`email.smtp_password`. Granting a cashier that permission to read one boolean would expose every
secret in the table.

`print:config_manage` is reused rather than inventing a permission: cashiers already hold it for the
printer picker, and this endpoint serves the same screen family.

New POS-facing flags belong in this response rather than in a widened `/api/configs`.

---

## 3. Resulting flows

**Close, with auto-print on (default):**
```
"Kết thúc" → POST /api/cashier/tickets/{id}/close
           → CloseTicket: close, snapshot, audit
           → print.auto_print_on_close = true → enqueue KET_THUC → PENDING
```

**Close, with auto-close on full payment on:**
```
payment completes → FE sees remaining = 0 and autoCloseOnFullPayment = true
                  → same close call as above (and the same auto-print follows)
```

**Manual print:**
```
"In kết thúc" → POST /api/print/jobs { KET_THUC, TICKET, id } → PENDING
```

**Reprint:**
```
ticket list → "In lại" → POST /api/print/jobs { KET_THUC, TICKET, id } → PENDING
```

The last two are the same call. A closed ticket is fine for both, because the endpoint no longer closes.

---

## 4. Work implied

### Backend

- Add `ConfigCodes.PosAutoCloseOnFullPayment = "pos.auto_close_on_full_payment"`, seed `"false"`.
- Rename `ConfigCodes.PrintAutoCloseAfterPayment` → `PrintAutoPrintOnClose = "print.auto_print_on_close"`,
  seed `"true"`; update `CloseTicket.cs:238` and the XML doc on the constant.
- Delete the close-then-print branch in `EnqueuePrintJobEndpoint.cs:24-33`, and the now-unused
  `CloseTicket` / `Result` imports. Update the endpoint summary — it no longer closes.
- New use case `GetPosSettings` + endpoint `GET /api/cashier/pos-settings`, permission
  `print:config_manage`.
- Tests: `EnqueuePrintJobTests` — a `KET_THUC` job enqueues against an already-`CLOSED` ticket (this is
  the reprint case and would fail today); `GetPosSettings` returns the flag.

### FE Operations

- `printService.ts` — add `getPosSettings()`.
- Payment screen — "In kết thúc" button calling `enqueuePrintJob` with `KET_THUC`; and, when
  `autoCloseOnFullPayment` is on and the balance reaches zero, call `closeTicket` automatically.
- `TicketListPage` / `TicketDetailPanel` — "In lại" button on a closed ticket, calling the same enqueue.

### Docs

`12-printing-devices.md` (config table, §6.2.2, §6.5), `14-configuration-sync.md`,
`Features_and_Screens.md` FE-54 and SC-412 (reprint now exists), `CHANGES.md`.

---

## 5. Migration note

No schema migration. `ConfigValue` rows are data, and the seeder is additive.

On an existing database the retired `print.auto_close_after_payment` row remains and is ignored, while
`print.auto_print_on_close` is inserted with its default `true`. A deployment that had deliberately
turned the old flag **off** will find auto-print back on after this change — set the new flag to
`false` to restore that. Worth a line in the release notes.
