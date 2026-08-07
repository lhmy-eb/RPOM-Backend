# Print Frontend (Operations) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Move all Operations-FE printing onto the backend print queue, and give the cashier and the KDS a screen to pick which printer serves which print type.

**Architecture:** The FE stops rendering receipts itself. Every print button becomes a `POST /api/print/jobs` call; the Windows Print Service does the rendering and spooling. Two new configuration panels write `PrintConfig` rows through the existing `PUT /api/cashier/print-config`, populated from the printers the Print Service registered.

**Tech Stack:** React + TypeScript + Vite, axios via `src/services/api.ts`, Tailwind, `sonner` toasts through `src/services/notify.ts`.

**Repo:** `/Users/tuyetlangsa/CapstoneProject/Operations-Management-System-FE` (its own git repo, separate from `Rpom-backend`).

**Depends on:** plan 1 (`2026-08-06-print-backend-alignment.md`), fully landed — all endpoints below exist and are tested.

**Design spec:** `Rpom-backend/docs/superpowers/specs/2026-08-06-print-decisions-design.md`, especially §1.1, §2.2, §2.3, §2.7 and §3.

---

## Backend contract (already shipped — do not change)

| Method | Route | Permission | Body / Query |
|---|---|---|---|
| POST | `/api/print/jobs` | `print:trigger` | `{ printType, entityType, entityId }` |
| GET | `/api/cashier/printers` | `print:config_manage` | `?counterId=` |
| GET | `/api/kitchen/printers` | `print:config_manage` | `?kitchenStationId=` |
| PUT | `/api/cashier/print-config` | `print:config_manage` | `{ counterId?, kitchenStationId?, printType, printerName }` |

`printType` is one of `TAM_TINH`, `KET_THUC`, `BEP`, `KIEM_MON`. `entityType` for all cashier prints is `TICKET`, and `entityId` is the ticket id.

**`KET_THUC` closes the ticket as a side effect.** `EnqueuePrintJobEndpoint` runs `CloseTicket` first, then enqueues — so the FE must not call `closeTicket()` separately for that path.

Both printer-list endpoints return `{ printers: [{ printerName, ipAddress }] }`.

---

## File Structure

| File | Responsibility | Action |
|---|---|---|
| `src/services/printService.ts` | All four print API calls + their types | Create |
| `src/components/PrintConfigPanel/PrintConfigPanel.tsx` | Shared printer-picker panel, scope-agnostic | Create |
| `src/components/PrintConfigPanel/index.ts` | Barrel export | Create |
| `src/components/CashPaymentScreen/CashPaymentScreen.tsx` | Cashier print buttons | Modify |
| `src/components/QrPaymentScreen/QrPaymentScreen.tsx` | Cashier print buttons | Modify |
| `src/pages/KitchenPage/KitchenHeader.tsx` | Entry point to the KDS printer picker | Modify |
| `src/components/ProvisionalBillPrint/` | Browser-rendered provisional bill | Delete |
| `src/components/FoodCheckPrint/` | Browser-rendered item-check slip | Delete |
| `src/components/TicketPrint/printStyles.ts` | Print CSS for the two modals above | Delete |

One shared `PrintConfigPanel` serves both the cashier and the KDS: the two differ only in which scope they pass and which print types they offer, so a single component taking those as props avoids duplicating the whole picker. This is a UI component, not a use case — the CQRS "never share a Response record" rule applies to backend handlers and does not bear on it.

---

## Task 1: Print service module

**Files:**
- Create: `src/services/printService.ts`
- Modify: `src/services/index.ts` (if it re-exports services — check first)

- [ ] **Step 1: Write the service**

Follow the shape of `src/services/posTerminalService.ts` exactly: named `export interface` types, thin functions returning `Promise<BaseResponse<T>>`, no error handling inside (callers use `notify.apiError`).

Create `src/services/printService.ts`:

