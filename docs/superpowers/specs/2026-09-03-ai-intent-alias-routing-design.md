# AI Intent Alias Routing Design

## Goal

The RPOM assistant must understand common Vietnamese business phrases, English loanwords, identifiers, and conversational follow-ups well enough to select the correct existing tool. It must answer actual-data questions only from tools, use restaurant knowledge only for process/rule questions, and reject unsupported requests honestly.

## Approach

Use a hybrid prompt and capability contract:

- Enrich each existing tool description with its business intent, common semantic aliases, returned data, and important exclusions.
- Add a concise routing hierarchy, ambiguity rules, and response-state policy to the system prompt.
- Keep final tool choice model-driven. Do not add regex routing, a deterministic classifier, or new tools.

## Intent Classification

Before selecting a tool, classify the request into one of three groups:

1. **Actual RPOM data**: totals, counts, records, states, rankings, identifiers, dates, or operational facts. Call one or more matching data tools; never answer numbers from memory or RAG.
2. **Business process or rule**: how the restaurant or RPOM should operate, validations, policies, and instructions. Call `explainConcept` and answer only from retrieved knowledge.
3. **Outside RPOM**: unrelated questions. Politely state that the assistant only supports RPOM restaurant data and operations.

Mixed questions may call multiple tools. `presentReport` may be called only after grounded data exists and remains a presentation tool rather than a data source.

## Capability and Alias Matrix

| Business intent and aliases | Tool | Important boundary |
|---|---|---|
| Doanh thu, tổng bán, tiền bán, số lượng/bao nhiêu hóa đơn, trung bình hóa đơn | `getSalesByPeriod` | Aggregate sales, not one identified ticket or payment transaction |
| Top, bán chạy, bán nhiều, món phổ biến | `getTopSellers` | Ranking, not detailed performance for every item |
| So sánh, tăng/giảm, kỳ này với kỳ trước | `compareSalesPeriods` | Requires two periods |
| Món chậm/ế, hiệu suất món, doanh thu/giảm giá từng món | `analyzeItemPerformance` | Closed invoice-line snapshots, not live kitchen state |
| Tồn, còn bao nhiêu, trong kho, sắp hết/hết hàng | `getStockLevel` | Current stock, not historical consumption |
| Tiêu hao, đã dùng, xuất dùng, hao nguyên liệu | `getIngredientConsumption` | Consumption movement, not current stock alone |
| Lệch quỹ, thừa/thiếu tiền, đối soát/bàn giao ca | `getCashVariance` | Closed cash sessions, not ticket payment details |
| Ai tạo/order món này nhiều nhất | `getTopOrderStaffByItem` | Order creator ranking, not generic staff revenue attribution |
| Phiếu/bill/hóa đơn số N, ticket N, TicketId N; trạng thái, tiền hàng, giảm giá, phí phục vụ, VAT, tổng, đã trả/còn nợ của phiếu | `getTicketOperations` | One ticket or ticket operations, not electronic-invoice records |
| Giỏ nháp, draft, món chưa gửi bếp | `getCartOperations` | Draft cart only |
| Món đang nấu/chờ bếp/ra món, rush, trễ, hủy/hoàn món live | `getOrderItemOperations` | Live order-item lifecycle, not closed item sales |
| Thanh toán, giao dịch, QR, tiền mặt, công nợ, còn nợ, payment pending/cancelled | `getPaymentOperations` | Payment records, not the whole ticket financial summary |
| Quy trình, business rule, tại sao, cách xử lý, hướng dẫn, quy định | `explainConcept` | Knowledge only, never actual system figures |
| Vẽ chart/biểu đồ/bảng/KPI | `presentReport` after a data tool | Presentation only; must follow current-turn grounding rules |

Aliases are semantic examples, not an exhaustive list. The model must infer equivalent natural phrasing rather than require an exact keyword match.

## Disambiguation Rules

- **“Hóa đơn số 68”, “hóa đơn 68”, “bill 68”, “phiếu 68”, “ticket 68”, “TicketId 68”** identify one ticket and route to `getTicketOperations(ticketId: 68)`.
- **“Hôm nay có bao nhiêu hóa đơn?”** asks for an aggregate count and routes to `getSalesByPeriod`, not ticket 68 or another identifier.
- Explicit **“hóa đơn điện tử”** is not a ticket alias. RPOM currently has no electronic-invoice data tool; actual electronic-invoice lookup is unavailable, while a process question may use `explainConcept`.
- “Doanh thu” means closed sales; “đã thanh toán/QR/tiền mặt/giao dịch” means payment records.
- “Tồn hiện tại” and “đã tiêu hao” route to different inventory tools.
- “Hủy phiếu”, “hủy thanh toán”, and “hủy món” route respectively to ticket, payment, and order-item operations.
- “Món bán chạy” uses closed sales ranking; “món đang nấu/chờ bếp” uses live order items.
- Ticket subtotal, discount, service charge, VAT, total, paid, and outstanding use the ticket tool; individual payment attempts use the payment tool.

## Context and Parameters

- Extract explicit IDs, dates, statuses, names, and filters from the request.
- Reuse unambiguous subject and filters from prior USER/ASSISTANT turns for follow-ups.
- Resolve relative dates with the existing Vietnamese-date rules; keep the existing 30-day default when the user gives no period.
- Ask one concise clarification question only when multiple materially different interpretations remain after using conversation context.

## Response-State Policy

The assistant must distinguish these outcomes:

| Outcome | Required response behavior |
|---|---|
| Tool returns data | Answer only from that result |
| Supported tool returns no matching rows | Say no data matched the supplied conditions |
| Permission denied | Say the user does not have permission to view that data |
| RPOM data intent has no available tool | Say the assistant cannot currently retrieve that type of data; do not claim the database has none |
| `explainConcept` has no relevant match | Say the restaurant knowledge base does not contain the information |
| Tool execution fails | Say the data cannot currently be retrieved and avoid inventing an answer |
| Request is outside RPOM | State the RPOM restaurant scope and decline |

## Backend Changes

Modify only `AssistantTools.cs`:

- Expand descriptions for the 14 existing tools using the capability matrix.
- Replace the current one-line tool mapping with the classification hierarchy and disambiguation rules.
- Add the response-state policy and prohibit using RAG for actual numbers.
- Preserve the existing date, visualization-grounding, business-language, report-analysis, and prompt-injection rules.

No frontend, database, query-handler, API contract, permission, or tool-dispatch implementation changes are required.

## Verification

- Keep the existing tool catalog structurally valid and run the focused AI catalog tests.
- Review a representative alias corpus against expected tool and arguments, including ticket identifier/count ambiguity and unsupported electronic-invoice data.
- Do not add tests that merely freeze exact prompt prose; model-routing quality should be evaluated by behavior in a configured development environment and audited through `AiToolCallLog`.

## Non-goals

- Adding data access for electronic invoices, scheduling, or other currently unsupported domains.
- Building a regex/keyword pre-router or deterministic intent classifier.
- Changing the 30-day default date window.
- Changing report calculations, permissions, or tool payload shapes.
- Adding write-capable AI actions.
