# Config Management Page — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build a grouped configuration management page in NextERP backed by new/updated APIs in Rpom-backend.

**Architecture:** Add `ConfigGroup` enum + `Group` column to `ConfigValue` table. Add `PATCH` batch endpoints for both `ConfigValue` and `RoundingConfig`. Build WinConfig accordion UI in NextERP with per-field inputs driven by `ValueType`, dirty tracking, and global save.

**Tech Stack:** ASP.NET Core 10, EF Core + PostgreSQL (snake_case), MediatR CQRS, FluentValidation, Next.js + React, Syncfusion (existing), Tailwind CSS.

---

## File map

### Backend (Rpom-backend)

| File | Action | Purpose |
|---|---|---|
| `src/Rpom.Domain/Configuration/ConfigGroup.cs` | **Create** | New enum with 11 values |
| `src/Rpom.Domain/Configuration/ConfigValue.cs` | **Modify** | Add `Group` property (type `ConfigGroup`) |
| `src/Rpom.Infrastructure/Database/Configurations/Configuration/ConfigValueConfiguration.cs` | **Modify** | Map `Group` as PostgreSQL text enum |
| `src/Rpom.Infrastructure/Database/Seeding/Essential/ConfigValueSeeder.cs` | **Modify** | Add `ConfigGroup` to each seed row |
| `src/Rpom.Application/Configuration/GetConfigValues/GetConfigValues.cs` | **Modify** | Add `Group` to response record |
| `src/Rpom.Application/Configuration/BatchUpdateConfigValues/BatchUpdateConfigValues.cs` | **Create** | New handler for PATCH |
| `src/Rpom.Api/Endpoints/System/Configurations/BatchUpdateConfigValuesEndpoint.cs` | **Create** | PATCH /api/configs |
| `src/Rpom.Application/Configuration/GetRoundingConfigs/GetRoundingConfigs.cs` | **Create** | New query handler |
| `src/Rpom.Application/Configuration/BatchUpdateRoundingConfigs/BatchUpdateRoundingConfigs.cs` | **Create** | New handler for PATCH |
| `src/Rpom.Api/Endpoints/System/RoundingConfig/GetRoundingConfigsEndpoint.cs` | **Create** | GET /api/rounding-configs |
| `src/Rpom.Api/Endpoints/System/RoundingConfig/BatchUpdateRoundingConfigsEndpoint.cs` | **Create** | PATCH /api/rounding-configs |
| `src/Rpom.Domain/Configuration/ConfigErrors.cs` | **Modify** | Add `BatchPartialFailure` error |
| Migration file | **Create** | Add `group` column to `config_values` |

### Frontend (NextERP)

| File | Action | Purpose |
|---|---|---|
| `types/api/configuration.ts` | **Create** | TypeScript interfaces for ConfigValue, RoundingConfig, Group enum |
| `lib/api/configuration.ts` | **Create** | API client: GET/PATCH configs, GET/PATCH rounding |
| `components/windows/WinConfig.tsx` | **Create** | Main window component with accordion |
| `components/windows/config/ConfigGroupAccordion.tsx` | **Create** | Single accordion group |
| `components/windows/config/ConfigField.tsx` | **Create** | Per-field input (Bool/Number/Text/Time) |
| `components/windows/config/RoundingField.tsx` | **Create** | RoundingConfig field (number spinner) |
| `components/windows/config/useConfigDirty.ts` | **Create** | Dirty state tracking hook |
| `data/subsystems.ts` | **Modify** | Set `win: "WinConfig"` for config subsystem |

---

## Task 1: Add `ConfigGroup` enum + column to `ConfigValue`

### Files
- Create: `src/Rpom.Domain/Configuration/ConfigGroup.cs`
- Modify: `src/Rpom.Domain/Configuration/ConfigValue.cs`
- Modify: `src/Rpom.Infrastructure/Database/Configurations/Configuration/ConfigValueConfiguration.cs`

- [ ] **Step 1: Create ConfigGroup enum**

```csharp
// src/Rpom.Domain/Configuration/ConfigGroup.cs
namespace Rpom.Domain.Configuration;

/// <summary>
///     Functional group for ConfigValue display. Maps 1:1 to accordion sections
///     in the config management UI. Stored as text in PostgreSQL.
/// </summary>
public enum ConfigGroup
{
    RestaurantProfile,
    Reservation,
    Kitchen,
    CustomerDisplay,
    Printing,
    TableLock,
    Pagination,
    Transfer,
    EInvoice,
    Scheduling,
    Email
}
```

- [ ] **Step 2: Add Group property to ConfigValue entity**

In `src/Rpom.Domain/Configuration/ConfigValue.cs`, add after `ValueType`:

```csharp
    /// <summary>Functional group for UI display (e.g. RestaurantProfile, Kitchen).</summary>
    public ConfigGroup Group { get; set; }
```

- [ ] **Step 3: Update EF configuration**

In `src/Rpom.Infrastructure/Database/Configurations/Configuration/ConfigValueConfiguration.cs`, add inside `Configure`:

```csharp
        builder.Property(x => x.Group)
            .HasConversion<string>()
            .HasMaxLength(50)
            .IsRequired();
```

- [ ] **Step 4: Build to verify compilation**

Run: `dotnet build src/Rpom.Domain && dotnet build src/Rpom.Infrastructure`
Expected: Build succeeded.

- [ ] **Step 5: Commit**

```bash
git add src/Rpom.Domain/Configuration/ConfigGroup.cs \
        src/Rpom.Domain/Configuration/ConfigValue.cs \
        src/Rpom.Infrastructure/Database/Configurations/Configuration/ConfigValueConfiguration.cs
git commit -m "feat(config): add ConfigGroup enum + Group column to ConfigValue"
```

---

## Task 2: Update ConfigValueSeeder with group values