```typescript
import { api } from './api'
import type { BaseResponse } from './httpTypes'

/** Backend PrintType constants — mirror of Rpom.Domain.Operations.PrintType. */
export const PRINT_TYPE = {
  tamTinh: 'TAM_TINH',
  ketThuc: 'KET_THUC',
  bep: 'BEP',
  kiemMon: 'KIEM_MON',
} as const

export type PrintType = (typeof PRINT_TYPE)[keyof typeof PRINT_TYPE]

export interface EnqueuePrintJobRequest {
  printType: PrintType
  entityType: 'TICKET'
  entityId: number
}

export interface EnqueuePrintJobResponse {
  printJobId: number
  printerName: string
}

export interface PrinterItem {
  printerName: string
  ipAddress: string | null
}

export interface PrinterListResponse {
  printers: PrinterItem[]
}

export interface SavePrintConfigRequest {
  counterId?: number | null
  kitchenStationId?: number | null
  printType: PrintType
  printerName: string
}

export interface SavePrintConfigResponse {
  printConfigId: number
}

/**
 * Queue a print job. The Windows Print Service picks it up and prints it.
 *
 * NOTE: KET_THUC closes the ticket server-side before queueing — do not also
 * call closeTicket() for that path.
 */
export function enqueuePrintJob(
  data: EnqueuePrintJobRequest,
): Promise<BaseResponse<EnqueuePrintJobResponse>> {
  return api.post<EnqueuePrintJobResponse>('/api/print/jobs', data)
}

/** Printers the Print Service registered for a counter. */
export function listCounterPrinters(counterId: number): Promise<BaseResponse<PrinterListResponse>> {
  return api.get<PrinterListResponse>('/api/cashier/printers', { params: { counterId } })
}

/** Printers the Print Service registered for a kitchen station. */
export function listKitchenStationPrinters(
  kitchenStationId: number,
): Promise<BaseResponse<PrinterListResponse>> {
  return api.get<PrinterListResponse>('/api/kitchen/printers', { params: { kitchenStationId } })
}

/** Map one print type to one printer, for a counter or a kitchen station. */
export function savePrintConfig(
  data: SavePrintConfigRequest,
): Promise<BaseResponse<SavePrintConfigResponse>> {
  return api.put<SavePrintConfigResponse>('/api/cashier/print-config', data)
}
```

These shapes were read off the handlers: `SavePrintConfig.cs:15` returns `Response(int PrintConfigId)`;
`EnqueuePrintJob.cs:21` returns `Response(long PrintJobId, string PrinterName)`;
`GetCounterPrinters.cs:10` and `GetKitchenStationPrinters.cs` both return `Response(IReadOnlyList<PrinterItem> Printers)`
with `PrinterItem(string PrinterName, string? IpAddress)`. The API serialises them camelCase.

- [ ] **Step 2: Re-export from the barrel**

`src/services/index.ts` re-exports each service as a namespace. Add yours in the same style, next to `posTerminalService`:

```typescript
export * as printService from './printService'
```

- [ ] **Step 3: Build**

Run: `npm run build`
Expected: build succeeds. Never use `tsc --noEmit` to check this project — the build is the gate.

- [ ] **Step 4: Commit**

```bash
git add src/services/printService.ts src/services/index.ts
git commit -m "feat(print): print queue service module"
```

Commit as `tuyetlangsa <longheo242@gmail.com>` via `git -c user.name=... -c user.email=... commit`. No Co-Authored-By. No `--no-verify`.

---

## Task 2: Cashier print buttons call the queue

`CashPaymentScreen` and `QrPaymentScreen` each hold two booleans (`showFoodCheckPrint`, `showProvisionalPrint`) that open a browser-print modal. Both become direct API calls.

**Files:**
- Modify: `src/components/CashPaymentScreen/CashPaymentScreen.tsx` (state at ~120-122, handlers at ~590-591, modals at ~752-766)
- Modify: `src/components/QrPaymentScreen/QrPaymentScreen.tsx` (same pattern, modals at ~711-725)

- [ ] **Step 1: Replace the handlers in CashPaymentScreen**

Delete the two `useState` booleans and both modal elements. Delete the two modal imports. Add:

```typescript
const [printing, setPrinting] = useState<PrintType | null>(null)

const handlePrint = useCallback(
  async (printType: PrintType, successMessage: string) => {
    if (!ticketId || printing) return
    setPrinting(printType)
    const res = await enqueuePrintJob({ printType, entityType: 'TICKET', entityId: ticketId })
    setPrinting(null)
    if (!res.isSuccess) {
      notify.apiError(res)
      return
    }
    notify.success(successMessage)
  },
  [ticketId, printing],
)
```

