# Config Management Page — Design Spec

**Date:** 2026-07-31
**Status:** Draft — pending user review
**Scope:** NextERP + Rpom-backend

---

## 1. Problem

The RPOM system stores all runtime configuration in two database tables (`ConfigValue` and `RoundingConfig`). Backend APIs already exist to read/write these values, but there is **no management UI** in NextERP. The Owner/Manager must currently rely on database access or API calls to change configuration.

## 2. Goals

- Single page in NextERP ("Cấu hình nhà hàng") for managing both `ConfigValue` (52 keys) and `RoundingConfig` (14 keys).
- ConfigValues grouped by functional category (11 groups).
- RoundingConfig displayed as a separate group at the bottom.
- Each config rendered as an appropriate input control based on its `ValueType`.
- Global save: one save button, only changed values sent to backend.

## 3. Non-goals

- No real-time sync between multiple admin sessions.
- No config versioning / audit log (future enhancement).
- No config import/export.

---

## 4. Data Model Changes

### 4.1 New enum — `ConfigGroup`

```csharp
public enum ConfigGroup
{
    RestaurantProfile,   // Thông tin nhà hàng
    Reservation,         // Đặt bàn
    Kitchen,             // Bếp (KDS & ATC)
    CustomerDisplay,     // Màn hình khách & QR
    Printing,            // In ấn
    TableLock,           // Lock bàn
    Pagination,          // Phân trang
    Transfer,            // Chuyển bàn
    EInvoice,            // Hóa đơn điện tử
    Scheduling,          // Lịch làm việc
    Email                // Email (SMTP)
}
```

### 4.2 `ConfigValue` table — add `Group` column

| Column | Type | Nullable | Default |
|---|---|---|---|
| `Group` | `text` (PostgreSQL enum mapped) | NOT NULL | — |

- EF Core maps enum to PostgreSQL text using `HasConversion<string>()`.
- Migration adds the column as NOT NULL (all rows seeded with a group value).
- `ConfigValueSeeder` updated: each default row includes its `ConfigGroup`.

### 4.3 `RoundingConfig` — no schema change

Always rendered as a single group ("Làm tròn") on the frontend. No `Group` column needed.

---

## 5. API Changes

### 5.1 Endpoints summary

| Method | Path | Status | Permission |
|---|---|---|---|
| `GET` | `/api/config-values` | **Modify** — add `group` to response | `config:view` |
| `PUT` | `/api/config-values/{code}` | Keep (backward compat) | `config:manage` |
| `PATCH` | `/api/config-values` | **New** — batch update changed values | `config:manage` |
| `GET` | `/api/rounding-configs` | **New** — list all 14 keys | `config:view` |
| `PUT` | `/api/rounding-configs/{keyCode}` | Keep (backward compat) | `rounding_config:update` |
| `PATCH` | `/api/rounding-configs` | **New** — batch update changed digits | `rounding_config:update` |

### 5.2 `GET /api/config-values` — updated response

```json
[
  {
    "code": "restaurant.name",
    "value": "RPOM Demo",
    "valueType": "Text",
    "description": "Tên nhà hàng hiển thị trên bill",
    "group": "RestaurantProfile"
  }
]
```

### 5.3 `GET /api/rounding-configs` — new

```json
[
  {
    "keyCode": "I_ROUNDPRICEDETAIL",
    "digits": 2,
    "description": "Rounding digits for I_ROUNDPRICEDETAIL"
  }
]
```

### 5.4 `PATCH /api/config-values` — new

**Request:**
```json
{
  "changes": [
    { "code": "restaurant.name", "value": "Nhà hàng ABC" },
    { "code": "restaurant.vat_default_percent", "value": "8" }
  ]
}
```

**Validation per entry:**

| `valueType` | Rule |
|---|---|
| `Bool` | Must be `"true"` or `"false"` |
| `Number` | Must parse as `decimal` |
| `Time` | Must parse as `TimeOnly` (`HH:mm`) |
| `Text` | Non-empty |

**Response:** `200 OK` with list of updated config items.

### 5.5 `PATCH /api/rounding-configs` — new

**Request:**
```json
{
  "changes": [
    { "keyCode": "I_ROUNDPRICEDETAIL", "digits": 3 },
    { "keyCode": "I_ROUNDMENUDISPLAY", "digits": 0 }
  ]
}
```

**Validation:** `digits` must be `short` ≥ 0.

**Response:** `200 OK` with list of updated rounding configs.

### 5.6 Permissions — no change

Existing permissions reused:
- `config:view` — view config page
- `config:manage` — edit + save ConfigValue
- `rounding_config:update` — edit + save RoundingConfig

---

## 6. Frontend UI — WinConfig

### 6.1 Component tree

```
WinConfig
├── Toolbar (title + save button + dirty indicator)
└── AccordionContainer
    ├── AccordionGroup "Thông tin nhà hàng" (6 fields)
    ├── AccordionGroup "Đặt bàn" (3 fields)
    ├── AccordionGroup "Bếp (KDS & ATC)" (10 fields)
    ├── AccordionGroup "Màn hình khách & QR" (4 fields)
    ├── AccordionGroup "In ấn" (2 fields)
    ├── AccordionGroup "Lock bàn" (1 field)
    ├── AccordionGroup "Phân trang" (1 field)
    ├── AccordionGroup "Chuyển bàn" (1 field)
    ├── AccordionGroup "Hóa đơn điện tử" (12 fields)
    ├── AccordionGroup "Lịch làm việc" (10 fields)
    ├── AccordionGroup "Email (SMTP)" (8 fields)
    └── AccordionGroup "Làm tròn" (14 fields — RoundingConfig)
```