### Files
- Modify: `src/Rpom.Infrastructure/Database/Seeding/Essential/ConfigValueSeeder.cs`

- [ ] **Step 1: Update seeder defaults array**

The seeder's `defaults` array is `(string Code, string? Value, string ValueType, string Description)[]`. Change the tuple to include `ConfigGroup`:

```csharp
var defaults = new (string Code, string? Value, string ValueType, string Description, ConfigGroup Group)[]
```

Add the `ConfigGroup` value to each row. Mapping:

| ConfigCodes prefix | ConfigGroup |
|---|---|
| `restaurant.*` | `ConfigGroup.RestaurantProfile` |
| `reservation.*` | `ConfigGroup.Reservation` |
| `kitchen.*` | `ConfigGroup.Kitchen` |
| `customer_display.*`, `payment.*`, `device.*` | `ConfigGroup.CustomerDisplay` |
| `printer.*`, `print.*` | `ConfigGroup.Printing` |
| `table.*` | `ConfigGroup.TableLock` |
| `pagination.*` | `ConfigGroup.Pagination` |
| `transfer.*` | `ConfigGroup.Transfer` |
| `einvoice.*` | `ConfigGroup.EInvoice` |
| `schedule.*` | `ConfigGroup.Scheduling` |
| `email.*` | `ConfigGroup.Email` |

Example of one row change:

```csharp
// Before:
(ConfigCodes.RestaurantName, "RPOM Demo", ConfigValueType.Text, "Tên nhà hàng hiển thị trên bill"),

// After:
(ConfigCodes.RestaurantName, "RPOM Demo", ConfigValueType.Text, "Tên nhà hàng hiển thị trên bill", ConfigGroup.RestaurantProfile),
```

Update the `db.ConfigValues.Add(new ConfigValue { ... })` block to include:

```csharp
db.ConfigValues.Add(new ConfigValue
{
    Code = d.Code,
    Value = d.Value,
    ValueType = d.ValueType,
    Description = d.Description,
    Group = d.Group,
    CreatedAt = now,
    UpdatedAt = now
});
```

- [ ] **Step 2: Build**

Run: `dotnet build`
Expected: Build succeeded.

- [ ] **Step 3: Commit**

```bash
git add src/Rpom.Infrastructure/Database/Seeding/Essential/ConfigValueSeeder.cs
git commit -m "feat(config): seed ConfigGroup for all ConfigValue defaults"
```

---

## Task 3: Create EF migration

### Files
- Create: `src/Rpom.Infrastructure/Database/Migrations/<timestamp>_AddConfigGroup.cs` (auto-generated)

- [ ] **Step 1: Add migration**

Run: `dotnet ef migrations add AddConfigGroup --project src/Rpom.Infrastructure --startup-project src/Rpom.Api`
Expected: Migration file created with `ALTER TABLE config_values ADD COLUMN "Group" text NOT NULL DEFAULT 'RestaurantProfile'`.

- [ ] **Step 2: Review migration SQL**

The migration should:
1. Add column `"Group" text NOT NULL DEFAULT 'RestaurantProfile'` to `config_values` table.
2. The default `'RestaurantProfile'` is temporary — the seeder will set correct values on next startup.

- [ ] **Step 3: Commit**

```bash
git add src/Rpom.Infrastructure/Database/Migrations/
git commit -m "feat(config): add migration for ConfigGroup column"
```

---

## Task 4: Update GetConfigValues to return Group

### Files
- Modify: `src/Rpom.Application/Configuration/GetConfigValues/GetConfigValues.cs`

- [ ] **Step 1: Add Group to ConfigValueItem record**

Change the record from:

```csharp
public sealed record ConfigValueItem(
    string Code,
    string? Value,
    string ValueType,
    string? Description,
    DateTime UpdatedAt,
    int? UpdatedByStaffAccountId);
```

To:

```csharp
public sealed record ConfigValueItem(
    string Code,
    string? Value,
    string ValueType,
    string? Description,
    string Group,
    DateTime UpdatedAt,
    int? UpdatedByStaffAccountId);
```

Update the `Select` projection:

```csharp
.Select(x => new ConfigValueItem(
    x.Code, x.Value, x.ValueType, x.Description, x.Group.ToString(), x.UpdatedAt, x.UpdatedByStaffAccountId))
```

- [ ] **Step 2: Build**

Run: `dotnet build`
Expected: Build succeeded.

- [ ] **Step 3: Commit**

```bash
git add src/Rpom.Application/Configuration/GetConfigValues/GetConfigValues.cs
git commit -m "feat(config): return Group in GetConfigValues response"
```

---

## Task 5: Add PATCH /api/configs — BatchUpdateConfigValues

### Files
- Create: `src/Rpom.Application/Configuration/BatchUpdateConfigValues/BatchUpdateConfigValues.cs`
- Create: `src/Rpom.Api/Endpoints/System/Configurations/BatchUpdateConfigValuesEndpoint.cs`

- [ ] **Step 1: Create handler**