Wire the action bar:

```typescript
onPrintCheck={() => handlePrint(PRINT_TYPE.kiemMon, 'Đã gửi phiếu kiểm món tới máy in')}
onPrintProvisional={() => handlePrint(PRINT_TYPE.tamTinh, 'Đã gửi phiếu tạm tính tới máy in')}
```

Imports to add:

```typescript
import { enqueuePrintJob, PRINT_TYPE, type PrintType } from '@/services/printService'
import { notify } from '@/services/notify'
```

Check the real prop name for the ticket id in this component (`ticketId` per its props at line ~70) and the existing import style for `notify` — it may already be imported.

- [ ] **Step 2: Apply the same change to QrPaymentScreen**

Identical treatment. Read the file first — its state and prop names may differ slightly from `CashPaymentScreen`. Do not copy blindly.

- [ ] **Step 3: Verify the buttons still render and are disabled while in flight**

`PaymentActionBar` takes `onPrintCheck` / `onPrintProvisional` callbacks (`PaymentActionBar.tsx:27-28`). If it exposes a `disabled` or `busy` prop, pass `printing !== null`. If it does not, leave the guard inside `handlePrint` as the only protection and note it — do not add a prop to `PaymentActionBar` unless it already supports one.

- [ ] **Step 4: Build**

Run: `npm run build`
Expected: succeeds, and no unused-import errors from the removed modals.

- [ ] **Step 5: Commit**

```bash
git add src/components/CashPaymentScreen/CashPaymentScreen.tsx \
        src/components/QrPaymentScreen/QrPaymentScreen.tsx
git commit -m "feat(print): cashier print buttons enqueue jobs instead of browser print"
```

---

## Task 3: Delete the browser-print components

Only after Task 2 — these are still referenced until then.

**Files:**
- Delete: `src/components/ProvisionalBillPrint/` (2 files)
- Delete: `src/components/FoodCheckPrint/` (2 files)
- Delete: `src/components/TicketPrint/printStyles.ts`

- [ ] **Step 1: Confirm nothing references them**

```bash
grep -rn "ProvisionalBillPrint\|FoodCheckPrint\|printStyles\|PRINT_ROOT_CLASS\|ensureTicketPrintStyles" src/
```

Expected: no hits. If anything remains, fix that reference first — do not delete a file that is still imported.

- [ ] **Step 2: Delete**

```bash
git rm -r src/components/ProvisionalBillPrint src/components/FoodCheckPrint
git rm src/components/TicketPrint/printStyles.ts
```

If `src/components/TicketPrint/` is then empty, remove the directory too.

- [ ] **Step 3: Build**

Run: `npm run build`
Expected: succeeds.

- [ ] **Step 4: Commit**

```bash
git commit -m "refactor(print): remove browser-rendered receipt components"
```

---

## Task 4: Shared printer-configuration panel

One panel, two scopes. It lists the printers registered for its scope and lets the user assign one per print type.

**Files:**
- Create: `src/components/PrintConfigPanel/PrintConfigPanel.tsx`
- Create: `src/components/PrintConfigPanel/index.ts`

- [ ] **Step 1: Write the component**

Match the visual conventions of the existing modals — read `src/components/FoodCheckPrint/FoodCheckPrintModal.tsx` in git history (`git show HEAD~1:src/components/FoodCheckPrint/FoodCheckPrintModal.tsx`) for the overlay/panel/footer structure and the Tailwind palette this app uses.

