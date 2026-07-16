# RPOM — Pricing Engine Explained (Rounding, Price, VAT, Discount, Service Charge)

> Tài liệu giải thích chi tiết cách hệ thống Rpom-backend tính tiền: làm tròn, giá, VAT, giảm giá, phí phục vụ — kèm mọi case. Mọi điểm đều trỏ tới `file:line` trong source.
>
> Nguồn: `src/Rpom.Application/Abstraction/Pricing/*`, `src/Rpom.Infrastructure/Pricing/*`, spec `docs/superpowers/specs/2026-06-06-pricing-billing-spec.md` + `2026-06-14-discount-percent-engine-design.md`.

---

## PHẦN A — Làm tròn: ý nghĩa & mục đích

### A.0 Nguyên tắc nền: "round muộn, giữ precision ở khâu trung gian"

Toàn bộ tiền đi qua đúng 1 hàm: `Money.Round(value, rc, keyCode)` (`Money.cs:10-14`), bên trong là `Math.Round(value, digits, MidpointRounding.AwayFromZero)`.

- **MODE** (`AwayFromZero`) cố định cho **mọi** key — không cấu hình được (hardcode, spec §62).
- **DIGITS** thì mỗi key một giá trị, đọc từ bảng `RoundingConfig` (DB, Owner sửa được qua endpoint `UpdateRoundingConfig`).

Triết lý chia digits chỉ có **2 mức**:

| Mức | Digits | Dùng cho | Vì sao |
|-----|:------:|----------|--------|
| **Trung gian** | **2** | mọi số sẽ được **cộng dồn** tiếp | giữ 2 số lẻ để khi Σ nhiều dòng không tích lũy sai số |
| **Hiển thị / phải trả** | **0** | mọi số khách **nhìn hoặc trả thật** | VND không có đơn vị < 1đ |

### A.0.1 Rounding mode `AwayFromZero` là gì

Làm tròn khi phần dư đúng `.5`: đẩy **ra xa số 0** (round half up kiểu trường học).