```csharp
// src/Rpom.Application/Configuration/BatchUpdateConfigValues/BatchUpdateConfigValues.cs
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Domain.Access;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;
using Rpom.Domain.Configuration;

namespace Rpom.Application.Configuration.BatchUpdateConfigValues;

public static class BatchUpdateConfigValues
{
    public sealed record Command(IReadOnlyList<Change> Changes) : ICommand<Response>;

    public sealed record Change(string Code, string? Value);

    public sealed record Response(IReadOnlyList<Item> Updated);

    public sealed record Item(string Code, string? Value, DateTime UpdatedAt);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.Changes).NotEmpty();
            RuleForEach(x => x.Changes).ChildRules(c =>
            {
                c.RuleFor(x => x.Code).NotEmpty().MaximumLength(100);
            });
        }
    }

    internal sealed class Handler(
        IDbContext dbContext,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            var codes = request.Changes.Select(c => c.Code).ToList();
            var rows = await dbContext.ConfigValues
                .Where(x => codes.Contains(x.Code))
                .ToListAsync(ct);

            var rowMap = rows.ToDictionary(x => x.Code);
            int staffId = currentStaff.StaffAccountId;
            DateTime now = clock.UtcNow;
            var updated = new List<Item>();

            foreach (var change in request.Changes)
            {
                if (!rowMap.TryGetValue(change.Code, out ConfigValue? row))
                {
                    return Result.Failure<Response>(ConfigErrors.NotFound);
                }

                if (!ConfigValueType.IsValidValue(row.ValueType, change.Value))
                {
                    return Result.Failure<Response>(ConfigErrors.InvalidValueForType);
                }

                string? oldValue = row.Value;
                row.Value = change.Value;
                row.UpdatedAt = now;
                row.UpdatedByStaffAccountId = staffId;
                updated.Add(new Item(row.Code, row.Value, row.UpdatedAt));

                dbContext.AuditLogs.Add(new AuditLog
                {
                    EntityType = nameof(ConfigValue),
                    EntityId = 0,
                    Action = "UPDATE",
                    ActorStaffAccountId = staffId,
                    ActorFullName = (await dbContext.StaffAccounts.FirstAsync(x => x.Id == staffId, ct)).FullName,
                    Timestamp = now,
                    Summary = $"Config '{change.Code}': '{oldValue}' → '{change.Value}'"
                });
            }

            await dbContext.SaveChangesAsync(ct);
            return Result.Success(new Response(updated));
        }
    }
}
```

- [ ] **Step 2: Create endpoint**

```csharp
// src/Rpom.Api/Endpoints/System/Configurations/BatchUpdateConfigValuesEndpoint.cs
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Configuration.BatchUpdateConfigValues;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.System.Configurations;

internal sealed class BatchUpdateConfigValuesEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPatch("api/configs",
                async ([FromBody] Request body, ISender sender, CancellationToken ct) =>
                {
                    var changes = body.Changes
                        .Select(c => new BatchUpdateConfigValues.Change(c.Code, c.Value))
                        .ToList();

                    Result<BatchUpdateConfigValues.Response> result =
                        await sender.Send(new BatchUpdateConfigValues.Command(changes), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.ConfigManage)
            .WithTags("Configurations")
            .WithName("BatchUpdateConfigValues")
            .Produces<ApiResult<BatchUpdateConfigValues.Response>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Batch update config values (only changed fields).")
            .WithDescription(
                "Request: JSON body { changes: [{ code, value }] }. Response: 200 OK — updated items.");
    }

    internal sealed record Request(IReadOnlyList<ChangeDto> Changes);

    internal sealed record ChangeDto(string Code, string? Value);
}
```

- [ ] **Step 3: Build**

Run: `dotnet build`
Expected: Build succeeded.

- [ ] **Step 4: Commit**

```bash
git add src/Rpom.Application/Configuration/BatchUpdateConfigValues/ \
        src/Rpom.Api/Endpoints/System/Configurations/BatchUpdateConfigValuesEndpoint.cs
git commit -m "feat(config): add PATCH /api/configs for batch update"
```

---

## Task 6: Add GET /api/rounding-configs + PATCH /api/rounding-configs

### Files
- Create: `src/Rpom.Application/Configuration/GetRoundingConfigs/GetRoundingConfigs.cs`
- Create: `src/Rpom.Application/Configuration/BatchUpdateRoundingConfigs/BatchUpdateRoundingConfigs.cs`
- Create: `src/Rpom.Api/Endpoints/System/RoundingConfig/GetRoundingConfigsEndpoint.cs`
- Create: `src/Rpom.Api/Endpoints/System/RoundingConfig/BatchUpdateRoundingConfigsEndpoint.cs`

- [ ] **Step 1: Create GetRoundingConfigs handler**

```csharp
// src/Rpom.Application/Configuration/GetRoundingConfigs/GetRoundingConfigs.cs
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;

namespace Rpom.Application.Configuration.GetRoundingConfigs;

public static class GetRoundingConfigs
{
    public sealed record Query : IQuery<IReadOnlyList<RoundingConfigItem>>;

    public sealed record RoundingConfigItem(
        string KeyCode,
        short Digits,
        string? Description);

    internal sealed class Handler(IDbContext dbContext)
        : IQueryHandler<Query, IReadOnlyList<RoundingConfigItem>>
    {
        public async Task<Result<IReadOnlyList<RoundingConfigItem>>> Handle(
            Query request, CancellationToken ct)
        {
            var rows = await dbContext.RoundingConfigs
                .OrderBy(x => x.KeyCode)
                .Select(x => new RoundingConfigItem(x.KeyCode, x.Digits, x.Description))
                .ToListAsync(ct);
            return Result.Success<IReadOnlyList<RoundingConfigItem>>(rows);
        }
    }
}
```

- [ ] **Step 2: Create GetRoundingConfigs endpoint**

```csharp
// src/Rpom.Api/Endpoints/System/RoundingConfig/GetRoundingConfigsEndpoint.cs
using MediatR;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Configuration.GetRoundingConfigs;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.System.RoundingConfig;

internal sealed class GetRoundingConfigsEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("api/rounding-configs",
                async (ISender sender, CancellationToken ct) =>
                {
                    Result<IReadOnlyList<GetRoundingConfigs.RoundingConfigItem>> result =
                        await sender.Send(new GetRoundingConfigs.Query(), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.ConfigView)
            .WithTags("RoundingConfig")
            .WithName("GetRoundingConfigs")
            .Produces<ApiResult<IReadOnlyList<GetRoundingConfigs.RoundingConfigItem>>>()
            .WithSummary("List all rounding config keys.");
    }
}
```

