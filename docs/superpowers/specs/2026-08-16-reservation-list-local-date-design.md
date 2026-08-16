# Reservation List Local-Date Filtering Design

## Goal

Make both reservation list APIs interpret their required `date=YYYY-MM-DD` parameter as a Vietnam calendar date instead of a UTC calendar date. A reservation created for `2026-08-17 06:00` in Vietnam must appear only in the list for `2026-08-17`.

## Confirmed behavior

- RPOM reservation business dates use the `Asia/Ho_Chi_Minh` time zone.
- Reservation instants continue to be sent, stored, compared, and returned in UTC.
- The frontend request contract remains unchanged: it continues sending `date=YYYY-MM-DD`.
- Existing reservation rows require no migration or correction.
- Shift boundaries do not affect reservation list membership.

## Backend design

Add one shared reservation date-range helper that accepts a `DateOnly` and returns a half-open UTC range `[startUtc, endUtc)` corresponding to midnight-to-midnight in `Asia/Ho_Chi_Minh`.

For example, `2026-08-17` becomes:

```text
startUtc = 2026-08-16T17:00:00Z
endUtc   = 2026-08-17T17:00:00Z
```

Both list handlers use this helper before applying their existing query predicates:

- `GetAllReservations.Handler`
- `GetReservationList.Handler`

The existing predicate remains half-open:

```text
TargetTime >= startUtc && TargetTime < endUtc
```

Using a shared helper prevents the two endpoints from drifting and keeps the timezone conversion out of the query handlers. The helper resolves the IANA zone `Asia/Ho_Chi_Minh`; it must not use a hard-coded seven-hour subtraction.

## Unchanged behavior

- `CreateReservation` and `buildTargetTimeIso` remain unchanged.
- Reservation projection, overlap detection, hold/grace calculations, and check-in continue using UTC instants.
- Counter and status filtering remain unchanged.
- Lazy `BOOKED` to `NOT_ARRIVED` expiry remains unchanged.
- No database migration is needed.

## Reservation timezone audit

The complete reservation API surface was traced before implementation:

| API / flow | Time representation | Result |
|---|---|---|
| Create reservation | Frontend local device date/time converted to ISO UTC; backend stores `timestamp with time zone` | Correct under the accepted device-timezone assumption |
| Floor-plan projection | Frontend uses the same ISO UTC builder as create; overlap math compares UTC instants | Correct |
| Reservation slots for date | Operates only on `DateOnly`, `TimeOnly`, and shift wall-clock marks; it does not compare stored instants | Correct |
| Legacy shift reservation slots lookup | Returns wall-clock `HH:mm` marks without assigning a calendar date | Correct and currently unused by the reservation page |
| Reservation settings | Returns `clock.UtcNow`; frontend parses the UTC instant to correct terminal clock drift | Correct |
| Seat reservation | Compares `clock.UtcNow` with the stored UTC target instant | Correct |
| Cancel reservation | Writes cancellation and audit timestamps using `clock.UtcNow` | Correct |
| Cashier floor plan reservation overlay | Compares `clock.UtcNow` with stored UTC hold windows | Correct |
| Counter-scoped reservation list | Incorrectly treats the requested local date as UTC midnight-to-midnight | Must be fixed |
| Cross-counter reservation list | Incorrectly treats the requested local date as UTC midnight-to-midnight | Must be fixed |

The accepted constraint is that the POS device has the correct local timezone. The frontend's current create and display conversions therefore remain unchanged.

## Error handling

Timezone resolution is application configuration, not request input. Failure to resolve `Asia/Ho_Chi_Minh` is a deployment error and should fail fast rather than silently falling back to UTC and returning reservations under the wrong date.

## Verification

- Build the backend solution.
- Run the existing `GetAllReservationsTests` and `GetReservationListTests` suites.
- Do not add new automated tests, following the user's stated preference.
- Manually verify the boundary example: a target instant `2026-08-16T23:00:00Z` is included for `date=2026-08-17` and excluded for `date=2026-08-16`.