### 6.2 Input mapping by `ValueType`

| `ValueType` | Component | Notes |
|---|---|---|
| `Bool` | `<Switch>` / checkbox | `checked = value === "true"` |
| `Number` | `<input type="number">` | `step="any"`, `min=0` for percentages |
| `Text` | `<input type="text">` | Standard text input |
| `Time` | `<input type="time">` | `HH:mm` format |

Each field shows:
- Label (from config code, human-readable)
- Description as help text (muted, below input)
- Current value (editable)

### 6.3 Dirty state tracking

```
originalValues: Map<string, string>   // snapshot from GET API
currentValues:  Map<string, string>   // current edited values
dirtySet:       Set<string>           // codes where current !== original
```

- On load: `originalValues = snapshot from API`
- On edit: update `currentValues`, compare → add/remove from `dirtySet`
- On save success: `originalValues = currentValues`, `dirtySet.clear()`
- Save button: `disabled = dirtySet.size === 0`
- Accordion group header: dot indicator if group contains dirty fields

### 6.4 Accordion behavior

- Multiple groups can be open simultaneously.
- Each group shows count of fields inside.
- Dirty dot indicator on group header when any field in group is changed.
- Smooth scroll between groups.

### 6.5 Save flow

```
User clicks "Lưu thay đổi"
  ├─ ConfigValue dirty fields exist?
  │   └─ PATCH /api/config-values { changes: [...only dirty] }
  ├─ RoundingConfig dirty fields exist?
  │   └─ PATCH /api/rounding-configs { changes: [...only dirty] }
  ├─ Show toast: success / error
  └─ On success: update original snapshot, clear dirty set
```

Both PATCH calls run in parallel if both have dirty fields.

### 6.6 Permission-based rendering

| Permission | Behavior |
|---|---|
| `config:view` only | All inputs disabled (read-only) |
| `config:manage` | ConfigValue fields editable, RoundingConfig read-only |
| `rounding_config:update` | RoundingConfig fields editable |
| Both manage + rounding | Full edit access |

### 6.7 Subsystem registration

Update `subsystems.ts`:

```typescript
{ id: "config", label: "Cấu hình nhà hàng", description: "Restaurant Profile, rounding, einvoice, email...",
  group: "system", showOnDesktop: true, win: "WinConfig" }
```

---

## 7. ConfigGroup ↔ ConfigCode mapping

| Group | ConfigCodes |
|---|---|
| `RestaurantProfile` | `restaurant.name`, `restaurant.address`, `restaurant.tax_code`, `restaurant.phone`, `restaurant.vat_default_percent`, `restaurant.service_charge_default_percent` |
| `Reservation` | `reservation.pre_buffer_minutes`, `reservation.grace_period_minutes`, `reservation.min_advance_minutes` |
| `Kitchen` | `kitchen.late_threshold_minutes`, `kitchen.atc.enabled`, `kitchen.atc.k`, `kitchen.atc.top_n`, `kitchen.atc.estimator.min_samples`, `kitchen.atc.estimator.window_days`, `kitchen.atc.estimator.outlier_cap_minutes`, `kitchen.atc.estimator.refresh_minutes`, `kitchen.atc.near_due_minutes`, `kitchen.atc.quick_minutes`, `kitchen.atc.vip_area_weight_bonus` |
| `CustomerDisplay` | `customer_display.idle_media_url`, `payment.qr_ttl_seconds`, `customer_display.paid_splash_seconds`, `device.online_threshold_seconds` |
| `Printing` | `printer.copies_default`, `print.auto_close_after_payment` |
| `TableLock` | `table.lock_ttl_seconds` |
| `Pagination` | `pagination.max_page_size` |
| `Transfer` | `transfer.use_target_area_service_charge` |
| `EInvoice` | `einvoice.enabled`, `einvoice.minvoice_base_url`, `einvoice.username`, `einvoice.password`, `einvoice.ma_dvcs`, `einvoice.invoice_series`, `einvoice.payment_method_name`, `einvoice.publish_delay_minutes`, `einvoice.max_retry`, `einvoice.poll_interval_seconds`, `einvoice.taxlookup_quickmaster_url`, `einvoice.taxlookup_api_key` |
| `Scheduling` | `schedule.max_shifts_per_day`, `schedule.max_hours_per_week`, `schedule.max_consecutive_work_days`, `schedule.min_rest_hours_between_shifts`, `schedule.auto_generate_template_id`, `schedule.auto_generate_run_at`, `schedule.auto_publish_deadline`, `schedule.published_edit_lead_time_hours`, `schedule.swap_request_lead_time_hours`, `schedule.swap_escalation_lead_time_hours` |
| `Email` | `email.enabled`, `email.smtp_host`, `email.smtp_port`, `email.smtp_username`, `email.smtp_password`, `email.enable_ssl`, `email.from_address`, `email.from_name` |

---

## 8. Tech notes

- Backend: ASP.NET Core 10, EF Core + PostgreSQL (snake_case), MediatR CQRS.
- Frontend: NextERP — Next.js + React, existing WinXxx component pattern.
- `ConfigGroup` enum stored as text in PostgreSQL via EF `HasConversion<string>()`.
- `RoundingConfig` service cache (`IMemoryCache`) already invalidates on `UpdateRoundingConfig` handler — extend to `PATCH` handler.
- Password fields (`einvoice.password`, `email.smtp_password`) rendered as `<input type="password">` with toggle visibility.