- [ ] **Step 3: Create BatchUpdateRoundingConfigs handler**

```csharp
// src/Rpom.Application/Configuration/BatchUpdateRoundingConfigs/BatchUpdateRoundingConfigs.cs
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.Pricing;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Domain.Common;
using Rpom.Domain.Configuration;

namespace Rpom.Application.Configuration.BatchUpdateRoundingConfigs;

public static class BatchUpdateRoundingConfigs
{
    public sealed record Command(IReadOnlyList<Change> Changes) : ICommand<Response>;

    public sealed record Change(string KeyCode, short Digits);

    public sealed record Response(IReadOnlyList<Item> Updated);

    public sealed record Item(string KeyCode, short Digits, DateTime UpdatedAt);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.Changes).NotEmpty();
            RuleForEach(x => x.Changes).ChildRules(c =>
            {
                c.RuleFor(x => x.KeyCode).NotEmpty().MaximumLength(50);
                c.RuleFor(x => x.Digits).InclusiveBetween((short)0, (short)4);
            });
        }
    }

    internal sealed class Handler(
        IDbContext dbContext,
        IDateTimeProvider clock,
        IVersionService versionService,
        IRoundingCacheInvalidator cacheInvalidator) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            var keyCodes = request.Changes.Select(c => c.KeyCode).ToList();
            var rows = await dbContext.RoundingConfigs
                .Where(x => keyCodes.Contains(x.KeyCode))
                .ToListAsync(ct);

            var rowMap = rows.ToDictionary(x => x.KeyCode);
            DateTime now = clock.UtcNow;
            var updated = new List<Item>();

            foreach (var change in request.Changes)
            {
                if (!rowMap.TryGetValue(change.KeyCode, out RoundingConfig? row))
                {
                    return Result.Failure<Response>(RoundingConfigErrors.NotFound);
                }

                row.Digits = change.Digits;
                row.UpdatedAt = now;
                updated.Add(new Item(row.KeyCode, row.Digits, row.UpdatedAt));
            }

            await dbContext.SaveChangesAsync(ct);
            cacheInvalidator.Invalidate();
            await versionService.BumpAsync(
                VersionScopes.Config, "RoundingConfig.BatchUpdate", ct);

            return Result.Success(new Response(updated));
        }
    }
}
```

- [ ] **Step 4: Create BatchUpdateRoundingConfigs endpoint**

```csharp
// src/Rpom.Api/Endpoints/System/RoundingConfig/BatchUpdateRoundingConfigsEndpoint.cs
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Rpom.Api.Results;
using Rpom.Application.Access;
using Rpom.Application.Configuration.BatchUpdateRoundingConfigs;
using Rpom.Domain.Common;

namespace Rpom.Api.Endpoints.System.RoundingConfig;

internal sealed class BatchUpdateRoundingConfigsEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPatch("api/rounding-configs",
                async ([FromBody] Request body, ISender sender, CancellationToken ct) =>
                {
                    var changes = body.Changes
                        .Select(c => new BatchUpdateRoundingConfigs.Change(c.KeyCode, c.Digits))
                        .ToList();

                    Result<BatchUpdateRoundingConfigs.Response> result =
                        await sender.Send(new BatchUpdateRoundingConfigs.Command(changes), ct);
                    return result.MatchOk();
                })
            .RequireAuthorization(Permissions.UpdateRoundingConfig)
            .WithTags("RoundingConfig")
            .WithName("BatchUpdateRoundingConfigs")
            .Produces<ApiResult<BatchUpdateRoundingConfigs.Response>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Batch update rounding config digits.");
    }

    internal sealed record Request(IReadOnlyList<ChangeDto> Changes);

    internal sealed record ChangeDto(string KeyCode, short Digits);
}
```

- [ ] **Step 5: Build**

Run: `dotnet build`
Expected: Build succeeded.

- [ ] **Step 6: Commit**

```bash
git add src/Rpom.Application/Configuration/GetRoundingConfigs/ \
        src/Rpom.Application/Configuration/BatchUpdateRoundingConfigs/ \
        src/Rpom.Api/Endpoints/System/RoundingConfig/GetRoundingConfigsEndpoint.cs \
        src/Rpom.Api/Endpoints/System/RoundingConfig/BatchUpdateRoundingConfigsEndpoint.cs
git commit -m "feat(config): add GET + PATCH /api/rounding-configs"
```

---

## Task 7: Frontend — TypeScript types + API client

### Files
- Create: `types/api/configuration.ts`
- Create: `lib/api/configuration.ts`

- [ ] **Step 1: Create type definitions**

```typescript
// types/api/configuration.ts

/** Functional group for ConfigValue display. Must match backend ConfigGroup enum. */
export type ConfigGroup =
  | "RestaurantProfile"
  | "Reservation"
  | "Kitchen"
  | "CustomerDisplay"
  | "Printing"
  | "TableLock"
  | "Pagination"
  | "Transfer"
  | "EInvoice"
  | "Scheduling"
  | "Email";

export type ConfigValueType = "BOOL" | "TEXT" | "NUMBER" | "TIME";

/** Single config entry from GET /api/configs */
export interface ConfigValueItem {
  code: string;
  value: string | null;
  valueType: ConfigValueType;
  description: string | null;
  group: ConfigGroup;
  updatedAt: string;
  updatedByStaffAccountId: number | null;
}

/** Single rounding entry from GET /api/rounding-configs */
export interface RoundingConfigItem {
  keyCode: string;
  digits: number;
  description: string | null;
}

/** PATCH /api/configs request body */
export interface BatchUpdateConfigValuesRequest {
  changes: Array<{ code: string; value: string | null }>;
}

/** PATCH /api/rounding-configs request body */
export interface BatchUpdateRoundingConfigsRequest {
  changes: Array<{ keyCode: string; digits: number }>;
}
```

