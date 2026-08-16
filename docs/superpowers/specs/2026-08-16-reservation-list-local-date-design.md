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

## Error handling

Timezone resolution is application configuration, not request input. Failure to resolve `Asia/Ho_Chi_Minh` is a deployment error and should fail fast rather than silently falling back to UTC and returning reservations under the wrong date.

## Verification

- Build the backend solution.
- Run the existing `GetAllReservationsTests` and `GetReservationListTests` suites.
- Do not add new automated tests, following the user's stated preference.
- Manually verify the boundary example: a target instant `2026-08-16T23:00:00Z` is included for `date=2026-08-17` and excluded for `date=2026-08-16`.

