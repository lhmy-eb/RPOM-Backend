# Kitchen Late Detection & Rush (Hối bếp) — Design

**Date:** 2026-07-05
**Status:** Approved (brainstorming)
**Scope:** Backend (Rpom-backend). FE surfacing described but not implemented here.

## Problem

The cashier / order screen needs two capabilities for sent-to-kitchen dishes:

1. **Late (trễ)** — flag dishes that have been sent but not yet cooked for too long, so staff can see the kitchen is behind.
2. **Rush (hối bếp)** — let the cashier chase the kitchen on the specific station(s) that are behind.

Today `OrderItem.Status` runs `PENDING → PROCESSING → READY → DONE`; `OrderItemStatus.cs:18` already documents the intent that *LATE is derived, not a stored status*. Neither late detection nor rush exists yet.

## Key decisions (locked)

| # | Decision | Choice |
|---|---|---|
| 1 | Late definition | Dish still **PENDING** and `now − SentAt > threshold` (kitchen hasn't started it). NOT the F2 "cooking overran" definition. |
| 2 | Late threshold source | **Per Item** (`Item.PrepMinutes`), fallback to a global config default. |
| 3 | Late mechanism | **Background job** sets a stored `IsLate` flag + touches `UpdatedAt`. NOT pure derived-at-read. |
| 4 | Late granularity | Both **`OrderItem`** (standalone dishes) and **`OrderItemDetail`** (kitchen-routed set-menu components), independently. |
| 5 | `IsLate` lifecycle | **Sticky** — once true, never cleared (historical "was late"). |
| 6 | Rush model | **Station-targeted message** (`KitchenMessage` table), F2-style — NOT a flag on Order. |
| 7 | Rush gate | Only when the order has ≥1 currently-late dish. |
| 8 | Rush fan-out | One message **per station** that has a late dish in that order (no broadcast to unaffected stations). |
| 9 | Rush ack | Kitchen presses **READ manually**. No auto-clear on start-cook. |

### Why these (evidence)

- **Per-Item threshold** confirmed against F2 `OLIVIA_TT`: `Kitchen_WorkingData.PIE_MADETIME` is a per-item made-time budget; `sp_API_Kitchen_GetWorkingData` computes `Late = DATEDIFF(MINUTE, KWD_STARTCOOK, GETDATE()) > PIE_MADETIME`.
- **F2 late is derived-at-read** (no stored boolean) and aggregated monthly into `Kitchen_LateReport` (buckets 3-5 / 6-10 / >10 min, split cold/hot kitchen). We deliberately diverge to **stored + job** because we want `IsLate` sticky for history and server-authoritative for the rush gate.
- **F2 rush is a station message**, not an order flag: `sp_API_Message_SendMessage` (Type=1) inserts `RESKITCHENMESSAGE(REK_AUTOID, RKM_CONTENT, RKM_REMINDTIME, RKM_STATUS, OBJ_SEND)` targeting one or more kitchens. This validated moving rush off the Order and onto a station-targeted message.
- **Polling reality**: `?updatedSince=` delta-cursor is documented (`docs/04-specs/Versioning_Strategy.md:71`) but NOT implemented — `GET /api/kitchen/orders` (`GetKitchenOrdersEndpoint.cs:12`) full-refetches the board each tick. So today a stored flag surfaces on the next full fetch; touching `UpdatedAt` is forward-compat for when delta polling lands.

## Part A — Late detection

### Schema
- `Item.PrepMinutes int NULL` — expected prep time in minutes. `NULL` → fall back to global default.
- `OrderItem.IsLate bool NOT NULL DEFAULT false` — for standalone dishes (`KitchenStationId != NULL`; set-menu containers are `NULL` and never late themselves).
- `OrderItemDetail.IsLate bool NOT NULL DEFAULT false` — for kitchen-routed set components (`KitchenStationId != NULL`).
- Config seed: `ConfigValue["kitchen.late_pending_minutes"]` (ValueType `NUMBER`, default `"10"`).

### Late rule
A dish (line or component) is late when:
```
Status = PENDING
AND KitchenStationId IS NOT NULL
AND now − SentAt > COALESCE(Item.PrepMinutes, globalDefault)
```
- **Clock:** `OrderItem.SentAt`. Components inherit the parent `OrderItem.SentAt` (they have no independent send time — matches KDS `d.OrderItem.SentAt`).
- **Threshold:** each row uses **its own item's** `PrepMinutes` — a component uses the component item's `PrepMinutes`, not the parent's.

### Background job — `MarkLateOrderItemsJob`
- Quartz `IJob` in `Rpom.Infrastructure`, registered via `IConfigureOptions<QuartzOptions>` (mirror `ProcessOutboxJob` / `ConfigureProcessOutboxJob`). Interval config (e.g. 30s), `[DisallowConcurrentExecution]`.
- Two set-based `UPDATE`s (no cursor/RBAR):
  1. `OrderItems`: `WHERE Status=PENDING AND IsLate=false AND KitchenStationId IS NOT NULL AND now − SentAt > COALESCE(Item.PrepMinutes, @default)` → `SET IsLate=true, UpdatedAt=now`.
  2. `OrderItemDetails`: same predicate, using `OrderItem.SentAt` and the component item's `PrepMinutes` → `SET IsLate=true, UpdatedAt=now`.
- **Idempotent**: the `IsLate=false` predicate means each row is touched exactly once (false→true). Sticky — never reset.
- **No DomainVersion bump.** Late surfaces via the KDS/cashier full refetch (and, later, per-row `UpdatedAt` delta).

### Surfacing
- KDS `GetKitchenOrders`:
  - `KitchenItem += bool IsLate` (sourced from `OrderItem.IsLate` or `OrderItemDetail.IsLate` depending on the row — the KDS already unifies both into one `KitchenItem`).
  - `KitchenOrder += bool IsLate` (any line/component late) for batch highlight/sort.
- Cashier `GetTicketDetails`:
  - `OrderedItem += bool IsLate`; nested component record `+= bool IsLate`.
  - `OrderBatch += bool IsLate` (any).

## Part B — Rush (Hối bếp) as station message

### New table — `KitchenMessage` (append-only)
| Column | Type | Notes |
|---|---|---|
| `Id` | `bigint` PK | |
| `KitchenStationId` | `int` FK → `KitchenStation` | Target station (one row per station). |
| `OrderId` | `long NULL` | Context — the batch that triggered the rush. |
| `TicketId` | `long NULL` | Context — for "Bàn 5 · Đợt 2" display (table/code derivable). |
| `Content` | `nvarchar(200) NULL` | Optional free text (e.g. "khách gấp"). |
| `Status` | `varchar(20)` | `UNREAD | READ`. |
| `RemindAt` | `datetime2(3)` | v1 = now (immediate). Column kept for future scheduled reminders. |
| `SentByStaffAccountId` | `int NULL` | Functional "from" (kitchen needs to know who is chasing). Intentionally kept as message payload despite the general no-`CreatedById` convention. |
| `CreatedAt` | `datetime2(3)` | Append-only audit column. |

### Rush action — `POST /api/cashier/orders/{orderId}/rush`
- Persona: Cashier. Permission: **`kitchen:rush`** (new).
- Consistent cashier-mutation guards: ticket `OPEN` + table lock.
- **Gate:** the order must have ≥1 dish currently late — i.e. any `OrderItem.IsLate` OR `OrderItemDetail.IsLate` among its rows. Else `Result.Failure(Order.NotLate)` (new error).
- **Fan-out:** collect the distinct `KitchenStationId`s that own a *late* dish in this order → insert **one `KitchenMessage` per station** (`Status=UNREAD`, `OrderId`, `TicketId`, optional `Content`, `RemindAt=now`, `SentByStaffAccountId`).
- Write `AuditLog` action `RUSH` (one summary row for the order).
- No DomainVersion bump.

### Kitchen reads — `GET /api/kitchen/messages`
- Persona: Kitchen. Returns `UNREAD` messages for the current station (`ICurrentStaff.KitchenStationId`), newest first, with order/table context. FE renders a banner/toast per message.
- Permission: reuse `kds:view`.

### Kitchen ack — `POST /api/kitchen/messages/{id}/read`
- Persona: Kitchen. Sets `Status=READ`. Single-row update. Manual only (no auto-read on start-cook).
- Permission: **`kitchen_message:mark_read`** (new).

### Surfacing on existing reads
- `GetKitchenOrders.KitchenOrder += bool IsRushed` (has ≥1 `UNREAD` `KitchenMessage` for this `OrderId` + current station) `+ int RushCount` (count of such unread messages — derived; replaces the earlier idea of a stored counter). Rushed batches float to the top of their area group, below manual pins.
- `GetTicketDetails.OrderBatch += bool IsRushed` (has any unread message for the order) so the cashier sees "đã hối, chờ bếp" and avoids duplicate rushes.

## Cross-cutting

- **Migration** (`AddKitchenLateAndRush`): add `Item.PrepMinutes`, `OrderItem.IsLate`, `OrderItemDetail.IsLate`; create `KitchenMessage`; seed `kitchen.late_pending_minutes`. Add a support index for the job scan, e.g. `OrderItem(Status, IsLate)` and `OrderItemDetail(Status, IsLate)` (filtered on `KitchenStationId IS NOT NULL` if the provider supports it).
- **Permissions**: add `kitchen:rush`, `kitchen_message:mark_read` to `Permissions.cs`; seed via `AccessSeeder`; assign `kitchen:rush` to the Cashier role template and `kitchen_message:mark_read` to the Kitchen role template.
- **Concurrency**: job UPDATEs are set-based and idempotent (monotonic flag, last-writer-wins). `KitchenMessage` insert is append-only. Mark-read is a single-row update (optimistic not required — READ is terminal/idempotent).
- **DomainVersion**: editing `Item.PrepMinutes` via `UpdateItem` should bump `KITCHEN` (station-config parity) — low priority, since the job reads the threshold live server-side. Late/rush data itself bumps nothing.
- **Clear on start-cook**: `IsLate` is sticky and NOT cleared by `StartCookOrderItem` / `StartCookComponent` (decision #5). Those handlers are otherwise unchanged.

## Forward-compat notes
- When the `?updatedSince=` delta-cursor KDS is implemented, the rush action must **also** touch the affected child `OrderItem.UpdatedAt` (and `OrderItemDetail.UpdatedAt`) so the batch re-enters the delta — otherwise a message-only write on `KitchenMessage` won't surface in an OrderItem-cursor poll. Full-refetch handles it today.

## Deferred (v2)
- F2-style **cook-time late** (`now − StartCookAt > threshold`) as a second, independent metric alongside the send-time late.
- **Scheduled reminders** via `KitchenMessage.RemindAt` in the future.
- Late **reporting/aggregation** (F2 `Kitchen_LateReport` equivalent).

## Out of scope
- FE implementation (banners, badges, rush button, sort/highlight) — described for contract only.
- Multi-currency / multi-warehouse / multi-tenant F2 concepts (dropped per project conventions).
