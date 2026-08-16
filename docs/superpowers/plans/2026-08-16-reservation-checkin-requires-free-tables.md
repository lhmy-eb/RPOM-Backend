# Reservation Check-in Requires Free Tables Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Prevent reservation check-in from opening tickets on occupied tables, show booked-but-occupied tables accurately, and keep the reservation confirmation action reachable when many tables are selected.

**Architecture:** The backend remains the authoritative concurrency boundary by rejecting selected tables that already have OPEN tickets inside `SeatReservation`. The frontend composes the realtime floor plan with reservation ownership without overwriting occupancy, initializes selection only from eligible booked tables, and uses a fixed-footer/scrollable-body layout for reservation creation.

**Tech Stack:** .NET 9, EF Core, MediatR-style CQRS, React 19, TypeScript 6, Tailwind CSS 4, Vite 8.

## Global Constraints

- Reservation check-in may open tickets only on tables with no OPEN ticket.
- The restriction is specific to reservation seating; ordinary RPOM ticket operations continue allowing multiple OPEN tickets per table.
- Occupied booked tables must show `Đang dùng` or `Chờ thanh toán` plus `Bàn đã đặt của khách này`.
- Occupied tables must not be selected by default or selectable.
- The confirmation payload must contain only currently selectable tables.
- Do not add new automated tests, per user request.
- Preserve unrelated worktree changes and the untracked `database.dbml` file.

---

### Task 1: Enforce free tables in reservation seating

**Files:**
- Modify: `src/Rpom.Domain/Reservation/ReservationErrors.cs`
- Modify: `src/Rpom.Application/Reservation/SeatReservation/SeatReservation.cs`

**Interfaces:**
- Produces: `ReservationErrors.SeatTableOccupied` with code `Reservation.SeatTableOccupied` and conflict status.
- Consumes: `TicketStatus.Open`, the selected `tableIds`, and the existing transactional command pipeline.

- [ ] **Step 1: Add the dedicated domain error**

Add to `ReservationErrors`:

```csharp
public static readonly Error SeatTableOccupied = Error.Conflict(
    "Reservation.SeatTableOccupied",
    "Một hoặc nhiều bàn được chọn đang có phiếu mở.");
```

- [ ] **Step 2: Reject any selected table with an OPEN ticket**

In `SeatReservation.Handler`, after table existence and same-counter validation and before opening the cash drawer/tickets, query:

```csharp
bool hasOpenTicket = await db.Tickets
    .AnyAsync(t => tableIds.Contains(t.TableId) && t.Status == TicketStatus.Open, ct);
if (hasOpenTicket)
{
    return Result.Failure<Response>(ReservationErrors.SeatTableOccupied);
}
```

This keeps the failure inside the command transaction, before any ticket insert or reservation status mutation.

- [ ] **Step 3: Verify backend behavior without adding tests**

Run:

```bash
dotnet test tests/Rpom.Application.Tests --filter SeatReservationTests
dotnet build Rpom.slnx
```

Expected: both commands exit 0; existing free-table seating behavior remains green.

- [ ] **Step 4: Commit the backend rule**

```bash
git add src/Rpom.Domain/Reservation/ReservationErrors.cs src/Rpom.Application/Reservation/SeatReservation/SeatReservation.cs
git commit -m "fix(reservation): reject occupied tables at check-in"
```

---

### Task 2: Preserve realtime occupancy and mark booked tables in the check-in modal

**Files:**
- Modify: `Operations-Management-System-FE/src/pages/ReservationPage/components/CheckInGuestModal.tsx`
- Modify: `Operations-Management-System-FE/src/pages/ReservationPage/components/ReservationTableCard.tsx`

**Interfaces:**
- Produces: optional `currentReservationTable?: boolean` prop on `ReservationTableCard`.
- Consumes: `ReservationTable.floorStatus`, `ReservationTable.status`, and the current reservation's `tableIds`.

- [ ] **Step 1: Preserve occupied table state**

Build `displayTables` so only a booked table whose realtime `floorStatus` is `AVAILABLE` has its reservation overlay converted to `available`:

```ts
const displayTables = tables.map((table) =>
  ownTableIds.has(table.id) && table.floorStatus === 'AVAILABLE'
    ? { ...table, status: 'available' as const }
    : table,
)
```

- [ ] **Step 2: Initialize and sanitize selection from eligible tables**

Reset selection when the modal/reservation changes. Once fresh `displayTables` are available, initialize it from tables satisfying all three conditions:

```ts
ownTableIds.has(table.id)
&& table.floorStatus === 'AVAILABLE'
&& table.status === 'available'
```

Derive `selectableTableIds` from `displayTables` with `status === 'available'`. Use the intersection of `selectedTableIds` and `selectableTableIds` for button disablement and `onConfirm`, so stale occupied IDs never enter the request.

- [ ] **Step 3: Render reservation ownership on occupied cards**

Pass `currentReservationTable={ownTableIds.has(table.id)}` from `CheckInGuestModal`. In `ReservationTableCard`, when this prop is true and `table.floorStatus === 'OCCUPIED'`, render a compact secondary badge containing:

```text
Bàn đã đặt của khách này
```

Keep the existing dining/checkout content and non-clickable cursor.

- [ ] **Step 4: Verify the frontend compiles**

Run:

```bash
npm run build
npm run lint
```

Expected: both commands exit 0.

---

### Task 3: Load fresh check-in state and recover from occupied-table conflicts

**Files:**
- Modify: `Operations-Management-System-FE/src/pages/ReservationPage/ReservationListPage.tsx`
- Modify: `Operations-Management-System-FE/src/pages/ReservationPage/components/CheckInGuestModal.tsx`
- Modify: `Operations-Management-System-FE/src/services/formatError.ts`

**Interfaces:**
- Produces: `loading?: boolean` prop on `CheckInGuestModal`.
- Consumes: backend error title `Reservation.SeatTableOccupied`.

- [ ] **Step 1: Extract a reusable realtime floor-plan loader**

Create a `useCallback` in `ReservationListPage` that loads both `getFloorPlan(checkInCounterId)` and the reservation projection for the current local time. Before loading, clear `checkInAreas` and `checkInProjection`, and set a new `checkInLoading` state to true. Always clear loading in `finally`.

- [ ] **Step 2: Show an explicit loading state**

Pass `loading={checkInLoading}` to `CheckInGuestModal`. While loading, render the existing progress icon and `Đang tải sơ đồ bàn…` in the table pane; do not initialize default selection from stale or empty data.

- [ ] **Step 3: Handle a concurrent occupancy conflict**

In `handleCheckInConfirm`, keep the modal open when `res.title === 'Reservation.SeatTableOccupied'`, release all acquired locks through the existing failure path, show `notify.apiError(res)`, and call the realtime loader so the newly occupied table is immediately visible and unselected.

- [ ] **Step 4: Map the business error**

Add to `BUSINESS_ERROR_MESSAGES`:

```ts
'Reservation.SeatTableOccupied': 'Một hoặc nhiều bàn được chọn đang có phiếu mở. Vui lòng chọn bàn trống khác.',
```

- [ ] **Step 5: Verify the frontend compiles**

Run:

```bash
npm run build
npm run lint
```

Expected: both commands exit 0.

---

### Task 4: Keep the reservation creation action visible

**Files:**
- Modify: `Operations-Management-System-FE/src/pages/ReservationPage/components/CreateReservationForm.tsx`

**Interfaces:**
- Consumes: existing `CreateReservationForm` props unchanged.
- Produces: a single scrollable form body and fixed confirmation footer.

- [ ] **Step 1: Split the form column into fixed and scrollable regions**

Keep the outer section as `flex min-h-0 ... overflow-hidden`. Make the title header `shrink-0`, wrap all input fields and selected-table content in:

```text
min-h-0 flex-1 overflow-y-auto
```

Remove the selected list's nested `max-h-52 overflow-y-auto`, allowing the middle body to own vertical scrolling.

- [ ] **Step 2: Pin the confirmation action**

Wrap `Xác nhận đặt bàn` in a `shrink-0` footer with a top border and opaque white background. Remove reliance on `mt-auto` for keeping the action in view.

- [ ] **Step 3: Run final verification**

Run:

```bash
npm run build
npm run lint
```

Use the existing local Chromium layout harness or the running application to check `1366x768` with at least three selected tables. Expected: the confirmation button's bounding rectangle remains within the viewport while the middle form body scrolls.

- [ ] **Step 4: Commit frontend changes**

```bash
git add src/pages/ReservationPage/ReservationListPage.tsx src/pages/ReservationPage/components/CheckInGuestModal.tsx src/pages/ReservationPage/components/ReservationTableCard.tsx src/pages/ReservationPage/components/CreateReservationForm.tsx src/services/formatError.ts
git commit -m "fix(reservation): require free tables for check-in"
```
