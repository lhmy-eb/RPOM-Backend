# RPOM Print Service — Design Spec

**Date**: 2026-06-30  
**Status**: Draft  
**Author**: tuyetlangsa  

---

## 1. Overview

Build a **Windows Service** (`Rpom.PrintService`) that runs on each station/register/kitchen machine. It polls the API for pending print jobs, fetches data, binds to DevExpress XtraReports templates (`.repx`), and prints via Windows spooler to ESC/POS thermal printers (80mm).

The system supports **3 print types**:

| PrintType | Trigger | Data source |
|---|---|---|
| `BEP` | Auto on `SendOrder` | Per OrderItem (regular) or per OrderItemDetail (set-menu component) |
| `TAM_TINH` | Cashier clicks "Print preview" | Ticket + TicketItemSum |
| `KET_THUC` | Configurable: auto after full payment, or cashier clicks "Print final" | Ticket + TicketItemSum + Payments |

---

## 2. Architecture Overview

```
┌──────────────────────────────────────────────────────────┐
│                    RPOM.Api (ASP.NET Core)               │
│                                                          │
│  ┌─────────────────┐  ┌──────────────────────────────┐  │
│  │ Business handlers│  │ Print infrastructure         │  │
│  │                  │  │                              │  │
│  │ SendOrder ──────┼──┤ → PrintJob (BEP)             │  │
│  │ CloseTicket ────┼──┤ → PrintJob (KET_THUC, auto)  │  │
│  │                  │  │                              │  │
│  │ Endpoints:       │  │ Tables:                      │  │
│  │ POST /print/jobs │  │ ├─ PrintJob                  │  │
│  │ .../print-preview│  │ ├─ PrintConfig               │  │
│  │ .../print-final  │  │ ├─ PrintTemplate             │  │
│  │                  │  │ └─ Printer (existing)        │  │
│  └─────────────────┘  └──────────────┬───────────────┘  │
│                                      │ HTTP              │
└──────────────────────────────────────┼───────────────────┘
                                       │
              ┌────────────────────────┼────────────────────────┐
              │                        │                        │
    ┌─────────▼──────┐      ┌─────────▼──────┐      ┌─────────▼──────┐
    │ Print Service  │      │ Print Service  │      │ Print Service  │
    │ Quầy 1         │      │ Quầy 2         │      │ Bếp BÁNH       │
    │                │      │                │      │                │
    │ Poll jobs      │      │ Poll jobs      │      │ Poll jobs      │
    │ Sync templates │      │ Sync templates │      │ Sync templates │
    │ XtraReports    │      │ XtraReports    │      │ XtraReports    │
    │   render .repx │      │   render .repx │      │   render .repx │
    │ → spooler      │      │ → spooler      │      │ → spooler      │
    └───────┬────────┘      └───────┬────────┘      └───────┬────────┘
            │                       │                       │
            ▼                       ▼                       ▼
    ┌──────────────┐       ┌──────────────┐       ┌──────────────┐
    │ EPSON_A      │       │ EPSON_B      │       │ EPSON_C      │
    │ EPSON_A2     │       │              │       │              │
    └──────────────┘       └──────────────┘       └──────────────┘
```

**Key principles**:
- 1 Print Service manages **multiple printers** for its scope (Counter or KitchenStation)
- Each PrintJob carries `PrinterName` — the Service routes to the correct printer
- Print Service is a standalone `.exe`, installed as Windows Service, not part of the API project
- All communication via HTTP — Service polls API, no direct DB access

---

## 3. Print Service — Internal Design

### 3.1 Project setup

- **Project**: `src/Rpom.PrintService/`
- **Template**: .NET Worker Service (`Microsoft.Extensions.Hosting.WindowsServices`)
- **Dependencies**:
  - `DevExpress.Reporting` (XtraReports, for `.repx` rendering)
  - `Microsoft.Extensions.Http` (typed `HttpClient` for API calls)
- **Installed as**: `sc create "RpomPrintService" binPath= "..."`

### 3.2 Configuration (`appsettings.json`)

