# AI Invoice Number to Ticket ID Design

## Goal

When a user asks about `hóa đơn số N`, the operations assistant must interpret `N` as the internal ticket ID and use the existing `getTicketOperations` tool with `ticketId = N`.

Examples:

- `Hóa đơn số 68 giảm giá bao nhiêu?` uses `ticketId = 68`.
- `Hóa đơn 68 có phí phục vụ không?` uses `ticketId = 68`.
- Equivalent ticket wording such as `phiếu số 68` and `ticket số 68` follows the same rule.

## Scope

Change only the assistant system prompt and its focused prompt tests. The existing tool contract, dispatcher, query handler, permissions, and date filtering remain unchanged.

## Interpretation Rules

- Treat a standalone numeric identifier in `hóa đơn số N`, `hóa đơn N`, `phiếu số N`, or `ticket số N` as `ticketId`.
- Call `getTicketOperations` to retrieve the ticket amounts, including discount and service charge.
- Do not ask the user to translate the number into a technical identifier.
- Do not expose technical field or tool names in the user-facing answer.
- Do not apply this shortcut when the user explicitly says `hóa đơn điện tử`; electronic-invoice questions retain their existing meaning.

## Testing

Add a focused catalog/system-prompt test asserting that the generated prompt contains the invoice-number-to-ticket-ID routing rule and preserves the electronic-invoice exception. Run the focused AI test class, followed by the existing AI test subset if practical.

## Non-goals

- Looking up tickets by display code such as `T-2026-001`.
- Changing the default 30-day date window.
- Adding a new AI tool or changing database queries.
- Changing authorization requirements.