```tsx
import { useCallback, useEffect, useState } from 'react'
import {
  listCounterPrinters,
  listKitchenStationPrinters,
  savePrintConfig,
  type PrinterItem,
  type PrintType,
} from '@/services/printService'
import { notify } from '@/services/notify'

interface PrintConfigPanelProps {
  open: boolean
  onClose: () => void
  /** Exactly one of these must be set. */
  counterId?: number | null
  kitchenStationId?: number | null
  /** Print types this scope configures, in display order. */
  printTypes: { value: PrintType; label: string }[]
  title: string
}

export function PrintConfigPanel({
  open,
  onClose,
  counterId,
  kitchenStationId,
  printTypes,
  title,
}: PrintConfigPanelProps) {
  const [printers, setPrinters] = useState<PrinterItem[]>([])
  const [selection, setSelection] = useState<Record<string, string>>({})
  const [loading, setLoading] = useState(false)
  const [saving, setSaving] = useState<PrintType | null>(null)

  const loadPrinters = useCallback(async () => {
    setLoading(true)
    const res = kitchenStationId
      ? await listKitchenStationPrinters(kitchenStationId)
      : await listCounterPrinters(counterId as number)
    setLoading(false)
    if (!res.isSuccess) {
      notify.apiError(res)
      return
    }
    setPrinters(res.data?.printers ?? [])
  }, [counterId, kitchenStationId])

  useEffect(() => {
    if (open) void loadPrinters()
  }, [open, loadPrinters])

  const handleSave = useCallback(
    async (printType: PrintType) => {
      const printerName = selection[printType]
      if (!printerName || saving) return
      setSaving(printType)
      const res = await savePrintConfig({
        counterId: kitchenStationId ? null : counterId,
        kitchenStationId: kitchenStationId ?? null,
        printType,
        printerName,
      })
      setSaving(null)
      if (!res.isSuccess) {
        notify.apiError(res)
        return
      }
      notify.success('Đã lưu cấu hình máy in')
    },
    [selection, saving, counterId, kitchenStationId],
  )

  if (!open) return null

  return (
    <div
      className="fixed inset-0 z-100 flex items-center justify-center bg-[#071e27]/55 p-4 backdrop-blur-[2px]"
      role="dialog"
      aria-modal="true"
      aria-labelledby="print-config-title"
    >
      <div className="flex w-full max-w-lg flex-col overflow-hidden rounded-2xl bg-white shadow-2xl">
        <div className="flex items-center justify-between border-b border-[#c6c5d4] px-4 py-3">
          <h2 id="print-config-title" className="text-base font-extrabold text-[#142588]">
            {title}
          </h2>
          <button
            type="button"
            onClick={onClose}
            className="rounded-lg p-1.5 text-[#454652] hover:bg-[#f3faff]"
            aria-label="Đóng"
          >
            <span className="material-symbols-outlined text-[22px] leading-none">close</span>
          </button>
        </div>

        <div className="max-h-[60vh] space-y-4 overflow-y-auto bg-[#f8f9fb] p-4">
          {loading && <p className="text-sm text-[#767683]">Đang tải danh sách máy in…</p>}

          {!loading && printers.length === 0 && (
            <p className="rounded-lg border border-dashed border-[#c6c5d4] bg-white p-4 text-sm text-[#767683]">
              Chưa có máy in nào được đăng ký. Hãy kiểm tra Print Service đã chạy trên máy này chưa.
            </p>
          )}

          {!loading &&
            printers.length > 0 &&
            printTypes.map((pt) => (
              <div key={pt.value} className="rounded-lg border border-[#c6c5d4] bg-white p-3">
                <label className="mb-2 block text-sm font-bold text-[#142588]">{pt.label}</label>
                <div className="flex gap-2">
                  <select
                    className="min-w-0 flex-1 rounded-lg border border-[#c6c5d4] px-3 py-2 text-sm"
                    value={selection[pt.value] ?? ''}
                    onChange={(e) =>
                      setSelection((prev) => ({ ...prev, [pt.value]: e.target.value }))
                    }
                  >
                    <option value="">— Chọn máy in —</option>
                    {printers.map((p) => (
                      <option key={p.printerName} value={p.printerName}>
                        {p.printerName}
                      </option>
                    ))}
                  </select>
                  <button
                    type="button"
                    onClick={() => void handleSave(pt.value)}
                    disabled={!selection[pt.value] || saving === pt.value}
                    className="rounded-lg bg-[#3db8b0] px-4 py-2 text-sm font-bold text-white hover:bg-[#35a59e] disabled:opacity-50"
                  >
                    {saving === pt.value ? '…' : 'Lưu'}
                  </button>
                </div>
              </div>
            ))}
        </div>

        <div className="border-t border-[#c6c5d4] bg-[#f3faff] p-3">
          <button
            type="button"
            onClick={onClose}
            className="w-full rounded-xl border border-[#c6c5d4] py-3 text-sm font-bold text-[#454652] hover:bg-white"
          >
            Đóng
          </button>
        </div>
      </div>
    </div>
  )
}
```