```json
{
  "ApiBaseUrl": "https://api.nhahang.com",
  "ApiKey": "xxx",
  "Scope": {
    "CounterId": 1,            // XOR với KitchenStationId
    "KitchenStationId": null   // null = cashier scope; set = kitchen scope
  },
  "PollIntervalSeconds": 2,
  "BatchSize": 5,
  "TemplateCacheDir": "C:\\ProgramData\\Rpom\\Templates"
}
```

### 3.3 Startup flow

```
1. Read config → determine scope (CounterId XOR KitchenStationId)
2. Scan Windows installed printers → POST /api/print/printers/register
3. Full sync templates → GET /api/print/templates?updatedSince=0
4. Start poll loop (BackgroundService)
```

### 3.4 Poll loop

```
while (!stopping) {
    // 1. Pull pending jobs
    jobs = GET /api/print/jobs?counterId=1&status=PENDING&take=batchSize
    // (or kitchenStationId=2 for kitchen scope)

    // 2. Sync templates (same cycle)
    templates = GET /api/print/templates?updatedSince=lastSyncTimestamp

    // 3. Process each job
    foreach (job in jobs) {
        try {
            template = cache.Get(job.PrintType)                    // ".repx" from disk
            data = GET /api/print/data?type={job.PrintType}        // JSON payload
                       &entityType={job.EntityType}
                       &entityId={job.EntityId}

            report = new XtraReport()
            report.LoadLayout(template)
            report.DataSource = JsonToDataSet(data)
            report.PrinterName = job.PrinterName
            report.Print()                                         // → Windows spooler

            POST /api/print/jobs/{job.Id}/status { Status = "PRINTED" }
        } catch {
            POST /api/print/jobs/{job.Id}/status { Status = "FAILED", ErrorMessage = ex.Message }
        }
    }

    sleep(PollIntervalSeconds)
}
```

### 3.5 Printer auto-registration

```csharp
// Scan at startup
var printers = PrinterSettings.InstalledPrinters
    .Cast<string>()
    .Select(name => new {
        PrinterName = name,
        Scope = config.Scope  // CounterId or KitchenStationId
    })
    .ToList();

// POST to API
await httpClient.PostAsJsonAsync("/api/print/printers/register", printers);
```

API handler upserts: if printer name exists → update, else → insert. Marks printers not in the list as `IsActive = false` for this scope.

---

## 4. Data Model

### 4.1 New entity: `PrintJob`

```csharp
public class PrintJob : Entity
{
    public long Id { get; set; }

    /// <summary>TAM_TINH | KET_THUC | BEP</summary>
    public string PrintType { get; set; } = null!;

    /// <summary>TICKET | ORDER_ITEM | ORDER_ITEM_DETAIL</summary>
    public string EntityType { get; set; } = null!;

    public long EntityId { get; set; }

    /// <summary>Windows printer name — resolved from PrintConfig at creation time</summary>
    public string PrinterName { get; set; } = null!;

    /// <summary>Scope: which counter this job belongs to (XOR with KitchenStationId)</summary>
    public int? CounterId { get; set; }

    /// <summary>Scope: which kitchen station this job belongs to (XOR with CounterId)</summary>
    public int? KitchenStationId { get; set; }

    /// <summary>PENDING | PRINTED | FAILED</summary>
    public string Status { get; set; } = "PENDING";

    public string? ErrorMessage { get; set; }

    /// <summary>Poll cursor for Print Service</summary>
    public DateTime CreatedAt { get; set; }

    public DateTime? PrintedAt { get; set; }

    public virtual Counter? Counter { get; set; }
    public virtual KitchenStation? KitchenStation { get; set; }
}
```

**Indexes**: `(Status, CounterId, CreatedAt)`, `(Status, KitchenStationId, CreatedAt)`

### 4.2 New entity: `PrintConfig`

```csharp
public class PrintConfig : Entity
{
    public int Id { get; set; }

    /// <summary>XOR: cashier scope</summary>
    public int? CounterId { get; set; }

    /// <summary>XOR: kitchen scope</summary>
    public int? KitchenStationId { get; set; }

    /// <summary>TAM_TINH | KET_THUC | BEP</summary>
    public string PrintType { get; set; } = null!;

    /// <summary>Windows printer name selected by staff</summary>
    public string PrinterName { get; set; } = null!;

    public DateTime UpdatedAt { get; set; }
}
```