- [ ] **Step 2: Create API client**

```typescript
// lib/api/configuration.ts
import { http } from "@/lib/http/client";
import type {
  ConfigValueItem,
  RoundingConfigItem,
  BatchUpdateConfigValuesRequest,
  BatchUpdateRoundingConfigsRequest,
} from "@/types/api/configuration";

export const configValuesApi = {
  list: () => http.get<ConfigValueItem[]>("/api/configs"),
  batchUpdate: (body: BatchUpdateConfigValuesRequest) =>
    http.patch<unknown>("/api/configs", body),
};

export const roundingConfigsApi = {
  list: () => http.get<RoundingConfigItem[]>("/api/rounding-configs"),
  batchUpdate: (body: BatchUpdateRoundingConfigsRequest) =>
    http.patch<unknown>("/api/rounding-configs", body),
};
```

- [ ] **Step 3: Commit**

```bash
git add types/api/configuration.ts lib/api/configuration.ts
git commit -m "feat(config): add frontend types + API client for config management"
```

---

## Task 8: Frontend — Dirty state tracking hook

### Files
- Create: `components/windows/config/useConfigDirty.ts`

- [ ] **Step 1: Create the hook**

```typescript
// components/windows/config/useConfigDirty.ts
import { useCallback, useMemo, useRef, useState } from "react";

/**
 * Tracks dirty state for a flat set of string-keyed values.
 * Generic — works for both ConfigValue (key=code, val=string|null)
 * and RoundingConfig (key=keyCode, val=number as string).
 */
export function useConfigDirty<T extends string>(
  initial: Map<T, string>
) {
  const originalRef = useRef(initial);
  const [current, setCurrent] = useState<Map<T, string>>(initial);

  const dirtyKeys = useMemo(() => {
    const keys = new Set<T>();
    for (const [k, v] of current) {
      if (originalRef.current.get(k) !== v) keys.add(k);
    }
    return keys;
  }, [current]);

  const isDirty = dirtyKeys.size > 0;

  const setValue = useCallback((key: T, value: string) => {
    setCurrent((prev) => new Map(prev).set(key, value));
  }, []);

  /** Returns only the entries that changed. */
  const getChanges = useCallback((): Map<T, string> => {
    const changes = new Map<T, string>();
    for (const key of dirtyKeys) {
      changes.set(key, current.get(key) ?? "");
    }
    return changes;
  }, [current, dirtyKeys]);

  /** After successful save, snapshot current as new original. */
  const commit = useCallback(() => {
    originalRef.current = new Map(current);
    // Force re-render to clear dirtyKeys
    setCurrent(new Map(current));
  }, [current]);

  const reset = useCallback(() => {
    setCurrent(new Map(originalRef.current));
  }, []);

  return { current, dirtyKeys, isDirty, setValue, getChanges, commit, reset };
}
```

- [ ] **Step 2: Commit**

```bash
git add components/windows/config/useConfigDirty.ts
git commit -m "feat(config): add useConfigDirty hook for dirty state tracking"
```

---

## Task 9: Frontend — ConfigField + RoundingField components

### Files
- Create: `components/windows/config/ConfigField.tsx`
- Create: `components/windows/config/RoundingField.tsx`

- [ ] **Step 1: Create ConfigField component**