| Giá trị | AwayFromZero | Default .NET (ToEven / banker's) |
|---------|:------------:|:--------------------------------:|
| 2.5 | **3** | 2 |
| 3.5 | **4** | 4 |
| 2.4 | 2 | 2 |
| −2.5 | **−3** | −2 |

→ Chọn `AwayFromZero` vì khớp thói quen kế toán VN (2.5 luôn thành 3). Nếu sau cần UP/DOWN → thêm cột `Mode` (defer v2).

### A.1 Giải nghĩa 14 key làm tròn

(`RoundingKeys.cs:22-39`, spec §1 dòng 68-81)

**Nhóm menu (2 key)**

| Key | Digits | Field | Mục đích |
|-----|:------:|-------|----------|
| `I_ROUNDPRICEDETAIL` | 2 | `BasePrice` | Giá **gốc pre-VAT** trên menu. Giữ 2 số vì sẽ bị nhân với số lượng → cần chính xác để Σ dòng không lệch. |
| `I_ROUNDMENUDISPLAY` | 0 | `DisplayPrice` | Giá **all-in** hiển thị cho khách → số nguyên đồng. |

**Nhóm cấp DÒNG (6 key)**

| Key | Digits | Field | Mục đích |
|-----|:------:|-------|----------|
| `I_ROUNDLINESUBTOTAL` | 2 | `LineSubtotal` | Thành tiền 1 dòng (qty × đơn giá). Trung gian → 2 số. |
| `I_ROUNDLINEDISCOUNT` | 2 | `Line/TicketDiscountAmount` | Tiền giảm của dòng. Trung gian → 2 số. |
| `I_ROUNDLINESC` | 2 | `ServiceChargeAmount` | Phí phục vụ của dòng. Trung gian → 2 số. |
| `I_ROUNDLINEVATITEM` | 0 | `VatItemAmount` | VAT của hàng. 0 số — khoản tiền thật trên hóa đơn thuế. |
| `I_ROUNDLINEVATSC` | 0 | `VatScAmount` | VAT của phí phục vụ. 0 số. |
| `I_ROUNDLINETOTAL` | 0 | `LineTotal` | Tổng cuối 1 dòng. 0 số — số khách nhìn. |

**Nhóm cấp PHIẾU (6 key)**

| Key | Digits | Field | Mục đích |
|-----|:------:|-------|----------|
| `I_ROUNDTICKETSUBTOTAL` | 2 | `Ticket.Subtotal` | Σ subtotal các dòng. Trung gian → 2 số. |
| `I_ROUNDTICKETDISCOUNT` | 2 | `Ticket.DiscountAmount` | Σ giảm giá. Trung gian → 2 số. |
| `I_ROUNDTICKETSC` | 2 | `Ticket.ServiceChargeAmount` | Σ phí phục vụ. Trung gian → 2 số. |
| `I_ROUNDTICKETVAT` | 0 | `Ticket.VatAmount` | Σ VAT toàn phiếu. 0 số — dòng thuế trên bill. |
| `I_ROUNDTICKETTOTAL` | 0 | `Ticket.TotalAmount` | **Tiền khách trả**. 0 số. |
| `I_ROUNDTICKETADJUST` | 2 | `Ticket.RoundingAdjustment` | Sai số làm tròn gom lại (xem A.2). |

### A.2 Vì sao cần `RoundingAdjustment`

VAT, SC, Total mỗi cái round **độc lập** về 0 số, nên đẳng thức `Total = Subtotal − Discount + SC + VAT` không khớp từng đồng. Phần lệch lưu vào `Ticket.RoundingAdjustment` (`PricingCalculator.cs:103-105`):

```
RoundingAdjustment = TotalAmount − (Subtotal − Discount + SC + VAT)
```

→ Bill in được dòng "Làm tròn ±X" minh bạch (spec §8).

### A.3 Runtime đọc digits từ đâu

`RoundingConfigService.cs:23-39`:
- **Nguồn chính = DB**: query `RoundingConfigs` → nạp vào `IMemoryCache`, TTL 5 phút.
- **Invalidate**: handler `UpdateRoundingConfig` gọi `Invalidate()` → lần đọc kế nạp lại từ DB.
- **Hardcode `RoundingKeys.Defaults` chỉ là seed ban đầu + fallback** khi DB thiếu key (`:38`).

→ Engine chạy bằng giá trị DB. Trên DB mới, giá trị DB = hardcode vì được seed từ `RoundingKeys.Defaults`.

---

## PHẦN B — Price được giải quyết thế nào

### B.1 Nguồn giá: `PriceEntry`

`PriceEntry` lưu `Price` + cờ `IsVatIncluded` (config gốc duy nhất giữ cờ này — spec §6). `UnitPrice` ở mọi Cart/Order line **luôn pre-VAT, pre-SC**.

### B.2 Chuẩn hóa giá tại GetMenu — 2 case

`MenuPricing.ComputePrices` (`MenuPricing.cs:9-19`) trả `(BasePrice, DisplayPrice)`:

**Case 1 — `IsVatIncluded = true`** (giá nhập đã gồm VAT):
```
BasePrice    = price / (1 + vat/100)   → round PriceDetail (2 số)
DisplayPrice = price                    (giữ nguyên)
```

**Case 2 — `IsVatIncluded = false`** (giá nhập chưa VAT):
```
BasePrice    = price                    (giữ nguyên)
DisplayPrice = price × (1 + vat/100)   → round MenuDisplay (0 số)
```

- **`BasePrice`** = pre-VAT → FE submit lại khi add cart → thành `UnitPrice`.
- **`DisplayPrice`** = all-in (có VAT, **chưa** SC) → chỉ để hiển thị.

### B.3 Chọn giá khi 1 item có nhiều variant

`MenuPricing.PickWinner` (`MenuPricing.cs:22-26`): `Spec` cao nhất, hòa thì `CreatedAt` mới nhất (most-specific-wins, spec §13).

---

## PHẦN C — Pipeline tính 1 dòng (8 bước)

`PricingCalculator.ComputeLine` (`PricingCalculator.cs:43-90`). Dùng chung cho Cart (discount=0) và Order.

Input 1 dòng: `Quantity, UnitPrice, ChoicePricePerUnit, VatPercent, ServiceChargePercent, ServiceChargeVatPercent, LineDiscountPercent, TicketDiscountPercent`.

**Bước 1 — LineSubtotal (gross):**
```
LineSubtotal = Qty × (UnitPrice + ChoicePricePerUnit)   → round LineSubtotal (2)
```

**Bước 2/3 — Discount 1 cấp, "cái lớn thắng":** (`:51-66`)
```
lineDiscRaw   = LineSubtotal × LineDiscountPercent/100
ticketDiscRaw = LineSubtotal × TicketDiscountPercent/100

|lineDiscRaw| ≥ |ticketDiscRaw| ?
   → lineDiscount = round(lineDiscRaw, LineDiscount=2), ticketDiscount = 0
   → ngược lại: lineDiscount = 0, ticketDiscount = round(ticketDiscRaw)
totalDiscount = lineDiscount + ticketDiscount
```
So bằng **trị tuyệt đối** để dòng refund (qty âm) vẫn chọn đúng.

**Bước 4 — Service Charge (trên subtotal GỐC, TRƯỚC discount):** (`:69-70`)
```
ServiceCharge = LineSubtotal × ServiceChargePercent/100   → round LineSc (2)
```

**Bước 5 — VAT của hàng (SAU discount):** (`:73-74`)
```
VatItem = (LineSubtotal − totalDiscount) × VatPercent/100  → round LineVatItem (0)
```

**Bước 6 — VAT của Service Charge (VAT% riêng):** (`:77-78`)
```
VatSc = ServiceCharge × ServiceChargeVatPercent/100  → round LineVatSc (0)
```

**Bước 7 — Tổng VAT:** `Vat = VatItem + VatSc` (`:81`)

**Bước 8 — LineTotal:** (`:84-85`)
```
LineTotal = LineSubtotal − totalDiscount + ServiceCharge + Vat  → round LineTotal (0)
```

**Thứ tự mấu chốt** (spec §1 dòng 36-40):
- SC tính trên **subtotal gốc**, KHÔNG trừ discount trước.
- Discount tính trên **subtotal gốc**, KHÔNG cộng SC vào base.
- VAT hàng tính trên **(subtotal − discount)**.
- VAT của SC **tách riêng**, dùng `ServiceChargeVatPercent` của Area (không phải VAT% của item).

### C.1 Giải thích chi tiết thứ tự áp các lớp (QUAN TRỌNG)

Có 3 lớp chồng lên giá gốc: **Discount** (trừ), **Service Charge** (cộng), **VAT** (cộng). Câu hỏi cốt lõi của mỗi rule là: **"lớp này lấy base nào để tính?"**

```
LineSubtotal (GỐC) = Qty × (UnitPrice + ChoicePrice)
        │
        ├── Discount      base = LineSubtotal GỐC                  (Bước 2/3)
        ├── ServiceCharge base = LineSubtotal GỐC                  (Bước 4)
        ├── VAT hàng       base = LineSubtotal − Discount          (Bước 5)
        └── VAT của SC     base = ServiceCharge, dùng %SC riêng    (Bước 6)

LineTotal = LineSubtotal − Discount + SC + (VAT hàng + VAT SC)     (Bước 8)
```

Điểm cần khắc: **Discount và SC đều bám vào cùng 1 gốc (`LineSubtotal`), độc lập nhau** — discount không kéo SC xuống, SC không làm phình base của discount. Chỉ có **VAT hàng** mới bám vào số đã trừ discount.

#### Rule 1 — SC tính trên subtotal GỐC (không trừ discount trước)

`PricingCalculator.cs:69-70`: `SC = LineSubtotal × ServiceChargePercent/100`

Ý nghĩa: phí phục vụ tính trên **giá trị món gốc**, khuyến mãi KHÔNG làm giảm phí phục vụ.

So sánh đúng/sai (món 200.000, discount 20%, SC 5%):

| | Base | SC |
|---|---|---|
| ✅ Hệ thống (gross) | 200.000 | **10.000** |
| ❌ Nếu trừ discount trước | 160.000 | 8.000 |

Vì sao: SC là phí cho dịch vụ phục vụ trên món bạn gọi — bản chất tách rời chương trình giảm giá. Khớp default F2 `B_ServiceChargeAfterDiscount = 0`.

#### Rule 2 — Discount tính trên subtotal GỐC (không cộng SC vào base)

`PricingCalculator.cs:51-52`: `discRaw = LineSubtotal × DiscountPercent/100`

Ý nghĩa: giảm giá chỉ áp lên **giá món**, KHÔNG áp lên (món + phí phục vụ).

So sánh đúng/sai (món 200.000, SC 5% = 10.000, discount 20%):

| | Base | Discount |
|---|---|---|
| ✅ Hệ thống (chỉ món) | 200.000 | **40.000** |
| ❌ Nếu cộng SC vào base | 210.000 | 42.000 |

Vì sao: nếu cho discount "ăn" cả lên SC thì khách được giảm cả phần phí phục vụ — sai bản chất. Khớp F2 `B_DiscountItemAfterServicesCharge = 0` / `B_DiscountTicketAfterServicesCharge = 0`.

→ Rule 1 + Rule 2 hợp lại: **Discount và SC là 2 đường song song, cùng xuất phát từ `LineSubtotal` gốc, không cái nào ảnh hưởng base của cái kia.**

#### Rule 3 — VAT hàng tính trên (subtotal − discount)

`PricingCalculator.cs:73-74`: `VatItem = (LineSubtotal − totalDiscount) × VatPercent/100`

Ý nghĩa: thuế GTGT của hàng tính trên **giá trị thực khách trả cho hàng** (sau khi trừ khuyến mãi), KHÔNG bao gồm SC.

So sánh (món 200.000, discount 40.000, VAT 10%):

| | Base | VAT hàng |
|---|---|---|
| ✅ Hệ thống (sau discount) | 160.000 | **16.000** |
| ❌ Nếu trên gross | 200.000 | 20.000 |

Vì sao:
- Giảm trên giá trước → khách trả ít hơn cho hàng → thuế giảm theo (đúng luật: VAT trên giá đã chiết khấu thương mại).
- **Không gộp SC vào base này** vì SC có dòng VAT riêng (Rule 4) — gộp vào sẽ tính VAT 2 lần cho SC.

#### Rule 4 — VAT của SC tách riêng, dùng `ServiceChargeVatPercent` của Area

`PricingCalculator.cs:77-78`: `VatSc = ServiceCharge × ServiceChargeVatPercent/100`

Ý nghĩa: phí phục vụ cũng chịu VAT, nhưng tính bằng **% VAT riêng của khu** (`Area.ServiceChargeVatPercent`, snapshot vào Ticket lúc Open), KHÔNG dùng `VatPercent` của món.

Ví dụ (SC = 10.000, VAT của SC = 8%): `VatSc = 10.000 × 8% = 800`.

Vì sao:
- SC có thể chịu thuế suất khác hàng hóa → cần % riêng. Khớp F2 `RETK_VATPERSERVICE`.
- Tách riêng nên **tổng VAT = VAT hàng + VAT SC** (`:81`), hai nhánh không bao giờ trộn base.
- Khu cấu hình SC không chịu thuế → `ServiceChargeVatPercent = 0` → VatSc = 0.

#### Ví dụ hoàn chỉnh 1 dòng

Món: Qty 2 × 100.000 (pre-VAT, pre-SC) · VAT hàng 10% · SC 5% · VAT của SC 8% · Discount 20%

| Bước | Công thức | Kết quả |
|------|-----------|---------|
| 1. LineSubtotal | 2 × 100.000 | **200.000** |
| 2. Discount | 200.000 × 20% (trên **gốc**) | **40.000** |
| 4. SC | 200.000 × 5% (trên **gốc**) | **10.000** |
| 5. VAT hàng | (200.000 − 40.000) × 10% | **16.000** |
| 6. VAT SC | 10.000 × 8% (% **riêng**) | **800** |
| 7. Tổng VAT | 16.000 + 800 | **16.800** |
| 8. LineTotal | 200.000 − 40.000 + 10.000 + 16.800 | **186.800** |

Đổi giả định để thấy thứ tự quan trọng:
- Nếu SC tính sau discount (sai): SC = 160.000 × 5% = 8.000 → LineTotal lệch 2.000 + lệch cả VatSc.
- Nếu discount cộng SC vào base (sai): Discount = 210.000 × 20% = 42.000 → khách được giảm cả phí phục vụ.

#### Bản chất 1 câu

> **Discount và SC là hai nhánh song song bám vào cùng giá gốc; VAT hàng chỉ ăn theo phần sau-discount; VAT của SC là một dòng thuế hoàn toàn tách biệt với suất thuế riêng.**

---

## PHẦN D — Service Charge: chi tiết & các case

- **Nguồn:** `Area.ServiceChargePercent` + `Area.ServiceChargeVatPercent` (config per khu).
- **Snapshot:** khi Open Ticket, copy 2 % vào `Ticket.ServiceChargePercent/ServiceChargeVatPercent` (audit-immutable). Mỗi recompute đẩy xuống OrderItem (`TicketRecomputeService.cs:90-91`).
- **Transfer Table:** re-snapshot từ khu đích hay giữ khu cũ — điều khiển bằng config bool `transfer.use_target_area_service_charge` (mặc định true = khu đích), rồi recompute lại.
- **VAT của SC** luôn tách (Bước 6). Khu không thu SC → `ServiceChargePercent=0` → SC=0, VatSc=0.

---

## PHẦN E — Discount: toàn bộ cơ chế & mọi case

Engine = **percent-based, re-derive mỗi recompute** (spec `2026-06-14-discount-percent-engine-design.md`).

### E.1 Nguồn sự thật

`Ticket.DiscountPolicyId` (nullable). Mỗi recompute, `TicketRecomputeService` **re-derive lại %** của policy đang gắn — KHÔNG chọn policy khác (`:28-79`). Việc chọn policy là của SendOrder auto-apply / ApplyDiscountPolicy.

### E.2 Hai loại policy (`DiscountType.cs`)

| Loại | Trigger | Áp vào |
|------|---------|--------|
| `TICKET_THRESHOLD` | tổng `Ticket.Subtotal ≥ ngưỡng` | **toàn bộ** dòng (`TicketDiscountPercent`) |
| `QUANTITY_ITEM` | số lượng 1 item ≥ ngưỡng | **chỉ item khớp** (`LineDiscountPercent`) |

### E.3 Hai cách định giá trị (`DiscountApplyType.cs`)

| ApplyType | Ý nghĩa | Quy về % |
|-----------|---------|----------|
| `PERCENT` | DiscountValue là % (0-100) | dùng thẳng |
| `FIXED` | DiscountValue là số tiền VND | `fixedValue / base × 100` |

### E.4 Quy trình derive (mỗi recompute)

1. Tính **subtotal tạm** từ dòng non-cancelled, qty≠0 (`TicketRecomputeService.cs:45-46`).
2. Gom **buckets** theo ItemId (`:48-53`).
3. Tính `today` Mon=1..Sun=7 (`:55`).
4. **Evaluate điều kiện** (`DiscountEvaluator.Evaluate`):
   - Cổng ngày: `DaysOfWeek` (CSV "1..7") không chứa hôm nay → null (`:45-52`).
   - Phạm vi khu: condition có `AreaId` ≠ khu ticket → bỏ qua (`:59-62`).
   - Khớp: TICKET_THRESHOLD `subtotal ≥ ThresholdAmount`; QUANTITY_ITEM `Σqty item ≥ QuantityThreshold` (`:66-71`).
   - Chọn condition `DiscountValue` cao nhất (`:81-84`).
5. **Quy ra %** (`DiscountResolver.Resolve`, `:42-67`):
   - PERCENT → `percent = DiscountValue`.
   - FIXED + TicketThreshold → `percent = fixedValue / ticketSubtotal × 100`.
   - FIXED + QuantityItem → `percent = fixedValue / itemSubtotal × 100`.
   - **Cap 100%**.
6. **Gắn % vào dòng:** TicketThreshold → mọi dòng; QuantityItem → chỉ item khớp.

### E.5 Các CASE đặc biệt

| Case | Hành vi | Code |
|------|---------|------|
| Policy bị xóa/deactivate | `DiscountPolicyId = null` | `TicketRecomputeService.cs:38-41` |
| Không còn thỏa điều kiện (tụt ngưỡng) | `DiscountPolicyId = null` (tự gỡ) | `:66-68` |
| Sai ngày trong tuần | null → không áp | `DiscountEvaluator.cs:49` |
| Sai khu | bỏ condition | `DiscountEvaluator.cs:59` |
| FIXED nhưng subtotal=0 | `percent = 0` (tránh chia 0) | `DiscountResolver.cs:49,56` |
| % > 100 | cap về 100 | `DiscountResolver.cs:59-61` |
| Dòng refund / item net qty ≤ 0 | discount %=0 cho item đó | `TicketRecomputeService.cs:87-95` |
| Cart (DRAFT, chưa SendOrder) | discount LUÔN = 0 | `CartRecomputeService.cs:24-28` |

**Lý do FIXED → %:** số tiền fix tự co giãn theo bill. Mỗi recompute `% = fixedValue / subtotal hiện tại`, nên dù bill thay đổi thì tiền giảm thực tế vẫn ~ đúng giá trị fix, round muộn 1 lần → sai số ≤ 1 đơn vị (bỏ kiểu "frozen distributed amount" của F2).

**"1 cấp, cái lớn thắng":** không cộng dồn Line + Ticket. Với 1-policy hiện tại, mỗi recompute chỉ set 1 trong 2; nhưng `ComputeLine` vẫn so `Math.Abs` để chọn cái lớn (phòng trường hợp tổng quát).

### E.6 Discount khi REFUND: PERCENT vs FIXED (ví dụ đầy đủ)

Mấu chốt: discount là **% re-derive lại mỗi recompute** từ `subtotalNow` **đã gồm dòng refund** (`TicketRecomputeService.cs:45-46`), KHÔNG phải số tiền đóng băng.

**Tóm tắt hành vi:**

| Loại | % trên ticket sau refund | Số tiền giảm sau refund |
|------|--------------------------|-------------------------|
| PERCENT (vd 15%) | **giữ nguyên** 15% | tự co theo subtotal net (= 15% × net) |
| FIXED (vd 30.000) | **thay đổi** (dẫn xuất) | **bảo toàn** đúng 30.000 |

#### Ví dụ FIXED — "Giảm thẳng 30.000đ/hóa đơn"

Policy: `TICKET_THRESHOLD`, `ApplyType = FIXED`, `DiscountValue = 30.000`, ngưỡng = 150.000.
Bán: 3 tô phở × 100.000 (pre-VAT) = 300.000. (Tạm bỏ VAT/SC để thấy rõ discount.)

**Mốc 1 — Sau SendOrder (chưa hoàn):**
- `subtotalNow` = 300.000 ≥ 150.000 → qualifies
- `percent = 30.000 / 300.000 × 100 =` **10%** (`DiscountResolver.cs:49`)

| OrderItem | Qty | LineSubtotal | ticketDisc = subtotal × 10% |
|-----------|----:|-------------:|----------------------------:|
| Phở (bán) | 3 | 300.000 | **30.000** |

Ticket: Subtotal 300.000 · DiscountAmount **30.000** ✓ · Total **270.000**

**Mốc 2 — Khách trả lại 1 tô (hoàn 1 phần):**
Tạo OrderItem refund qty −1 × 100.000. Net qty món = 3 − 1 = **2 > 0** → discount không bị zero (`:87-95`).
- `subtotalNow` = 300.000 − 100.000 = **200.000** ≥ 150.000 → vẫn qualifies
- `percent = 30.000 / 200.000 × 100 =` **15%** ← tự nâng lên

| OrderItem | Qty | LineSubtotal | discRaw = subtotal × 15% | abs check | Discount dòng |
|-----------|----:|-------------:|-------------------------:|-----------|--------------:|
| Phở (bán) | 3 | 300.000 | 45.000 | ticket thắng | **45.000** |
| Phở (hoàn) | −1 | −100.000 | −15.000 | `\|0\| ≥ \|−15.000\|`? no → ticket thắng | **−15.000** |

Ticket: Subtotal **200.000** · DiscountAmount = 45.000 − 15.000 = **30.000** ✓ vẫn đúng · Total **170.000**

→ Khách giữ 2 tô (200.000), giảm đúng 30.000, trả **170.000**. Tô trả lại hoàn thực = 100.000 − 15.000 = **85.000**.

**Vì sao % PHẢI nhảy 10% → 15%:**

| Nếu % giữ nguyên 10% (SAI) | Nếu re-derive 15% (ĐÚNG) |
|---|---|
| discount = 200.000 × 10% = **20.000** | discount = 200.000 × 15% = **30.000** |
| khách mất 10.000 tiền voucher đã hứa | voucher 30.000 được bảo toàn |

**Mốc 3 (biến thể) — Trả lại 2 tô → tụt dưới ngưỡng:**
- `subtotalNow` = 100.000 < 150.000 → không còn thỏa → `DiscountPolicyId = null` (`:66-68`) → gỡ discount hoàn toàn.
- Khách giữ 1 tô, trả **100.000** (không giảm).

**Khi ghép VAT/SC:** % derive không đổi. Mỗi dòng (kể cả dòng refund âm) chạy tiếp `ComputeLine`: VAT hàng = (LineSubtotal − discount) × VAT% (dòng âm → VAT âm, đảo thuế); SC trên LineSubtotal gốc từng dòng (dòng âm → SC âm). Toàn bộ phần hoàn tự đảo ngược, total khớp phần khách thực giữ.

**Chốt:** FIXED discount khi refund → % trên ticket thay đổi nhưng **số tiền giảm bảo toàn** nhờ re-derive `% = fixed / subtotal`. Tụt dưới ngưỡng thì gỡ; fixed > subtotal thì cap 100% (`DiscountResolver.cs:59-61`).

---

## PHẦN F — VAT: tổng kết các case

| Case | VAT |
|------|-----|
| Item có VAT, không SC | `VatItem = (Subtotal − Discount) × VatPercent/100`, round 0 |
| Item có VAT + có SC | thêm `VatSc = SC × ServiceChargeVatPercent/100`; `Vat = VatItem + VatSc` |
| Item miễn VAT (`VatPercent=0`) | VatItem = 0 |
| Giá nhập đã gồm VAT (`IsVatIncluded=true`) | tách VAT ở GetMenu (B.2 case 1); UnitPrice lưu pre-VAT |
| SC không chịu VAT (`ServiceChargeVatPercent=0`) | VatSc = 0 |

**VAT hàng tính SAU discount** (giảm giá làm giảm cả thuế); **VAT của SC tính trên SC gốc**.

---

## PHẦN G — Rollup cấp phiếu (Header)

`PricingCalculator.ComputeHeader` (`:92-110`):

```
Subtotal            = Σ LineSubtotal          → round TicketSubtotal (2)
LineDiscountTotal   = Σ LineDiscountAmount    → round TicketDiscount (2)
TicketDiscountTotal = Σ TicketDiscountAmount  → round TicketDiscount (2)
DiscountAmount      = LineDiscountTotal + TicketDiscountTotal
ServiceChargeAmount = Σ ServiceChargeAmount   → round TicketSc (2)
VatAmount           = Σ VatAmount             → round TicketVat (0)
TotalAmount         = Σ LineTotal             → round TicketTotal (0)
RoundingAdjustment  = Total − (Subtotal − Discount + SC + VAT) → round TicketAdjust (2)
```

`TotalAmount = Σ LineTotal` (cộng tổng từng dòng đã round), KHÔNG tính lại từ công thức → sinh `RoundingAdjustment`.

`TicketItemSum` (bucket) rebuild: gom OrderItem theo 9 chiều giá (`TicketRecomputeService.cs:141-189`) để bill gộp dòng cùng giá.

---

## PHẦN H — Pipeline recompute: khi nào chạy cái nào

(CLAUDE.md §13, §27)

| Mutation | Service | Phạm vi |
|----------|---------|---------|
| AddCartItem, sửa CartItem | `CartRecomputeService` | cấp Cart, **discount=0** |
| SendOrder, CancelOrderItem, ApplyDiscount, Transfer, Merge, Split | `TicketRecomputeService` | cấp Ticket, có discount |
| Thanh toán (payment) | `RefreshPaymentTotalsService` | **không** full recompute |

Tất cả **eager** — trong cùng transaction của handler.

---

## PHẦN I — Payment / Refund / Tiền thừa

`RefreshPaymentTotalsService` (`:12-23`):
```
PaidAmount   = Σ payment Success
RefundAmount = max(0, Paid − TotalAmount)
```

| Case | Kết quả |
|------|---------|
| Trả đủ | Paid = Total, Refund = 0 |
| Trả dư (tiền mặt) | RefundAmount = phần dư (tiền thối) |
| Trả thiếu | Paid < Total, chưa đóng được ticket |
| Hoàn món (refund line) | OrderItem qty âm → giảm Total → Paid có thể > Total mới → Refund |

---

## PHẦN J — Flow logic method theo từng thao tác

Mọi command handler của Cashier theo cùng 1 bộ xương. Hiểu bộ xương trước, rồi xem từng thao tác khác nhau ở đoạn "mutate" và service recompute nào được gọi.

### J.0 Bộ xương chung của mọi mutation handler

```
1. Load ticket (check tồn tại + Status == Open)         → TicketErrors.NotFound / NotOpen
2. guard.EnsureHeldAsync(tableId, staffId)              → khoá thao tác bàn (table lock)
3. Validate nghiệp vụ riêng (item, qty, policy, ...)
4. Mutate entity (CartItem / OrderItem / Ticket / Payment)
5. db.SaveChangesAsync()                                 ← lưu mutation TRƯỚC
6. <RecomputeService>.RecomputeAsync(...)               ← tính lại tiền
7. db.SaveChangesAsync()
8. db.AuditLogs.Add(...) (nếu là hành động nghiệp vụ)
9. versionService.BumpAsync(<scope>, ...)               ← cho FE biết refetch (SAU SaveChanges)
```

Quy tắc bất biến (CLAUDE.md §9, §13): **recompute trong cùng transaction**, **bump version SAU `SaveChangesAsync`**, **audit ghi inline cùng mutation**.

Service recompute dùng cho thao tác nào:

| Cấp | Service | Thao tác gọi |
|-----|---------|--------------|
| Cart (DRAFT) | `CartRecomputeService` | AddCartItem, UpdateCartItem, RemoveCartItem, AddRefundLine |
| Ticket | `TicketRecomputeService` | SendOrder, CancelOrderItem, ApplyDiscountPolicy, RemoveDiscount, Transfer/Merge/Split |
| Payment | `RefreshPaymentTotalsService` | CreateCashPayment, QR webhook, DeleteCashPayment |

### J.1 Add to Cart — `AddCartItem.Handler` (`AddCartItem.cs:75`)

```
1. Load ticket (Open?) + EnsureHeld
2. Load Item (active?) + check ItemAreaLock (món bị khoá out-of-stock → ItemErrors.Locked)
3. priceResolver.ResolveAsync(areaId, now, [itemId])         → ResolvedPrice (Price + IsVatIncluded)
4. MenuPricing.ComputePrices(...)                            → basePrice (pre-VAT) = UnitPrice
5. Nếu set menu: BuildAndValidateSetMenuAsync                → SetMenuValidator.Validate + ChoicePricePerUnit
6. Get-or-create Order DRAFT (đợt hiện tại)
7. Nếu add không note & trùng dòng cũ: FindMergeTargetAsync  → gộp Quantity (không tạo dòng mới)
   Ngược lại: tạo CartItem + CartItemDetail (snapshot ItemCode/Name/Uom/VAT%/SC% từ Ticket)
8. cartRecompute.RecomputeAsync(orderId)                     → ComputeLine (discount=0) cho từng CartItem
9. SaveChanges → BumpAsync(FloorPlan)
```

Điểm chốt: giá snapshot vào dòng tại đây (`:208-226`); discount **luôn = 0** ở cart.

### J.2 Send Order — `SendOrder.Handler` (`SendOrder.cs:45`)

```
1. Load ticket (Open?) + EnsureHeld + load Order DRAFT + CartItems (rỗng → EmptyCart)
2. Partition cart: lines gửi bây giờ (selected) vs giữ lại đợt sau (kept)
3. Chặn món bị ItemAreaLock (chỉ qty > 0; dòng refund qty < 0 KHÔNG chặn)  :107-117
4. Partial send: dời "kept" sang Order DRAFT mới (đợt kế)                  :124-145
5. Với mỗi CartItem selected → tạo OrderItem (snapshot KitchenStationId,
   OriginalOrderItemId nếu là refund), copy CartItemDetail → OrderItemDetail
6. RemoveRange(cart selected); order.Status = SENT                         :211-213
7. AuditLog "SEND_KITCHEN" (+ "REFUND" cho dòng có OriginalOrderItemId)    :217-242
8. SaveChanges
9. ticketRecompute.RecomputeAsync(ticketId)  ← recompute lần 1            :245
10. TryAutoApplyDiscountAsync(ticketId):                                   :249,273
      - lấy policy IsAutoApply & IsActive
      - DiscountEvaluator.Evaluate từng policy, chọn DiscountValue cao nhất
      - gắn ticket.DiscountPolicyId = best  (CHỈ gắn, KHÔNG tính %)
11. Nếu có discount → ticketRecompute.RecomputeAsync lần 2 (derive %)      :252
12. BumpAsync(FloorPlan + Kitchen [+ Pricing nếu có discount])
```

Lý do recompute 2 lần: lần 1 tính Subtotal để evaluate điều kiện discount; gắn policy xong recompute lần 2 để `TicketRecomputeService` derive % và áp (xem E.4).

### J.3 Cancel Order Item — `CancelOrderItem.Handler` (`CancelOrderItem.cs:48`)

Chỉ huỷ được khi **PENDING** (bếp chưa nấu). Đã nấu → dùng Refund (J.5).

```
1. Load ticket (Open?) + EnsureHeld
2. Load OrderItems theo ids; tất cả phải PENDING (khác → NotPending)      :66-67
3. Mỗi dòng:
     - cancelQty >= qty (hoặc null): set Status = CANCELLED (full)        :78-84
     - cancelQty < qty: giảm qty gốc + tạo shadow row CANCELLED phần huỷ  :85-114 (partial)
4. SaveChanges (cần lưu trước vì rollup đọc qua projection SQL)           :120
5. OrderRollup.BumpFullyTerminalOrdersAsync                                :123
     → order nào toàn bộ item terminal (DONE/CANCELLED) thì Order → DONE
6. SaveChanges
7. ticketRecompute.RecomputeAsync(ticketId)  ← bỏ dòng huỷ khỏi bill      :127
8. BumpAsync(Kitchen + FloorPlan)
```

CANCELLED item bị loại khỏi recompute (`TicketRecomputeService.cs:23` lọc `Status != Cancelled`).

### J.4 Lifecycle bếp — StartCook / MarkReady / MarkDone (CLAUDE.md §24)

| Action | Transition | Recompute? | Side effect |
|--------|-----------|:----------:|-------------|
| StartCook | PENDING → PROCESSING | **không** | Order SENT→PROCESSING |
| MarkReady | PROCESSING → READY | **không** | — |
| MarkDone | READY → DONE | **không** | toàn bộ terminal → Order DONE |
| Cancel | PENDING → CANCELLED | **có** (J.3) | toàn bộ terminal → Order DONE |

Chỉ **Cancel** (và Refund) đụng tiền nên mới recompute; chuyển trạng thái nấu không đổi tiền.

### J.5 Refund (trả món đã nấu) — `AddRefundLine.Handler` (`AddRefundLine.cs:49`)

Refund **2 bước**: tạo dòng refund âm vào cart → rồi gửi qua SendOrder bình thường.

```
1. Load ticket (Open?) + EnsureHeld
2. Load OrderItem gốc; phải PROCESSING/READY/DONE (PENDING → dùng Cancel)  :68-71
     - cấm refund dòng refund (OriginalOrderItemId != null)                :65-66
3. Validate reason (CancellationReason active)                             :73-78
4. Tính remaining = qty gốc − đã refund (committed OrderItems + draft Cart) :82-88
     - vượt remaining → RefundQuantityExceeded
5. Get-or-create Order DRAFT
6. Tạo CartItem qty = -Quantity, snapshot từ OrderItem gốc,
   OriginalOrderItemId = gốc, gắn reason                                   :113-133
7. cartRecompute.RecomputeAsync(orderId)
8. SaveChanges → BumpAsync(FloorPlan)
```

→ Sau đó cashier gọi **SendOrder** (J.2): dòng âm thành OrderItem âm, ghi AuditLog "REFUND", rồi `TicketRecomputeService` đảo ngược tiền + discount (xem E.6). Net qty món ≤ 0 thì discount item đó về 0 (`TicketRecomputeService.cs:87-95`).

### J.6 Apply / Remove Discount

**ApplyDiscountPolicy** (`ApplyDiscountPolicy.cs:37`):
```
1. Load ticket (Open?) + EnsureHeld
2. Chặn nếu đã có DiscountPolicyId (1 policy/lần → AlreadyApplied)         :61-63
3. Load policy active + check DaysOfWeek gate                              :66-84
4. DiscountEvaluator.Evaluate (điều kiện thỏa?) → null thì NotApplicable   :101-108
5. ticket.DiscountPolicyId = policy.Id  (CHỈ gắn)                          :112
6. ticketRecompute.RecomputeAsync  ← derive % + áp                         :115
7. AuditLog "APPLY_DISCOUNT" → SaveChanges → BumpAsync(Pricing)
```

**RemoveDiscount** (`RemoveDiscount.cs:34`):
```
1. Load ticket (Open?) + EnsureHeld
2. Idempotent: nếu chưa có discount → return luôn                          :59-63
3. ticket.DiscountPolicyId = null; DiscountPercent = 0
   + zero hết %/amount discount trên từng OrderItem                        :65-80
4. ticketRecompute.RecomputeAsync → AuditLog "REMOVE_DISCOUNT"
5. SaveChanges → BumpAsync(Pricing)
```

Cả hai chỉ **gắn/gỡ** policy; toàn bộ toán discount nằm trong `TicketRecomputeService` (single source of truth).

### J.7 Payment tiền mặt — `CreateCashPayment.Handler` (`CreateCashPayment.cs:74`)

```
1. Load ticket (Open?) + load Table/Area + CashDrawerSession Open (bắt buộc) :98-105
2. Phân loại: Amount==0 → giao dịch HOÀN tiền thuần; ngược lại thanh toán    :108
3. Validate: không có payment PENDING; Amount ≤ remaining (nếu thanh toán)   :111-120
4. changeAmount = ReceivedAmount − Amount (tiền thối)                        :129
5. Tạo TicketPaymentDetail dòng 1 = ReceivedAmount (âm nếu hoàn)             :141-153
   Nếu changeAmount > 0: tạo dòng 2 = -changeAmount (tiền thối, link parent) :157-172
6. SaveChanges
7. refreshService.RefreshAsync(ticketId)                                     :183
     → PaidAmount = Σ payment Success; RefundAmount = max(0, Paid − Total)
8. SaveChanges → AuditLog "PAYMENT_CASH"
9. BumpAsync(FloorPlan + Pricing)
```

Lưu ý: payment **KHÔNG** full recompute Ticket — chỉ `RefreshPaymentTotalsService` cập nhật Paid/Refund (CLAUDE.md §13). Bill (Subtotal/VAT/SC/Total) không đổi khi thanh toán.

### J.8 Sơ đồ vòng đời 1 ticket

```
OpenTicket (snapshot SC% từ Area)
   │
   ├─► AddCartItem / UpdateCartItem / RemoveCartItem ──► CartRecompute (discount=0)
   │                                                       (lặp nhiều lần, nhiều đợt)
   ├─► SendOrder ──► TicketRecompute ──► auto-apply discount ──► TicketRecompute
   │       │
   │       └─► (bếp) StartCook → MarkReady → MarkDone   [không recompute]
   │
   ├─► CancelOrderItem (PENDING) ─────────► TicketRecompute
   ├─► AddRefundLine (đã nấu) → SendOrder ─► TicketRecompute  (đảo tiền + discount)
   ├─► ApplyDiscountPolicy / RemoveDiscount ► TicketRecompute
   │
   ├─► CreateCashPayment / QR ────────────► RefreshPaymentTotals (Paid/Refund)
   │
   └─► CloseTicket (Paid ≥ Total)  → Ticket CLOSED
```

---

## Tóm tắt 1 dòng / trụ cột

- **Price:** lưu pre-VAT pre-SC; GetMenu xuất BasePrice (pre-VAT) + DisplayPrice (all-in); FE submit BasePrice.
- **VAT:** hàng tính sau discount, SC tính VAT riêng, đều round về đồng nguyên.
- **Discount:** 1 cấp, % re-derive mỗi recompute từ policy đang gắn, FIXED tự quy ra %, tụt ngưỡng thì tự gỡ.
- **Service Charge:** trên subtotal gốc (trước discount), snapshot từ Area lúc Open.
- **Rounding:** trung gian giữ 2 số, số cuối về 0 số, mode `.5`-lên, sai số gom vào `RoundingAdjustment`.

---

## Tham chiếu source

| Chủ đề | File |
|--------|------|
| Hàm round + mode | `src/Rpom.Application/Abstraction/Pricing/Money.cs` |
| 14 key + default digits | `src/Rpom.Application/Abstraction/Pricing/RoundingKeys.cs` |
| Đọc digits từ DB (cache) | `src/Rpom.Infrastructure/Pricing/RoundingConfigService.cs` |
| Math tính 1 dòng + header | `src/Rpom.Application/Abstraction/Pricing/PricingCalculator.cs` |
| Giá menu (BasePrice/DisplayPrice) | `src/Rpom.Application/Cashier/GetMenu/MenuPricing.cs` |
| Recompute cấp Ticket + derive discount | `src/Rpom.Infrastructure/Pricing/TicketRecomputeService.cs` |
| Recompute cấp Cart | `src/Rpom.Infrastructure/Pricing/CartRecomputeService.cs` |
| Resolve % của policy | `src/Rpom.Application/Cashier/Pricing/DiscountResolver.cs` |
| Evaluate điều kiện policy | `src/Rpom.Application/DiscountPolicies/DiscountEvaluator.cs` |
| Loại / cách áp discount | `src/Rpom.Domain/Operations/DiscountType.cs`, `DiscountApplyType.cs` |
| Payment totals / refund | `src/Rpom.Infrastructure/Pricing/RefreshPaymentTotalsService.cs` |
| Spec gốc | `docs/superpowers/specs/2026-06-06-pricing-billing-spec.md` |