**Constraint**: unique `(CounterId, PrintType)` and `(KitchenStationId, PrintType)`.

### 4.3 New entity: `PrintTemplate`

```csharp
public class PrintTemplate : Entity
{
    public int Id { get; set; }

    /// <summary>TAM_TINH | KET_THUC | BEP</summary>
    public string PrintType { get; set; } = null!;

    public string Name { get; set; } = null!;

    /// <summary>DevExpress .repx file content</summary>
    public byte[] FileContent { get; set; } = null!;

    /// <summary>Monotonic version — Print Service uses for incremental sync</summary>
    public int Version { get; set; }

    public DateTime UpdatedAt { get; set; }
}
```

### 4.4 Existing entity: `Printer` (modified)

`Printer` entity already exists at `src/Rpom.Domain/Operations/Printer.cs`. Print Service auto-registration upserts into this table. No schema changes needed — existing fields (`Code`, `Name`, `Type`, `KitchenStationId`, `CounterId`, `PrinterName`, `PrintCopy`, `IsActive`) cover all needs.

---

## 5. API Endpoints

### 5.1 Internal endpoints (for Print Service)

| Method | Route | Auth | Purpose |
|---|---|---|---|
| `GET` | `/api/print/jobs` | ApiKey header | Poll pending jobs |
| `POST` | `/api/print/jobs/{id}/status` | ApiKey header | Update job status |
| `GET` | `/api/print/templates` | ApiKey header | Incremental template sync |
| `GET` | `/api/print/data` | ApiKey header | Get data payload for binding |
| `POST` | `/api/print/printers/register` | ApiKey header | Register scanned printers |

#### `GET /api/print/jobs`

Query params:
- `status` = `PENDING` (default)
- `counterId` (optional, for cashier scope)
- `kitchenStationId` (optional, for kitchen scope)
- `take` = batch size (default 20)

Returns list of pending PrintJobs for scope. Filtered by `PrinterName IN (printers of this scope)`.

#### `GET /api/print/data`

Query params:
- `type` = `TAM_TINH` | `KET_THUC` | `BEP`
- `entityType` = `TICKET` | `ORDER_ITEM` | `ORDER_ITEM_DETAIL`
- `entityId` = the entity ID

Returns JSON payload structured per print type (see §6).

#### `POST /api/print/printers/register`

Body:
```json
{
  "counterId": 1,
  "kitchenStationId": null,
  "printers": [
    { "printerName": "EPSON_TM_Bill", "ipAddress": "192.168.1.50" },
    { "printerName": "EPSON_TM_TamTinh", "ipAddress": null }
  ]
}
```

Handler: upsert into `Printers` table. Set `IsActive = false` for printers of this scope not in the list.

### 5.2 Cashier endpoint

| Method | Route | Purpose |
|---|---|---|
| `POST` | `/api/print/jobs` | Create print job (generic) |
| `GET` | `/api/cashier/printers` | List available printers for config UI |
| `PUT` | `/api/cashier/print-config` | Save PrintConfig mapping |

#### `POST /api/print/jobs`

```json
{
  "printType": "TAM_TINH",
  "entityType": "TICKET",
  "entityId": 123
}
```

Handler:
1. Resolve `CounterId` from current cash drawer session (for cashier calls) or accept `KitchenStationId` (for internal BEP calls)
2. Lookup `PrintConfig` by `(CounterId/KitchenStationId, PrintType)` → get `PrinterName`
3. If config not found → return error "Chưa cấu hình máy in cho loại in này"
4. **KET_THUC only**: close the ticket (set status CLOSED, persist TicketInvoice, etc.) before creating PrintJob
5. Insert `PrintJob`

For `BEP` type, called internally from `SendOrder.Handler` (not by cashier). `KitchenStationId` is set from the order item routing.
For `TAM_TINH` type, called by cashier. Only creates PrintJob, no side effects.

### 5.3 ERP endpoint

| Method | Route | Purpose |
|---|---|---|
| `POST` | `/api/erp/print-templates` | Upload .repx template |
| `GET` | `/api/erp/print-templates` | List templates |
| `PUT` | `/api/erp/print-templates/{id}` | Update template |
| `DELETE` | `/api/erp/print-templates/{id}` | Delete template |