```tsx
// components/windows/config/ConfigField.tsx
import type { ConfigValueType } from "@/types/api/configuration";

interface ConfigFieldProps {
  code: string;
  label: string;
  description: string | null;
  valueType: ConfigValueType;
  value: string;
  disabled: boolean;
  onChange: (value: string) => void;
}

/** Human-readable label from code. Falls back to code itself. */
export function configLabel(code: string): string {
  const map: Record<string, string> = {
    "restaurant.name": "Tên nhà hàng",
    "restaurant.address": "Địa chỉ",
    "restaurant.tax_code": "Mã số thuế",
    "restaurant.phone": "Số điện thoại",
    "restaurant.vat_default_percent": "VAT mặc định (%)",
    "restaurant.service_charge_default_percent": "Service charge mặc định (%)",
    "reservation.pre_buffer_minutes": "Pre-buffer (phút)",
    "reservation.grace_period_minutes": "Grace period (phút)",
    "reservation.min_advance_minutes": "Đặt trước tối thiểu (phút)",
    "kitchen.late_threshold_minutes": "Ngưỡng trễ (phút)",
    "kitchen.atc.enabled": "Bật ATC",
    "kitchen.atc.k": "ATC K (lookahead)",
    "kitchen.atc.top_n": "ATC số gợi ý tối đa",
    "kitchen.atc.estimator.min_samples": "Mẫu tối thiểu",
    "kitchen.atc.estimator.window_days": "Cửa sổ lịch sử (ngày)",
    "kitchen.atc.estimator.outlier_cap_minutes": "Ngưỡng outlier (phút)",
    "kitchen.atc.estimator.refresh_minutes": "TTL cache (phút)",
    "kitchen.atc.near_due_minutes": "NEAR_DUE ngưỡng (phút)",
    "kitchen.atc.quick_minutes": "QUICK ngưỡng (phút)",
    "customer_display.idle_media_url": "URL media idle",
    "payment.qr_ttl_seconds": "QR TTL (giây)",
    "customer_display.paid_splash_seconds": "Splash thanh toán (giây)",
    "device.online_threshold_seconds": "Ngưỡng online (giây)",
    "printer.copies_default": "Số bản in mặc định",
    "print.auto_close_after_payment": "Auto close sau thanh toán",
    "table.lock_ttl_seconds": "Lock TTL (giây)",
    "pagination.max_page_size": "Trang tối đa",
    "transfer.use_target_area_service_charge": "Dùng SC khu đích",
    "einvoice.enabled": "Bật hóa đơn điện tử",
    "einvoice.minvoice_base_url": "MInvoice URL",
    "einvoice.username": "Tài khoản MInvoice",
    "einvoice.password": "Mật khẩu MInvoice",
    "einvoice.ma_dvcs": "Mã ĐVCN",
    "einvoice.invoice_series": "Ký hiệu hóa đơn",
    "einvoice.payment_method_name": "Hình thức TT",
    "einvoice.publish_delay_minutes": "Delay phát hành (phút)",
    "einvoice.max_retry": "Số lần retry",
    "einvoice.poll_interval_seconds": "Chu kỳ quét (giây)",
    "einvoice.taxlookup_quickmaster_url": "QuickMaster URL",
    "einvoice.taxlookup_api_key": "QuickMaster API key",
    "schedule.max_shifts_per_day": "Ca tối đa/ngày",
    "schedule.max_hours_per_week": "Giờ tối đa/tuần",
    "schedule.max_consecutive_work_days": "Ngày liên tiếp tối đa",
    "schedule.min_rest_hours_between_shifts": "Nghỉ tối thiểu (giờ)",
    "schedule.auto_generate_template_id": "Template auto-generate",
    "schedule.auto_generate_run_at": "Thời điểm auto tạo",
    "schedule.auto_publish_deadline": "Deadline auto publish",
    "schedule.published_edit_lead_time_hours": "Lead time sửa (giờ)",
    "schedule.swap_request_lead_time_hours": "Lead time swap (giờ)",
    "schedule.swap_escalation_lead_time_hours": "Lead time escalation (giờ)",
    "email.enabled": "Bật email",
    "email.smtp_host": "SMTP host",
    "email.smtp_port": "SMTP port",
    "email.smtp_username": "SMTP username",
    "email.smtp_password": "SMTP password",
    "email.enable_ssl": "Bật SSL",
    "email.from_address": "Địa chỉ gửi",
    "email.from_name": "Tên người gửi",
  };
  return map[code] ?? code;
}

export function ConfigField({
  code,
  description,
  valueType,
  value,
  disabled,
  onChange,
}: ConfigFieldProps) {
  const label = configLabel(code);
  const isPassword = code.includes("password");

  const inputEl = (() => {
    switch (valueType) {
      case "BOOL":
        return (
          <label style={{ display: "flex", alignItems: "center", gap: 8, cursor: disabled ? "default" : "pointer" }}>
            <input
              type="checkbox"
              checked={value === "true"}
              disabled={disabled}
              onChange={(e) => onChange(e.target.checked ? "true" : "false")}
            />
            <span style={{ fontSize: 13 }}>{value === "true" ? "Bật" : "Tắt"}</span>
          </label>
        );
      case "NUMBER":
        return (
          <input
            type="number"
            value={value}
            disabled={disabled}
            step="any"
            onChange={(e) => onChange(e.target.value)}
            style={{ width: 140, padding: "4px 8px", fontSize: 13, border: "1px solid var(--border)", borderRadius: 4 }}
          />
        );
      case "TIME":
        return (
          <input
            type="time"
            value={value}
            disabled={disabled}
            onChange={(e) => onChange(e.target.value)}
            style={{ width: 120, padding: "4px 8px", fontSize: 13, border: "1px solid var(--border)", borderRadius: 4 }}
          />
        );
      default: // TEXT
        return (
          <input
            type={isPassword ? "password" : "text"}
            value={value ?? ""}
            disabled={disabled}
            onChange={(e) => onChange(e.target.value)}
            style={{ width: 260, padding: "4px 8px", fontSize: 13, border: "1px solid var(--border)", borderRadius: 4 }}
          />
        );
    }
  })();

  return (
    <div style={{ display: "flex", alignItems: "center", gap: 12, padding: "6px 0" }}>
      <div style={{ flex: "0 0 220px", fontSize: 13, fontWeight: 500 }}>{label}</div>
      <div style={{ flex: "0 0 auto" }}>{inputEl}</div>
      {description && (
        <div style={{ flex: 1, fontSize: 11, color: "var(--fg-muted)", minWidth: 0 }}>{description}</div>
      )}
    </div>
  );
}
```

- [ ] **Step 2: Create RoundingField component**

```tsx
// components/windows/config/RoundingField.tsx
interface RoundingFieldProps {
  keyCode: string;
  digits: number;
  disabled: boolean;
  onChange: (digits: number) => void;
}

export function RoundingField({ keyCode, digits, disabled, onChange }: RoundingFieldProps) {
  return (
    <div style={{ display: "flex", alignItems: "center", gap: 12, padding: "6px 0" }}>
      <div style={{ flex: "0 0 280px", fontSize: 13, fontWeight: 500, fontFamily: "monospace" }}>
        {keyCode}
      </div>
      <input
        type="number"
        value={digits}
        disabled={disabled}
        min={0}
        max={4}
        step={1}
        onChange={(e) => onChange(parseInt(e.target.value, 10) || 0)}
        style={{ width: 80, padding: "4px 8px", fontSize: 13, border: "1px solid var(--border)", borderRadius: 4 }}
      />
      <span style={{ fontSize: 11, color: "var(--fg-muted)" }}>số thập phân</span>
    </div>
  );
}
```

- [ ] **Step 3: Commit**

```bash
git add components/windows/config/ConfigField.tsx \
        components/windows/config/RoundingField.tsx
git commit -m "feat(config): add ConfigField + RoundingField components"
```

---

## Task 10: Frontend — ConfigGroupAccordion component

### Files
- Create: `components/windows/config/ConfigGroupAccordion.tsx`

- [ ] **Step 1: Create the accordion group component**

