# Reservation List Local-Date Filtering Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make both reservation list APIs return reservations by the POS device's Vietnam calendar date while keeping stored and transported instants in UTC.

**Architecture:** Add one application-layer helper that converts a `DateOnly` in `Asia/Ho_Chi_Minh` to a half-open UTC range. Replace the duplicated UTC-midnight construction in both reservation list handlers with this helper; every other reservation API and the frontend contract remain unchanged.

**Tech Stack:** .NET 10, EF Core, PostgreSQL `timestamp with time zone`, MediatR-style CQRS.

## Global Constraints

- Reservation business dates use `Asia/Ho_Chi_Minh`.
- Reservation instants remain UTC in transport, storage, comparisons, and responses.
- Keep the existing `date=YYYY-MM-DD` API contract.
- Do not modify create, projection, settings, slot, seat, cancel, floor-plan, frontend, or database schema behavior.
- Do not add new automated tests, following the user's stated preference.
- Preserve the untracked `database.dbml` file.

---

### Task 1: Share and apply the Vietnam business-day UTC range

**Files:**
- Create: `src/Rpom.Application/Reservation/ReservationBusinessDate.cs`
- Modify: `src/Rpom.Application/Reservation/GetReservationList/GetReservationList.cs:49-50`
- Modify: `src/Rpom.Application/Reservation/GetAllReservations/GetAllReservations.cs:52-53`
- Modify: `tests/Rpom.Application.Tests/Reservation/GetReservationListTests.cs`
- Modify: `tests/Rpom.Application.Tests/Reservation/GetAllReservationsTests.cs`

**Interfaces:**
- Produces: `ReservationBusinessDate.UtcRange(DateOnly date)` returning `(DateTime StartUtc, DateTime EndUtc)`.
- Consumes: IANA timezone identifier `Asia/Ho_Chi_Minh` and each handler's existing `Query.Date`.

- [ ] **Step 1: Add the shared date-range helper**

Create `ReservationBusinessDate.cs`:

```csharp
namespace Rpom.Application.Reservation;

public static class ReservationBusinessDate
{
    private static readonly TimeZoneInfo VietnamTimeZone =
        TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");

    public static (DateTime StartUtc, DateTime EndUtc) UtcRange(DateOnly date)
    {
        DateTime localStart = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        DateTime localEnd = localStart.AddDays(1);
        return (
            TimeZoneInfo.ConvertTimeToUtc(localStart, VietnamTimeZone),
            TimeZoneInfo.ConvertTimeToUtc(localEnd, VietnamTimeZone));
    }
}
```

The static timezone lookup intentionally fails fast when the deployment cannot resolve the configured IANA zone. `DateTimeKind.Unspecified` is required because `localStart` is a wall-clock time in the explicitly supplied zone.

- [ ] **Step 2: Apply the helper to the counter-scoped list**

In `GetReservationList.Handler`, replace the UTC-midnight construction with:

```csharp
(DateTime dayStart, DateTime dayEnd) = ReservationBusinessDate.UtcRange(request.Date);
```

Keep the existing half-open query predicate unchanged.

- [ ] **Step 3: Apply the helper to the cross-counter list**

In `GetAllReservations.Handler`, make the identical replacement:

```csharp
(DateTime dayStart, DateTime dayEnd) = ReservationBusinessDate.UtcRange(request.Date);
```

Keep counter filtering, status filtering, ordering, lazy expiry, and response mapping unchanged.

- [ ] **Step 4: Align existing test queries with the local-date contract**

The existing tests must derive their request `DateOnly` from the Vietnam representation of each UTC target instant rather than from the UTC calendar date. Add a cached `Asia/Ho_Chi_Minh` timezone and a test helper in each existing list test class:

```csharp
private static readonly TimeZoneInfo VietnamTimeZone =
    TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");

private static DateOnly BusinessDate(DateTime utc) =>
    DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, VietnamTimeZone));
```

Replace each `DateOnly.FromDateTime(target)` used as a list query date with `BusinessDate(target)`. This updates existing test assumptions only; do not add test cases.

- [ ] **Step 5: Verify formatting and compilation**

Run:

```bash
git diff --check
dotnet build --no-restore
```

Expected: both commands exit 0. Existing compiler warnings may remain, but there must be no errors.

- [ ] **Step 6: Run existing reservation list tests**

Run:

```bash
dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --no-build --filter "FullyQualifiedName~GetAllReservationsTests|FullyQualifiedName~GetReservationListTests"
```

Expected: all selected existing tests pass. Do not create new test files or test cases.

- [ ] **Step 7: Review scope and commit**

Confirm the implementation diff contains only the helper, two handlers, and the two existing list test files, then commit:

```bash
git add src/Rpom.Application/Reservation/ReservationBusinessDate.cs \
  src/Rpom.Application/Reservation/GetReservationList/GetReservationList.cs \
  src/Rpom.Application/Reservation/GetAllReservations/GetAllReservations.cs \
  tests/Rpom.Application.Tests/Reservation/GetReservationListTests.cs \
  tests/Rpom.Application.Tests/Reservation/GetAllReservationsTests.cs
git commit -m "fix(reservation): filter lists by local business date"
```