---

## 6. Data Flow — Per Print Type

### 6.1 `BEP` — Kitchen order printing

**Trigger**: `SendOrder.Handler` → after creating OrderItems

**Routing logic**:
```
foreach OrderItem in sent items:
    if OrderItem.KitchenStationId != NULL (regular item):
        → PrintJob {
            PrintType: "BEP",
            EntityType: "ORDER_ITEM",
            EntityId: orderItem.Id,
            KitchenStationId: orderItem.KitchenStationId,
            PrinterName: lookup PrintConfig(KitchenStationId, "BEP")
        }

    if OrderItem.KitchenStationId == NULL (set menu container):
        foreach OrderItemDetail in orderItem.Details:
            kitchenStationId = Item.KitchenStationId (via detail.ItemId)
            if kitchenStationId != NULL:
                → PrintJob {
                    PrintType: "BEP",
                    EntityType: "ORDER_ITEM_DETAIL",
                    EntityId: orderItemDetail.Id,
                    KitchenStationId: kitchenStationId,
                    PrinterName: lookup PrintConfig(kitchenStationId, "BEP")
                }
            // Skip if kitchenStationId == NULL (e.g. non-kitchen modifier)
```

**Data API response** (`GET /api/print/data?type=BEP&entityType=ORDER_ITEM&entityId=...`):

```json
{
  "shop": { "name": "Nhà Hàng ABC", "address": "123 Nguyễn Huệ, Q.1", "phone": "0901234567" },
  "order": {
    "orderNumber": 1,
    "sentAt": "2026-06-30T10:30:00",
    "ticketCode": "T-2026-001",
    "tableCode": "B01",
    "areaName": "Tầng 1"
  },
  "item": {
    "setMenuName": null,
    "itemName": "Phở bò tái",
    "quantity": 1,
    "uomCode": "Tô",
    "notes": null
  }
}
```

**Data API response** (`GET /api/print/data?type=BEP&entityType=ORDER_ITEM_DETAIL&entityId=...`):

```json
{
  "shop": { "name": "Nhà Hàng ABC", "address": "123 Nguyễn Huệ, Q.1", "phone": "0901234567" },
  "order": {
    "orderNumber": 1,
    "sentAt": "2026-06-30T10:30:00",
    "ticketCode": "T-2026-001",
    "tableCode": "B01",
    "areaName": "Tầng 1"
  },
  "item": {
    "setMenuName": "Combo Bò Né",
    "itemName": "Bò né",
    "quantity": 1,
    "uomCode": null,
    "notes": "1 phần không trứng"
  }
}
```

### 6.2 `TAM_TINH` — Provisional bill

**Trigger**: Cashier clicks "In tạm tính" → `POST /api/print/jobs`

**Data API response** (`GET /api/print/data?type=TAM_TINH&entityType=TICKET&entityId=...`):

```json
{
  "shop": { "name": "Nhà Hàng ABC", "address": "123 Nguyễn Huệ, Q.1", "phone": "0901234567" },
  "label": "TẠM TÍNH",
  "ticket": {
    "code": "T-2026-001",
    "tableCode": "B01",
    "areaName": "Tầng 1",
    "guestCount": 4,
    "openedAt": "2026-06-30T10:30:00",
    "waiterName": "Nguyễn Văn A",
    "subtotal": 500000,
    "discountAmount": 50000,
    "serviceChargeAmount": 25000,
    "vatAmount": 47500,
    "totalAmount": 522500
  },
  "items": [
    {
      "itemName": "Cà phê sữa đá",
      "quantity": 2,
      "uomCode": "Ly",
      "unitPrice": 45000,
      "totalAmount": 90000
    }
  ]
}
```

**Data source**: `TicketItemSum` (pre-aggregated) + `Ticket` header + `Shop` config.

### 6.3 `KET_THUC` — Final bill

**Trigger A** (auto): `CloseTicket.Handler` → after close + full payment, if config `auto_close_after_payment` is on  
**Trigger B** (manual): Cashier clicks "In kết thúc" → `POST /api/print/jobs` → close ticket + create print job