```tsx
// components/windows/config/ConfigGroupAccordion.tsx
import { useState, type ReactNode } from "react";

interface ConfigGroupAccordionProps {
  title: string;
  count: number;
  hasDirty: boolean;
  defaultOpen?: boolean;
  children: ReactNode;
}

export function ConfigGroupAccordion({
  title,
  count,
  hasDirty,
  defaultOpen = false,
  children,
}: ConfigGroupAccordionProps) {
  const [open, setOpen] = useState(defaultOpen);

  return (
    <div style={{ borderBottom: "1px solid var(--border)" }}>
      <button
        onClick={() => setOpen(!open)}
        style={{
          display: "flex",
          alignItems: "center",
          gap: 8,
          width: "100%",
          padding: "10px 14px",
          background: open ? "var(--bg-hover)" : "transparent",
          border: "none",
          cursor: "pointer",
          textAlign: "left",
        }}
      >
        <span style={{ fontSize: 12, transition: "transform 0.15s", transform: open ? "rotate(90deg)" : "rotate(0deg)" }}>
          ▶
        </span>
        <span style={{ fontSize: 13, fontWeight: 600, flex: 1 }}>{title}</span>
        {hasDirty && (
          <span style={{ width: 8, height: 8, borderRadius: "50%", background: "var(--warning)" }} />
        )}
        <span style={{ fontSize: 11, color: "var(--fg-muted)" }}>{count} mục</span>
      </button>
      {open && (
        <div style={{ padding: "4px 14px 12px 36px" }}>
          {children}
        </div>
      )}
    </div>
  );
}
```

- [ ] **Step 2: Commit**

```bash
git add components/windows/config/ConfigGroupAccordion.tsx
git commit -m "feat(config): add ConfigGroupAccordion component"
```

---

## Task 11: Frontend — WinConfig main component

### Files
- Create: `components/windows/WinConfig.tsx`
- Modify: `data/subsystems.ts`

- [ ] **Step 1: Create WinConfig component**

```tsx
// components/windows/WinConfig.tsx
"use client";

import { useEffect, useMemo, useState } from "react";
import { WinToolbar, TB } from "@/components/ui/WinToolbar";
import { StatusBar } from "@/components/ui/StatusBar";
import { LoadingBar, OfflineBar, ErrorBar } from "@/components/ui/ResourceBars";
import { configValuesApi, roundingConfigsApi } from "@/lib/api/configuration";
import { useResource } from "@/lib/http/useResource";
import { useConfigDirty } from "@/components/windows/config/useConfigDirty";
import { ConfigField } from "@/components/windows/config/ConfigField";
import { RoundingField } from "@/components/windows/config/RoundingField";
import { ConfigGroupAccordion } from "@/components/windows/config/ConfigGroupAccordion";
import { formatApiError } from "@/lib/http/formatError";
import type { ConfigGroup, ConfigValueItem } from "@/types/api/configuration";

const GROUP_ORDER: { key: ConfigGroup | "Rounding"; label: string }[] = [
  { key: "RestaurantProfile", label: "Thông tin nhà hàng" },
  { key: "Reservation",       label: "Đặt bàn" },
  { key: "Kitchen",           label: "Bếp (KDS & ATC)" },
  { key: "CustomerDisplay",   label: "Màn hình khách & QR" },
  { key: "Printing",          label: "In ấn" },
  { key: "TableLock",         label: "Lock bàn" },
  { key: "Pagination",        label: "Phân trang" },
  { key: "Transfer",          label: "Chuyển bàn" },
  { key: "EInvoice",          label: "Hóa đơn điện tử" },
  { key: "Scheduling",        label: "Lịch làm việc" },
  { key: "Email",             label: "Email (SMTP)" },
];

export function WinConfig() {
  // ── Fetch data ──
  const cfg = useResource(() => configValuesApi.list(), { fallback: [] });
  const rnd = useResource(() => roundingConfigsApi.list(), { fallback: [] });

  // ── ConfigValue dirty state ──
  const cfgInitial = useMemo(() => {
    const m = new Map<string, string>();
    (cfg.data ?? []).forEach((r: ConfigValueItem) => m.set(r.code, r.value ?? ""));
    return m;
  }, [cfg.data]);

  const cfgDirty = useConfigDirty(cfgInitial);

  // ── RoundingConfig dirty state ──
  const rndInitial = useMemo(() => {
    const m = new Map<string, string>();
    (rnd.data ?? []).forEach((r) => m.set(r.keyCode, String(r.digits)));
    return m;
  }, [rnd.data]);

  const rndDirty = useConfigDirty(rndInitial);

  // ── Saving state ──
  const [saving, setSaving] = useState(false);
  const [successMsg, setSuccessMsg] = useState<string | null>(null);
  const [errorMsg, setErrorMsg] = useState<string | null>(null);

  // ── Group configs by group ──
  const grouped = useMemo(() => {
    const map = new Map<ConfigGroup, ConfigValueItem[]>();
    (cfg.data ?? []).forEach((item: ConfigValueItem) => {
      const arr = map.get(item.group) ?? [];
      arr.push(item);
      map.set(item.group, arr);
    });
    return map;
  }, [cfg.data]);

  // ── Save handler ──
  async function handleSave() {
    setSaving(true);
    setSuccessMsg(null);
    setErrorMsg(null);

    try {
      const promises: Promise<unknown>[] = [];

      const cfgChanges = cfgDirty.getChanges();
      if (cfgChanges.size > 0) {
        promises.push(
          configValuesApi.batchUpdate({
            changes: Array.from(cfgChanges.entries()).map(([code, value]) => ({ code, value })),
          })
        );
      }

      const rndChanges = rndDirty.getChanges();
      if (rndChanges.size > 0) {
        promises.push(
          roundingConfigsApi.batchUpdate({
            changes: Array.from(rndChanges.entries()).map(([keyCode, digits]) => ({
              keyCode,
              digits: parseInt(digits, 10),
            })),
          })
        );
      }

      await Promise.all(promises);

      cfgDirty.commit();
      rndDirty.commit();
      setSuccessMsg("Đã lưu cấu hình thành công.");
    } catch (err) {
      setErrorMsg(formatApiError(err));
    } finally {
      setSaving(false);
    }
  }

  const isDirty = cfgDirty.isDirty || rndDirty.isDirty;

  // ── Permission check (simplified — full check via API 403) ──
  const canEdit = true; // TODO: check from auth store

  // ── Render ──
  if (cfg.loading || rnd.loading) return <LoadingBar text="Đang tải cấu hình..." />;
  if (cfg.isOffline || rnd.isOffline) return <OfflineBar onRetry={() => { cfg.reload(); rnd.reload(); }} />;
  if (cfg.error || rnd.error) return <ErrorBar message={cfg.error ?? rnd.error ?? ""} />;

  return (
    <div style={{ display: "flex", flexDirection: "column", height: "100%" }}>
      <WinToolbar>
        <TB.Title>Cấu hình nhà hàng</TB.Title>
        <TB.Separator />
        {isDirty && <TB.Badge variant="warning">Chưa lưu</TB.Badge>}
        <TB.Spacer />
        <TB.Button
          label={saving ? "Đang lưu..." : "Lưu thay đổi"}
          icon="save"
          disabled={!isDirty || saving || !canEdit}
          onClick={handleSave}
        />
      </WinToolbar>

      {/* ConfigValue groups */}
      <div style={{ flex: 1, overflow: "auto" }}>
        {GROUP_ORDER.filter((g) => g.key !== "Rounding").map((g) => {
          const items = grouped.get(g.key as ConfigGroup) ?? [];
          if (items.length === 0) return null;
          const groupHasDirty = items.some((item) => cfgDirty.dirtyKeys.has(item.code));
          return (
            <ConfigGroupAccordion
              key={g.key}
              title={g.label}
              count={items.length}
              hasDirty={groupHasDirty}
            >
              {items.map((item) => (
                <ConfigField
                  key={item.code}
                  code={item.code}
                  label={item.code}
                  description={item.description}
                  valueType={item.valueType}
                  value={cfgDirty.current.get(item.code) ?? ""}
                  disabled={!canEdit}
                  onChange={(v) => cfgDirty.setValue(item.code, v)}
                />
              ))}
            </ConfigGroupAccordion>
          );
        })}

        {/* RoundingConfig group */}
        {rnd.data && rnd.data.length > 0 && (
          <ConfigGroupAccordion
            title="Làm tròn (RoundingConfig)"
            count={rnd.data.length}
            hasDirty={rndDirty.dirtyKeys.size > 0}
          >
            {rnd.data.map((item) => (
              <RoundingField
                key={item.keyCode}
                keyCode={item.keyCode}
                digits={parseInt(rndDirty.current.get(item.keyCode) ?? "0", 10)}
                disabled={!canEdit}
                onChange={(d) => rndDirty.setValue(item.keyCode, String(d))}
              />
            ))}
          </ConfigGroupAccordion>
        )}
      </div>

      <StatusBar>
        {successMsg && <span style={{ color: "var(--success)" }}>{successMsg}</span>}
        {errorMsg && <span style={{ color: "var(--error)" }}>{errorMsg}</span>}
        {!successMsg && !errorMsg && <span>{(cfg.data?.length ?? 0) + (rnd.data?.length ?? 0)} cấu hình</span>}
      </StatusBar>
    </div>
  );
}
```

