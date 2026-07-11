# Kitchen Late Detection & Rush (Hối bếp) — Design

**Date:** 2026-07-05
**Status:** Approved (brainstorming)
**Scope:** Backend (Rpom-backend). **This plan implements Part A (Late) ONLY.** Part B (Rush) is owned by another developer and is kept below as design reference / out of scope. FE surfacing described for contract only.

## Scope split (2026-07-05)
- **In scope (this plan):** Late detection & marking — `Item.PrepMinutes`, `OrderItem.IsLate` + `OrderItemDetail.IsLate`, `OrderItem.LateMinutes` + `OrderItemDetail.LateMinutes`, the `MarkLateOrderItemsJob`, `LateMinutes` computed at MarkDone, and surfacing `IsLate`/`LateMinutes` to KDS + cashier reads.
- **Out of scope (another dev):** All of Part B — rush / `KitchenMessage` table / rush endpoints / `kitchen:rush` + `kitchen_message:mark_read` permissions / `IsRushed` + `RushCount` on read models. Design below is reference only; **do not implement it in this plan.**

## Problem

The cashier / order screen needs two capabilities for sent-to-kitchen dishes:

1. **Late (trễ)** — flag dishes sent but not yet cooked for too long, so staff see the kitchen is behind (maps to **FE-41 / SC-306 Delayed Orders Alert View**).
2. **Rush (hối bếp)** — let the cashier chase the specific station(s) that are behind (new capability; surfaces via the KDS banner pattern of **SC-303**).

## Current state (what this changes)

- `OrderItem.Status` runs `PENDING → PROCESSING → READY → DONE`; `OrderItemStatus.cs:18` documents intent that *LATE is derived, not a stored status*.
- **Late is currently FE-computed**: `KdsBoard.tsx` computes elapsed from `SentAt` and hardcodes a 30-minute "Trễ" badge. The BE config key `kitchen.late_threshold_minutes` (default **15**) exists at `ConfigCodes.cs:26` / `ConfigValueSeeder.cs:41` but **no BE handler consumes it** — a known FE/BE inconsistency (15 vs 30).
- **This design makes the BE authoritative**: a per-item threshold, a background job that stamps `IsLate`, and that flag drives both the KDS display and the server-side rush gate. It **reuses** the existing config key `kitchen.late_threshold_minutes` as the global fallback (no new key).
- **Rush does not exist yet.**

## Key decisions (locked)

