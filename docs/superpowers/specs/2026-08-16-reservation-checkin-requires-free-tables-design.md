# Reservation Check-in Requires Free Tables — Design

**Date:** 2026-08-16  
**Status:** Approved behavior, pending implementation

## Scope

Fix two reservation UI defects and make reservation seating reject tables that already have an OPEN ticket.

1. A booked table that is currently occupied must retain its realtime `OCCUPIED` presentation during reservation check-in.
2. Reservation check-in may select only tables with no OPEN ticket.
3. The reservation creation form must keep its confirmation action reachable when many tables are selected.

No unrelated reservation behavior is changed.

## Check-in UI behavior

- A booked table with no OPEN ticket is shown as available for this reservation and is selected by default.
- A booked table with an OPEN ticket keeps its normal `Đang dùng` or `Chờ thanh toán` state.
- An occupied booked table also shows a secondary badge: `Bàn đã đặt của khách này`.
- Occupied tables are not selected by default and cannot be selected.
- Occupied tables not belonging to the reservation keep their existing presentation.
- The confirmation payload contains only currently selectable tables.
- If no selectable table remains, confirmation stays disabled until staff selects another free table in the same counter.
- The modal must not briefly reuse another reservation's stale floor-plan state while realtime data is loading.

## Backend enforcement

`SeatReservation` must treat OPEN tickets as the source of truth for occupancy. After validating the reservation, operation locks, and selected tables, it checks whether any selected table already has an OPEN ticket.

If any selected table is occupied, the command fails atomically with HTTP 409 and the dedicated error `Reservation.SeatTableOccupied`. No ticket is created and the reservation remains `BOOKED`.

This validation is required even though the UI blocks selection, because clients can bypass the UI and table state can change between the realtime floor-plan read and confirmation.

The general RPOM rule allowing multiple OPEN tickets on one table remains unchanged for ordinary ticket operations. The restriction applies specifically to seating a reservation.

## Reservation creation layout

The form column is split into three regions:

- fixed header;
- one scrollable middle content region;
- fixed confirmation footer.

The selected-table list uses the middle region's scrolling instead of increasing the column beyond the viewport. The confirmation button therefore remains visible at reduced viewport heights and when many tables are selected.

## Error handling

- Map the new backend conflict code to a Vietnamese message explaining that one or more selected tables already have an open ticket.
- On this conflict, keep the reservation modal open and refresh its realtime floor plan so staff can choose another table.
- Existing lock, cross-counter, expired-window, and cash-drawer errors remain unchanged.

## Verification

Per user request, no new automated tests will be added. Verification will consist of:

- frontend typecheck/build and lint;
- existing backend reservation tests;
- backend build;
- manual UI checks for an occupied booked table, default selection, disabled selection, and a multi-table form at reduced viewport height.