- [ ] **Step 2: Barrel export**

`src/components/PrintConfigPanel/index.ts`:

```typescript
export { PrintConfigPanel } from './PrintConfigPanel'
```

- [ ] **Step 3: Build**

Run: `npm run build`
Expected: succeeds.

- [ ] **Step 4: Commit**

```bash
git add src/components/PrintConfigPanel/
git commit -m "feat(print): shared printer configuration panel"
```

**Known limitation to state in the commit body, not to fix here:** the panel cannot show which printer is *currently* assigned, because no backend endpoint reads `PrintConfig` back. The selects start empty every time. Adding a `GET /api/cashier/print-config` would fix it and belongs in a follow-up.

---

## Task 5: Mount the panel for the cashier

**Files:**
- Modify: `src/components/CashPaymentScreen/CashPaymentScreen.tsx`

- [ ] **Step 1: Find the counter id**

The cashier's counter is in `localStorage` under `STORAGE_KEYS.SELECTED_COUNTER` (`src/constants/storage.ts:5`, value `oms_selected_counter`). Read how existing code retrieves it — grep for `SELECTED_COUNTER` — and reuse that path rather than reading `localStorage` inline if a helper exists.

- [ ] **Step 2: Add the panel and its trigger**

```tsx
const [showPrintConfig, setShowPrintConfig] = useState(false)
```

Render it alongside the other overlays:

```tsx
<PrintConfigPanel
  open={showPrintConfig}
  onClose={() => setShowPrintConfig(false)}
  counterId={counterId}
  title="Cấu hình máy in quầy"
  printTypes={[
    { value: PRINT_TYPE.kiemMon, label: 'Phiếu kiểm món' },
    { value: PRINT_TYPE.tamTinh, label: 'Phiếu tạm tính' },
    { value: PRINT_TYPE.ketThuc, label: 'Hoá đơn kết thúc' },
  ]}
/>
```

For the trigger, add a small settings button in the existing header/toolbar area of the payment screen — read the file and place it where it fits the current layout. Do not restructure the layout to make room.

- [ ] **Step 3: Build and commit**

Run: `npm run build`

```bash
git add src/components/CashPaymentScreen/CashPaymentScreen.tsx
git commit -m "feat(print): cashier printer configuration entry point"
```

---

## Task 6: Mount the panel for the KDS

**Files:**
- Modify: `src/pages/KitchenPage/KitchenHeader.tsx`

- [ ] **Step 1: Read the station from context**

`readKitchenStationContext()` in `src/utils/kitchenStationContext.ts` returns `{ stationId, stationName, stationCode, kind } | null`, populated at login by `authStore.ts`. `KitchenPage.tsx:107` already calls it — follow that pattern.

- [ ] **Step 2: Add the panel**

The KDS configures only `BEP`:

```tsx
<PrintConfigPanel
  open={showPrintConfig}
  onClose={() => setShowPrintConfig(false)}
  kitchenStationId={station?.stationId ?? null}
  title={`Cấu hình máy in bếp${station ? ` — ${station.stationName}` : ''}`}
  printTypes={[{ value: PRINT_TYPE.bep, label: 'Phiếu bếp' }]}
/>
```

Guard the trigger: if `station` is null, do not render the button — there is no scope to configure.

Add the trigger button into the existing header actions. Read `KitchenHeader.tsx` first and match its button style exactly.

- [ ] **Step 3: Build and commit**

Run: `npm run build`

```bash
git add src/pages/KitchenPage/KitchenHeader.tsx
git commit -m "feat(print): KDS printer configuration entry point"
```

---

## Task 7: Verify against the running stack

No unit tests exist for these components and this plan does not add a test framework for them. Verification is manual against the real API.

- [ ] **Step 1: Start the backend**

```bash
cd /Users/tuyetlangsa/CapstoneProject/Rpom-backend
dotnet run --project src/Rpom.Api
```

- [ ] **Step 2: Seed a printer so the picker has content**

No Print Service exists yet (that is plan 3), so no printer is registered. Register one by hand as the print-service account:

```bash
TOKEN=$(curl -s -X POST http://localhost:5080/api/auth/login \
  -H 'Content-Type: application/json' \
  -d '{"username":"print-service","password":"ChangeMe_PrintSvc_2026"}' \
  | python3 -c "import sys,json;d=json.load(sys.stdin);print(d.get('data',{}).get('accessToken',''))")

curl -s -X POST http://localhost:5080/api/print/printers/register \
  -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' \
  -d '{"counterId":1,"kitchenStationId":null,"printers":[{"printerName":"EPSON_TEST","ipAddress":"192.168.1.50"}]}'
```

Confirm HTTP 200. Adjust `counterId` to one that exists in your seeded data.

- [ ] **Step 3: Run the FE and check each path**

```bash
cd /Users/tuyetlangsa/CapstoneProject/Operations-Management-System-FE
npm run dev
```

Confirm, and record the result of each:

- Open the cashier printer config → `EPSON_TEST` appears in all three dropdowns.
- Assign it to "Phiếu tạm tính" → success toast; verify the row exists:
  `docker exec rpom-postgres psql -U postgres -d rpom -c "SELECT counter_id, print_type, printer_name FROM print_configs;"`
- Press "In tạm tính" on a ticket → success toast; verify a job was queued:
  `docker exec rpom-postgres psql -U postgres -d rpom -c "SELECT id, print_type, printer_name, status FROM print_jobs ORDER BY id DESC LIMIT 3;"`
- Press "In kiểm món" **without** having configured `KIEM_MON` → the error toast must say a printer is not configured (`PrintJob.ConfigMissing`), not a generic failure.
- Open the KDS printer config → it queries `/api/kitchen/printers` for the logged-in station and shows an empty-state message, since only a counter printer was registered above.

- [ ] **Step 4: Record the outcome**

If any path misbehaves, fix it and re-verify before finishing. Report exactly what you observed — do not claim a path works without having exercised it.

---

## Task 8: Update documentation

Per `Rpom-backend/CLAUDE.md` §21.1, docs are part of "done".

**Files:**
- Modify: `/Users/tuyetlangsa/CapstoneProject/docs/07-features/12-printing-devices.md`
- Modify: `/Users/tuyetlangsa/CapstoneProject/docs/01-requirements/Features_and_Screens.md`

`/Users/tuyetlangsa/CapstoneProject/docs` is a **separate git repo** — commit there separately, staging only these two files.

- [ ] **Step 1: Record the FE behaviour**

In `12-printing-devices.md`, add a section describing the Operations-FE side: which buttons enqueue which print type, that browser printing was removed, and where each configuration panel lives. Note the known limitation from Task 4 (the panel cannot show the current assignment).

- [ ] **Step 2: Update the feature inventory**

In `Features_and_Screens.md`:
- FE-18 was left "Partial" because the picker screens did not exist. They do now — restate it and reassess the status.
- FE-47 / FE-54 — confirm the wording still matches (both now go through the queue).
- `KIEM_MON` still has no FE row. Either add one with a new FE code, or leave it and say explicitly in the doc that the item-check slip is implemented but unlisted. Ask the dev which they want rather than inventing a code.

- [ ] **Step 3: Commit**

```bash
cd /Users/tuyetlangsa/CapstoneProject/docs
git add 07-features/12-printing-devices.md 01-requirements/Features_and_Screens.md
git commit -m "docs: record the Operations FE print queue integration"
```

---

## Done criteria

- [ ] `npm run build` succeeds. (`npm ci` first if dependencies changed — never `tsc --noEmit`.)
- [ ] `grep -rn "window.print\|printStyles\|FoodCheckPrint\|ProvisionalBillPrint" src/` returns nothing.
- [ ] Pressing "In kiểm món" / "In tạm tính" inserts a `print_jobs` row with the right `print_type` and the configured `printer_name`.
- [ ] Printing an unconfigured type surfaces the backend's `ConfigMissing` message, not a generic error.
- [ ] The cashier panel writes `print_configs` rows scoped to the counter; the KDS panel writes them scoped to the kitchen station.
- [ ] Neither panel is reachable without a resolved scope.
- [ ] The two docs are updated and committed in the docs repo.