- [ ] **Step 2: Register WinConfig in subsystems.ts**

Change the config subsystem entry from `win: null` to `win: "WinConfig"`:

```typescript
// Before:
{ id: "config", label: "Cấu hình nhà hàng", description: "Restaurant Profile", group: "system", win: null },

// After:
{ id: "config", label: "Cấu hình nhà hàng", description: "Cấu hình hệ thống, làm tròn, hóa đơn, email", group: "system", showOnDesktop: true, win: "WinConfig" },
```

- [ ] **Step 3: Commit**

```bash
git add components/windows/WinConfig.tsx \
        components/windows/config/ \
        data/subsystems.ts
git commit -m "feat(config): add WinConfig accordion page + register in subsystems"
```

---

## Task 12: Integration test — smoke test the full flow

- [ ] **Step 1: Start backend + frontend**

Backend: `cd Rpom-backend && dotnet run --project src/Rpom.Api`
Frontend: `cd NextERP && npm run dev`

- [ ] **Step 2: Test GET /api/configs**

Run: `curl http://localhost:5080/api/configs -H "Authorization: Bearer <token>"`
Expected: JSON array with `group` field on each item.

- [ ] **Step 3: Test GET /api/rounding-configs**

Run: `curl http://localhost:5080/api/rounding-configs -H "Authorization: Bearer <token>"`
Expected: JSON array of 14 rounding config items.

- [ ] **Step 4: Test PATCH /api/configs**

Run:
```bash
curl -X PATCH http://localhost:5080/api/configs \
  -H "Authorization: Bearer <token>" \
  -H "Content-Type: application/json" \
  -d '{"changes":[{"code":"restaurant.name","value":"Test Restaurant"}]}'
```
Expected: 200 OK with updated item.

- [ ] **Step 5: Open WinConfig in NextERP**

- Verify all 12 accordion groups render.
- Toggle a checkbox, change a number value.
- Verify dirty dot indicator appears on group header.
- Click "Lưu thay đổi" → toast success.
- Verify dirty indicator clears.

- [ ] **Step 6: Commit final state**

```bash
git add -A
git commit -m "feat(config): config management page complete"
```