**Data API response** (`GET /api/print/data?type=KET_THUC&entityType=TICKET&entityId=...`):

```json
{
  "shop": { "name": "Nhà Hàng ABC", "address": "123 Nguyễn Huệ, Q.1", "phone": "0901234567",
            "taxCode": "0312345678" },
  "label": "HÓA ĐƠN THANH TOÁN",
  "ticket": {
    "code": "T-2026-001",
    "tableCode": "B01",
    "areaName": "Tầng 1",
    "guestCount": 4,
    "subtotal": 500000,
    "discountAmount": 50000,
    "serviceChargeAmount": 25000,
    "vatAmount": 47500,
    "totalAmount": 522500,
    "roundingAdjustment": -500,
    "paidAmount": 530000,
    "changeAmount": 7500
  },
  "items": [
    {
      "itemName": "Cà phê sữa đá",
      "quantity": 2,
      "uomCode": "Ly",
      "unitPrice": 45000,
      "totalAmount": 90000
    }
  ],
  "payments": [
    { "methodName": "Tiền mặt", "amount": 530000 }
  ]
}
```

**Data source**: `TicketInvoice` (archival) + `TicketPaymentDetail` + `Shop` config.

---

## 7. Template Management

### 7.1 Template lifecycle

```
ERP: Upload .repx → PrintTemplate table (version++)
                    ↓
Print Service: Poll GET /api/print/templates?updatedSince=lastSync
              → download new/updated templates
              → save to TemplateCacheDir/{PrintType}.repx
              → use for subsequent prints
```

### 7.2 Template file naming

- `BEP.repx` — kitchen order slip
- `TAM_TINH.repx` — provisional bill
- `KET_THUC.repx` — final bill

### 7.3 Data binding

`.repx` template expects a DataSet with the same structure as the JSON returned by `/api/print/data`. Print Service deserializes JSON → `DataSet` → assigns to `XtraReport.DataSource`.

---

## 8. PrintConfig — Cashier UI Flow

1. **First time**: Cashier opens config screen → calls `GET /api/cashier/printers` → sees list of printers registered by Print Service for this counter
2. Cashier selects printer for each print type (TAM_TINH, KET_THUC) → `PUT /api/cashier/print-config`
3. **Subsequent in**: Nút in dùng cấu hình đã lưu, không hỏi lại
4. **No config**: If cashier tries to print without config → API returns error "Chưa cấu hình máy in"

---

## 9. Error Handling

| Scenario | Behavior |
|---|---|
| Print Service cannot reach API | Log warning, retry next poll cycle |
| Printer offline / out of paper | PrintJob → FAILED with error message. Cashier sees status on UI, clicks "In lại" → new PrintJob |
| PrintConfig not found | API returns error → FE shows "Vui lòng cấu hình máy in trước" |
| Template not found locally | Print Service re-syncs from API, retries |
| `SendOrder` fails after creating PrintJobs | PrintJobs remain PENDING but will FAIL when entity doesn't exist. Cleanup: Print Service sets FAILED when data API returns 404 |

---

## 10. Implementation Sequence

| Phase | Scope |
|---|---|
| **Phase 1** | Data model: PrintJob, PrintConfig, PrintTemplate entities + migrations |
| **Phase 2** | API endpoints: internal (jobs, data, templates, printers/register) + cashier (print/jobs, printers, print-config) + ERP (template CRUD) |
| **Phase 3** | PrintJob creation: SendOrder trigger (BEP), CloseTicket auto trigger, print/jobs endpoint |
| **Phase 4** | Print Service project: worker skeleton, printer scan + register, poll loop, template sync |
| **Phase 5** | Print engine: XtraReports integration, data binding, spooler printing |
| **Phase 6** | ERP template upload + cashier PrintConfig UI endpoints |
| **Phase 7** | Integration testing: end-to-end print flow for all 3 types |

---

## 11. Open Questions

- [ ] DevExpress license: trial vs production license for XtraReports in Print Service
- [ ] `auto_close_after_payment` config: new `ConfigCodes` entry? Or part of `PrintConfig`?
- [ ] Print Service authentication: ApiKey vs JWT with machine identity?
- [ ] Shop info (name, address, tax code): new config table or existing `Configuration` rows?