| # | Decision | Choice |
|---|---|---|
| 1 | Late definition | Dish still **PENDING** and `now − SentAt > threshold` (kitchen hasn't started it). |
| 2 | Late threshold source | **Per Item** (`Item.PrepMinutes`), fallback to `kitchen.late_threshold_minutes` (15). |
| 3 | Late mechanism | **Background job** stamps a stored `IsLate` flag + touches `UpdatedAt`. |
| 4 | Late granularity | Both **`OrderItem`** (standalone dishes) and **`OrderItemDetail`** (kitchen-routed set components), independently. |
| 5 | `IsLate` lifecycle | **Sticky** — once true, never cleared (historical "was late"). |
| 6 | Rush model | **Station-targeted message** (`KitchenMessage` table), F2-style — NOT a flag on Order. |
| 7 | Rush gate | Only when the order has ≥1 currently-late dish. |
| 8 | Rush fan-out | One message **per station** that has a late dish in that order. |
| 9 | Rush ack | Kitchen presses **READ manually** (no auto-clear on start-cook). |
| 10 | `KitchenMessage.SentByStaffAccountId` | Kept as functional "from" (message payload), despite the general no-`CreatedById` convention. |

### F2 evidence (OLIVIA_TT, cherry-picked)
- Per-item threshold: `Kitchen_WorkingData.PIE_MADETIME` = per-item made-time budget; `sp_API_Kitchen_GetWorkingData` computes `Late = DATEDIFF(MINUTE, KWD_STARTCOOK, GETDATE()) > PIE_MADETIME`. (F2 clocks from START_COOK; we clock from `SentAt` — see decision #1. F2's cook-time late deferred to v2.)
- Rush = station message: `sp_API_Message_SendMessage` Type=1 inserts `RESKITCHENMESSAGE(REK_AUTOID, RKM_CONTENT, RKM_REMINDTIME, RKM_STATUS, OBJ_SEND)` to one/more kitchens. Confirms rush belongs on a station-targeted message, not the Order.

---

# Part A — Late detection

## A.1 Backend — schema

**`Item`** (`src/Rpom.Domain/Menu/Item.cs`) — add:
```csharp
/// <summary>Expected prep time (minutes) used for the KDS "late" alert.
/// NULL → global fallback ConfigCodes.KitchenLateThresholdMinutes (15).</summary>
public int? PrepMinutes { get; set; }
```

**`OrderItem`** (`src/Rpom.Domain/Sales/OrderItem.cs`) — add:
```csharp
/// <summary>Stamped by MarkLateOrderItemsJob when a PENDING kitchen-routed line
/// exceeds its prep threshold. Sticky — never cleared. Live "late" display source.</summary>
public bool IsLate { get; set; }

/// <summary>Frozen at MarkDone: minutes the dish was late =
/// round((DoneAt − SentAt) in minutes) − (Item.PrepMinutes ?? 15). Signed (negative = ahead
/// of budget). NULL until DONE; stays NULL for CANCELLED. For late-dish reporting.</summary>
public int? LateMinutes { get; set; }
```

**`OrderItemDetail`** (`src/Rpom.Domain/Sales/OrderItemDetail.cs`) — add the same `bool IsLate` and `int? LateMinutes` (for kitchen-routed set components; `LateMinutes` computed at MarkDoneComponent using the parent's `SentAt` and the component item's `PrepMinutes`).

Config: **reuse** `ConfigCodes.KitchenLateThresholdMinutes` (`"kitchen.late_threshold_minutes"`, seeded `"15"`). No new key.

## A.2 Backend — late rule

A dish (line or component) is late when:
```
Status = PENDING
AND KitchenStationId IS NOT NULL
AND now − SentAt > COALESCE(Item.PrepMinutes, 15)
```
- **Clock:** `OrderItem.SentAt`. Components inherit the parent `OrderItem.SentAt` (they have no independent send time — matches KDS `d.OrderItem.SentAt`).
- **Threshold:** each row uses **its own item's** `PrepMinutes` — a component uses the component item's `PrepMinutes`, not the parent's.

## A.3 Backend — background job `MarkLateOrderItemsJob`

Quartz `IJob` in `Rpom.Infrastructure`, registered via `IConfigureOptions<QuartzOptions>` (mirror `ProcessOutboxJob` / `ConfigureProcessOutboxJob`). Interval config (default 30s), `[DisallowConcurrentExecution]`. Two set-based `UPDATE`s (no cursor/RBAR):

```sql
-- 1) Standalone dishes
UPDATE oi
SET    oi.IsLate = true, oi.UpdatedAt = @now
FROM   "OrderItems" oi
JOIN   "Items" it ON it."Id" = oi."ItemId"
WHERE  oi."Status" = 'PENDING'
  AND  oi."IsLate" = false
  AND  oi."KitchenStationId" IS NOT NULL
  AND  @now > oi."SentAt" + make_interval(mins => COALESCE(it."PrepMinutes", @default));

-- 2) Kitchen-routed set components (clock from parent SentAt, component's own PrepMinutes)
UPDATE d
SET    d.IsLate = true, d.UpdatedAt = @now
FROM   "OrderItemDetails" d
JOIN   "OrderItems" oi ON oi."Id" = d."OrderItemId"
JOIN   "Items" it ON it."Id" = d."ItemId"
WHERE  d."Status" = 'PENDING'
  AND  d."IsLate" = false
  AND  d."KitchenStationId" IS NOT NULL
  AND  @now > oi."SentAt" + make_interval(mins => COALESCE(it."PrepMinutes", @default));
```
- **Idempotent**: the `IsLate = false` predicate means each row is stamped once (false→true). Sticky — never reset (decision #5; `StartCookOrderItem` / `StartCookComponent` are left unchanged).
- `@default` read from `IRoundingConfig`-style config lookup of `kitchen.late_threshold_minutes` at job start.
- **No DomainVersion bump** — surfaces via the KDS/cashier full refetch (and later per-row `UpdatedAt` delta).

## A.4 Backend — surfacing (read models)

**KDS** — `GetKitchenOrders` (`src/Rpom.Application/Kitchen/GetKitchenOrders/GetKitchenOrders.cs`):
```csharp
public sealed record KitchenItem(
    /* …existing… */,
    bool IsLate);          // + from OrderItem.IsLate OR OrderItemDetail.IsLate (row is already unified)

public sealed record KitchenOrder(
    /* …existing… */,
    bool IsLate);          // + true if any line/component of the batch is late
```

**Cashier** — `GetTicketDetails` (`src/Rpom.Application/Cashier/GetTicketDetails/GetTicketDetails.cs`):
```csharp
public sealed record OrderedItem(/* …existing… */, bool IsLate, int? LateMinutes);
public sealed record OrderedComponent(/* …existing… */, bool IsLate, int? LateMinutes);
public sealed record OrderBatch(/* …existing… */, bool IsLate); // any late in batch
```

## A.6 Backend — LateMinutes at completion (MarkDone)

Computed and **frozen** when a dish reaches DONE (freezing at completion means a later `Item.PrepMinutes` edit cannot corrupt history):

- `MarkDoneOrderItem` handler (`src/Rpom.Application/Cashier/MarkDoneOrderItem/MarkDoneOrderItem.cs`): for each line transitioning READY→DONE, set
  `oi.LateMinutes = (int)Math.Round((oi.DoneAt − oi.SentAt).TotalMinutes) − (Item.PrepMinutes ?? 15)`.
- `MarkDoneComponent` handler (`src/Rpom.Application/Cashier/MarkDoneComponent/MarkDoneComponent.cs`): for each component READY→DONE, set
  `d.LateMinutes = (int)Math.Round((d.DoneAt − parent.SentAt).TotalMinutes) − (componentItem.PrepMinutes ?? 15)`.
- Anchor = **`DoneAt`** (total customer wait: kitchen + running the food), per decision. Signed value kept (negative = served ahead of budget). Fallback threshold read via `IConfigValueService.GetIntAsync(ConfigCodes.KitchenLateThresholdMinutes, 15, ct)`.
- No `AuditLog`, no version bump beyond what MarkDone already does.

## A.5 UI — Late

**KDS Main Board (SC-301) / Order Detail Card (SC-302)** — extends existing `KdsBoard.tsx`:
- Each dish tile that is `IsLate` shows a red **"TRỄ"** badge and a red left border; the elapsed timer (already shown) turns red. Replaces today's FE-hardcoded 30-min rule — the badge now reflects the BE `IsLate` flag (per-item threshold).
- A batch card with `KitchenOrder.IsLate = true` gets a red header accent and sorts above non-late batches (below manual pins).
- **Delayed Orders Alert View (SC-306)**: a filter/toggle on the board showing only batches with `IsLate` dishes — a straight filter on the same feed, no new endpoint.

**Cashier Bill Review (SC-402)**: in the ordered-items list (grouped by "Đợt N"), a line with `OrderedItem.IsLate` shows a small red "Trễ" chip next to its status; a batch header with `OrderBatch.IsLate` shows a "Trễ" chip. This is what enables the Rush button (below).

*(Exact styling follows the existing `KdsBoard.tsx` badge components and the cashier bill-review component; no new layout is introduced.)*

---

# Part B — Rush (Hối bếp) — OUT OF SCOPE (owned by another developer)

> The following is design reference only. **Do NOT implement it in this plan.** Another developer owns the rush API.

## B.1 Backend — new entity `KitchenMessage`

`src/Rpom.Domain/Operations/KitchenMessage.cs` (append-only → only `CreatedAt`):
```csharp
public class KitchenMessage : Entity
{
    public long Id { get; set; }
    public int KitchenStationId { get; set; }      // target station (one row per station)
    public long? OrderId { get; set; }             // context: the batch that triggered the rush
    public long? TicketId { get; set; }            // context: for "Bàn 5 · Đợt 2" display
    public string? Content { get; set; }           // optional free text, max 200
    public string Status { get; set; } = KitchenMessageStatus.Unread; // UNREAD | READ
    public DateTime RemindAt { get; set; }         // v1 = now; kept for future scheduled reminders
    public int? SentByStaffAccountId { get; set; } // functional "from"
    public DateTime CreatedAt { get; set; }

    public virtual KitchenStation KitchenStation { get; set; } = null!;
    public virtual Order? Order { get; set; }
    public virtual Ticket? Ticket { get; set; }
    public virtual StaffAccount? SentByStaffAccount { get; set; }
}
```
`KitchenMessageStatus` (`const string Unread = "UNREAD"; Read = "READ";`) + `KitchenMessageErrors` (`KitchenMessage.NotFound`). `Order.NotLate` added to `OrderItemErrors`/a suitable errors file.

## B.2 Backend — endpoints

| Method | Route | Persona | Permission | Purpose |
|---|---|---|---|---|
| `POST` | `/api/cashier/orders/{orderId}/rush` | Cashier | `kitchen:rush` (new) | Send rush to the station(s) of this order's late dishes. |
| `GET` | `/api/kitchen/messages` | Kitchen | `kds:view` (reuse) | UNREAD messages for the current station. |
| `POST` | `/api/kitchen/messages/{id}/read` | Kitchen | `kitchen_message:mark_read` (new) | Mark a message READ. |

**Rush** — `src/Rpom.Application/Cashier/RushOrder/RushOrder.cs`:
```csharp
public static class RushOrder
{
    public sealed record Command(long OrderId, string? Content) : ICommand<Response>;
    public sealed record Response(int MessagesSent, IReadOnlyList<int> StationIds);

    internal sealed class Handler(IDbContext db, ICurrentStaff staff, IDateTimeProvider clock)
        : ICommandHandler<Command, Response>
    {
        // 1. Load order + ticket; guard ticket OPEN + table lock (cashier-mutation guards).
        // 2. Collect DISTINCT KitchenStationId of late dishes in this order:
        //      OrderItems  WHERE OrderId=@id AND Status=PENDING AND IsLate AND KitchenStationId IS NOT NULL
        //      UNION
        //      OrderItemDetails d JOIN OrderItems oi ... WHERE oi.OrderId=@id AND d.Status=PENDING AND d.IsLate AND d.KitchenStationId IS NOT NULL
        // 3. If no station → Result.Failure(Order.NotLate).
        // 4. Insert one KitchenMessage per station (UNREAD, OrderId, TicketId, Content, RemindAt=now, SentBy=staff).
        // 5. AuditLog action "RUSH" (one summary row for the order). SaveChanges. No version bump.
    }
}
```

**Kitchen reads** — `GetKitchenMessages` returns UNREAD rows for `staff.KitchenStationId`, newest first, with order/ticket/table context for the banner.

**Mark read** — `MarkKitchenMessageRead` sets `Status=READ` (single-row; READ is terminal/idempotent, no optimistic token needed).

## B.3 Backend — surfacing on existing reads

`GetKitchenOrders.KitchenOrder`:
```csharp
bool IsRushed,   // has ≥1 UNREAD KitchenMessage for this OrderId + current station
int RushCount)   // count of such unread messages (derived — replaces any stored counter)
```
Rushed batches float to the top of their area group, below manual pins.

`GetTicketDetails.OrderBatch += bool IsRushed` (any unread message for the order) → cashier sees "đã hối, chờ bếp" and avoids duplicate rushes.

## B.4 UI — Rush

**Cashier Bill Review (SC-402)** — the trigger:
- On a batch header ("Đợt N") whose `IsLate = true`, a **"Hối bếp"** button appears (hidden/disabled when `IsLate = false` — enforces the gate visually; server re-checks).
- Click → optional short note dialog → `POST …/rush`. On success the button becomes a muted **"Đã hối · chờ bếp"** state driven by `OrderBatch.IsRushed`.

**KDS (SC-303 banner + board)** — what the kitchen sees after a rush:
- A dismissible **notification banner** at the top of the board (SC-303 pattern), one per UNREAD message: e.g. **"🔔 HỐI — Bàn 5 · Đợt 2"** + optional note + time, fed by `GET /api/kitchen/messages`. A **"Đã nhận"** button on the banner calls mark-read.
- On the board, the affected batch card shows a pulsing **"HỐI ×N"** badge (`IsRushed` / `RushCount`) and floats to the top (below pins) until the messages are marked read.

*(Banner reuses the existing KDS notification/alert component pattern used for out-of-stock pushes; no new layout.)*

---

# Cross-cutting (Part A only)

- **Migration** (`AddKitchenLateDetection`): add `Item.PrepMinutes`, `OrderItem.IsLate`, `OrderItem.LateMinutes`, `OrderItemDetail.IsLate`, `OrderItemDetail.LateMinutes`. No config seed change (reuse existing `kitchen.late_threshold_minutes` = 15). Support indexes for the job scan: `OrderItem(Status, IsLate)`, `OrderItemDetail(Status, IsLate)`.
- **Concurrency**: the job's late-marking is idempotent (monotonic `false→true` guarded by `IsLate = false`); `LateMinutes` is written once inside the existing MarkDone transaction. No new locking.
- **DomainVersion**: the late-marking command bumps `VersionScopes.Kitchen` **conditionally** — only on a scan where ≥1 new dish crossed the threshold (`lateLines.Count + lateComps.Count > 0`). This matches every sibling OrderItem-status handler (`StartCookOrderItem.cs:93`, `MarkDoneOrderItem.cs:84`, `PinKitchenOrder.cs:58`, …), which all bump `KITCHEN` so the version-gated KDS board refetches. Because `IsLate` is sticky, an already-late row is excluded next scan (`WHERE !IsLate`), so the bump fires only when the board actually changed — not every 30s. No `FLOOR_PLAN` bump (late doesn't change floor-plan state). Editing `Item.PrepMinutes` via `UpdateItem` may also bump `KITCHEN` — low priority; the job reads the threshold live.
- **Permissions**: none new in scope (rush permissions are Part B / another dev).

## Forward-compat
When the `?updatedSince=` delta-cursor KDS lands (`Versioning_Strategy.md:71`; not implemented — `GetKitchenOrdersEndpoint.cs:12` full-refetches today), the rush action must **also** touch the affected child `OrderItem.UpdatedAt` / `OrderItemDetail.UpdatedAt` so the batch re-enters the delta. Full-refetch handles it today.

## Deferred (v2)
- F2-style **cook-time late** (`now − StartCookAt > threshold`) as a second, independent metric.
- **Scheduled reminders** via `KitchenMessage.RemindAt`.
- Late **reporting/aggregation** (F2 `Kitchen_LateReport` equivalent).

## Out of scope
- FE implementation (badges, banner, button, sort/highlight) — described for contract only; styling follows existing `KdsBoard.tsx` + cashier bill-review components.
- Multi-currency / multi-warehouse / multi-tenant F2 concepts (dropped per project conventions).
