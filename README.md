# Rpom Backend

Restaurant POS and Operations Management Platform — .NET 10 backend.

## Stack

- **.NET 10** + Minimal API + MediatR + FluentValidation
- **Postgres 17 + pgvector** *(via Npgsql.EntityFrameworkCore.PostgreSQL)*
- **Quartz.NET** *(background jobs + outbox)*
- **Serilog → Seq** *(log viewer)*
- **JWT auth + BCrypt** *(custom — permission-based, not role-inheritance)*
- **Anthropic Claude SDK** *(AI Operations Assistant)*

## Solution layout

```
Rpom-backend/
├── src/
│   ├── Rpom.Domain          # entities, value objects, domain events, Result<T>
│   ├── Rpom.Application     # MediatR handlers, validators, abstractions
│   ├── Rpom.Infrastructure  # EF Core, JWT, outbox, AI, Quartz
│   ├── Rpom.Api             # Minimal API endpoints + Swagger
│   └── Rpom.Worker          # Quartz background jobs
└── tests/
    ├── Rpom.Domain.Tests
    └── Rpom.Application.Tests
```

See `CLAUDE.md` for detailed architecture + endpoint pattern + permission flow.

## Quick start (Docker)

```bash
docker compose up --build
# API at http://localhost:5000
# Seq at http://localhost:8081
```

## Quick start (local)

```bash
# 1. Postgres + Seq only
docker compose up -d postgres seq

# 2. Migrations
dotnet ef database update --project src/Rpom.Infrastructure --startup-project src/Rpom.Api

# 3. Run API
dotnet run --project src/Rpom.Api
```

## Common commands

```bash
# Build
dotnet build

# Run tests
dotnet test

# Add migration
dotnet ef migrations add <Name> --project src/Rpom.Infrastructure --startup-project src/Rpom.Api

# Apply migrations
dotnet ef database update --project src/Rpom.Infrastructure --startup-project src/Rpom.Api
```

## Editable AI report prompts

Report analysis always starts with the source-controlled assistant core prompt. Server-owned fixed
report profiles, including the semantics for `TOP_ORDER_STAFF_BY_ITEM`, also remain in code. Neither
the core prompt nor a fixed profile is copied or seeded into `ai_analysis_prompt_versions`; when no
editable version exists, report analysis uses only the core prompt and any applicable fixed profile.

Editable text is supplemental and has two scopes:

- `GLOBAL` applies to every report type.
- `REPORT:<reportType>` applies only to the selected report type.

Each supplement is limited to 4,000 characters. Saving an empty string creates a new empty active
version and therefore clears that supplement. Versions are append-only: saving deactivates the prior
active row, and restoring an old row copies its content into a new active version with
`restoredFromId`; it never rewrites history. Only authenticated staff whose role code is `OWNER` or
`ADMIN_VENDOR` may use the management handlers. The API returns `AiAnalysisPrompt.Forbidden` for
other roles.

Management routes:

| Method and route | Contract |
|---|---|
| `GET /api/erp/ai-analysis-prompts` | Active global version plus every supported report code and its active version. |
| `PUT /api/erp/ai-analysis-prompts` | Save `{ scope, reportType?, content }` as the next append-only version. Use `reportType: null` for `GLOBAL`. |
| `GET /api/erp/ai-analysis-prompts/history?scope=GLOBAL&pageSize=20&beforeVersionNumber=<cursor>` | One global-history page, newest version first. |
| `GET /api/erp/ai-analysis-prompts/history?scope=REPORT&reportType=<code>&pageSize=20&beforeVersionNumber=<cursor>` | One report-history page, newest version first. |
| `POST /api/erp/ai-analysis-prompts/{id}/restore` | Copy the selected historical row into a new active version. |

Supported report codes are `REVENUE_SUMMARY`, `REVENUE`, `TICKET_LIST`, `ITEM_SALES`, `CATEGORY`,
`ITEM`, `TOP_ORDER_STAFF_BY_ITEM`, `TOP_SELLERS`, `SHIFT`, `INGREDIENT`, and `STOCK_ALERT`. At the
handler layer, invalid history scope/report combinations return `AiAnalysisPrompt.InvalidScope`, and
an unknown restore id returns `AiAnalysisPrompt.NotFound`. History returns
`{ items, nextBeforeVersionNumber }`; `pageSize` defaults to 20 and must be from 1 through 50, while
`beforeVersionNumber` is an optional positive, exclusive cursor. Pass the returned non-null cursor
unchanged to load the next page. Invalid pagination returns `AiAnalysisPrompt.InvalidHistoryPage`.
Invalid `PUT` scope, report type, null
content, or content length is rejected earlier by the FluentValidation pipeline; clients must consume
the returned validation entries instead of expecting `AiAnalysisPrompt.InvalidScope` from that route.

`POST /api/ai/chat` accepts optional structured `reportContext` with `reportType`, object `filters`,
optional integer `selectedItemId`, and array-or-object `data`. The endpoint first enforces a
256 KiB (262,144-byte) cap on the complete raw HTTP request body, including the JSON request
envelope, encoding escapes, and insignificant whitespace; an over-limit body returns HTTP 413 before
JSON binding or context cloning. After binding, the canonical serialized `reportContext` must be
valid JSON, at most 128,000 characters, and at most 12 container levels deep. The larger raw-byte
allowance is deliberately bounded while leaving room for the 128,000-character canonical context
plus its request envelope and ordinary JSON escaping. The normalized model envelope is capped at
24,000 characters. Oversized arrays keep the largest whole-record
prefix that fits; oversized object reports remove whole nested array records from the end while
preserving scalar summaries. The envelope records `isTruncated`, `totalItems`, and `includedItems`
so the model must state the analyzed scope and must not infer whole-report totals from a subset.
After syntactically valid JSON has bound to `reportContext`, unsupported report/data shapes, limit or
depth violations, and contexts that cannot be safely normalized return the stable application code
`ReportAnalysisContext.Invalid`. Malformed JSON and JSON type-binding failures are rejected by the
ASP.NET request-binding layer before report-context validation, so no application error code is
promised for those failures.

For a new report conversation, prompt composition is exactly: source-controlled core prompt,
applicable server-owned fixed report profile, active global supplement, then active report
supplement. Empty supplements are omitted. The first user row stores an immutable snapshot containing
the normalized context and both supplemental version ids/content, while its normal `content` remains
only the display label. Conversation history projects that display content and never exposes the raw
report JSON. Follow-ups in the same report conversation replay the saved context and old prompt
snapshot even after prompt updates; a new report conversation captures the then-active versions.
Sending a replacement `reportContext` to an existing conversation returns
`ReportAnalysisContext.RequiresNewConversation`; an invalid stored snapshot fails closed with
`AiConversation.ReportSnapshotInvalid`.

Report analysis sends no tool definitions and therefore produces no tool calls or generated report
visualizations; its supplied snapshot is the factual context. Manual chat (for example,
`Doanh thu hôm nay`) keeps the normal permission-gated data tools and tool-call trace behavior.
Provider transport failures, malformed success JSON, and provider-side timeouts degrade to the saved
unavailable assistant response; caller cancellation still propagates. Provider work runs before a
short retryable finalization transaction, whose per-turn identity prevents EF transaction retries
from calling the provider again or duplicating the saved turn.

## Configuration

Secrets via `appsettings.Development.json` (gitignored) or env vars. Production overrides via `appsettings.Production.json`.
