# QUANTITY_ITEM Multi-Match Discount Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A `QUANTITY_ITEM` discount policy discounts **every** item whose condition matches on the ticket, instead of only the single highest-scoring one.

**Architecture:** `DiscountEvaluator.Evaluate` currently collapses a policy to one winning condition and one `MatchedItemId`. It will instead return a list of matches — the best condition **per ItemId** — plus a total `EffectiveDiscountAmount` that is the sum of those matches. `DiscountResolver` turns that list into a `ItemId → percent` map (each FIXED amount derived against that item's own subtotal, each capped at 100%). `TicketRecomputeService` already keys line percents by `ItemId` through a `Dictionary`, so it only needs to copy the whole map instead of writing one entry. `TICKET_THRESHOLD` keeps returning exactly one match with `ItemId = null` — that branch is unchanged.

**Tech Stack:** ASP.NET Core 10, EF Core + Postgres, xUnit + FluentAssertions, Testcontainers for integration tests.

---

## Why the sum, not the max

The policy-ranking comparison in `SendOrder.cs:377-383` reads `EffectiveDiscountAmount`. If a policy now discounts three items but is still scored by its single best condition, the system ranks policies by a number smaller than the money it actually gives away, and can pick a worse policy for the customer. The ranking metric must equal what gets applied.

The total needs no extra cap: each condition is already clamped to its own item's subtotal in `GetEffectiveDiscountAmount`, and after grouping each `ItemId` appears once, so `Σ matches ≤ Σ matched item subtotals ≤ ticket subtotal`.

## Known behaviour changes (intended)

1. A `QUANTITY_ITEM` policy with several matching items now discounts all of them, so total discount on such tickets increases.
2. Because its score rises, such a policy can now win auto-apply against a `TICKET_THRESHOLD` policy that previously beat it.

Current demo seed data is unaffected: `DemoPricingSeeder.cs` seeds `GIAM10` and `GIAM100` (both `TICKET_THRESHOLD`) and `GIAM_BIA` (`QUANTITY_ITEM` with exactly one item — sum of one equals max of one).

## Trap to avoid

Group by `ItemId` and take the **max within each group** before summing. Taking every matching condition would stack a tiered ladder: a policy with "buy 3 → 10%" and "buy 5 → 15%" on the same item matches both rows when the customer buys 5, and summing them yields 25%. `DiscountConditionRules.HasDuplicateTriggers` does not prevent this — tiers are a legitimate configuration.

---

## File Structure

| File | Responsibility after this change |
|---|---|
| `src/Rpom.Application/DiscountPolicies/DiscountEvaluator.cs` | Returns `Result(IReadOnlyList<Match> Matches, decimal EffectiveDiscountAmount)`. Best condition per `ItemId` for QUANTITY_ITEM; single match for TICKET_THRESHOLD. |
| `src/Rpom.Application/Cashier/Pricing/DiscountResolver.cs` | Returns `Result(bool Applies, decimal TicketDiscountPercent, IReadOnlyDictionary<int, decimal> LineDiscountPercentByItem)`. |
| `src/Rpom.Infrastructure/Pricing/TicketRecomputeService.cs` | Copies the whole percent map into `lineDiscountPercentByItem`. |
| `src/Rpom.Application/Cashier/SendOrder/SendOrder.cs` | Audit summary text only — the comparison line is untouched. |
| `src/Rpom.Application/Cashier/ApplyDiscountPolicy/ApplyDiscountPolicy.cs` | Audit summary text only. |

Downstream consumers need **no change**: `GetTicketDetails`, `PollCustomerDisplayState`, `GetPrintData`, `CloseTicket` → `TicketInvoiceLine`, `MergeTicket`, `SplitTicket` and `TicketItemSum` all read `OrderItem.LineDiscountPercent` per line, and that field keeps its shape.

## Task ordering constraint — read before starting

**Tasks 1 to 4 share a single commit.** `DiscountResolver.cs:43-66`, `SendOrder.cs:403` and `ApplyDiscountPolicy.cs:129` all read `ApplyType`, `DiscountValue` and `MatchedItemId` straight off `DiscountEvaluator.Result`, and all three live in `Rpom.Application`. The moment Task 1 changes that record, the Application project stops compiling — so no test can run and nothing can be committed until Task 4 lands.

Work through Tasks 1-4 in order, writing each test as you go, then build and run everything at the end of Task 4 and commit once. Tasks 5 and 6 commit on their own.

---

## Task 1: DiscountEvaluator returns matches per item

**Files:**
- Modify: `src/Rpom.Application/DiscountPolicies/DiscountEvaluator.cs:22-95`
- Test: `tests/Rpom.Application.Tests/Operations/DiscountEvaluatorTests.cs`

- [x] **Step 1: Write the failing test**

Append to `tests/Rpom.Application.Tests/Operations/DiscountEvaluatorTests.cs`, inside the existing class (helpers `Q` and `B` already exist at the top of that file):

```csharp
    // ---- QUANTITY_ITEM multi-match ----

    [Fact]
    public void QuantityItem_TwoItemsMatch_ReturnsBoth()
    {
        var r = DiscountEvaluator.Evaluate(DiscountType.QuantityItem, null, 1,
            505_000m, 1,
            new[] { B(42, 3m, 90_000m), B(77, 2m, 400_000m) },
            new[] { Q(42, 3m, value: 10m), Q(77, 2m, value: 20m) });

        r.Should().NotBeNull();
        r!.Matches.Should().HaveCount(2);
        r.Matches.Should().ContainSingle(m => m.ItemId == 42 && m.EffectiveAmount == 9_000m);
        r.Matches.Should().ContainSingle(m => m.ItemId == 77 && m.EffectiveAmount == 80_000m);
    }

    [Fact]
    public void QuantityItem_EffectiveAmountIsSumOfMatches()
    {
        var r = DiscountEvaluator.Evaluate(DiscountType.QuantityItem, null, 1,
            505_000m, 1,
            new[] { B(42, 3m, 90_000m), B(77, 2m, 400_000m) },
            new[] { Q(42, 3m, value: 10m), Q(77, 2m, value: 20m) });

        r!.EffectiveDiscountAmount.Should().Be(89_000m);
    }

    [Fact]
    public void QuantityItem_TieredConditionsOnSameItem_TakeHighestNotSum()
    {
        // Buying 5 matches both the qty-3 tier and the qty-5 tier. Only the better one counts,
        // otherwise a ladder silently stacks into 25%.
        var r = DiscountEvaluator.Evaluate(DiscountType.QuantityItem, null, 1,
            200_000m, 1,
            new[] { B(42, 5m, 200_000m) },
            new[] { Q(42, 3m, value: 10m), Q(42, 5m, value: 15m) });

        r!.Matches.Should().ContainSingle();
        r.Matches[0].DiscountValue.Should().Be(15m);
        r.EffectiveDiscountAmount.Should().Be(30_000m);
    }

    [Fact]
    public void QuantityItem_OnlyOneItemMatches_UnchangedBehaviour()
    {
        var r = DiscountEvaluator.Evaluate(DiscountType.QuantityItem, null, 1,
            490_000m, 1,
            new[] { B(42, 1m, 90_000m), B(77, 2m, 400_000m) },
            new[] { Q(42, 3m, value: 10m), Q(77, 2m, value: 20m) });

        r!.Matches.Should().ContainSingle();
        r.Matches[0].ItemId.Should().Be(77);
        r.EffectiveDiscountAmount.Should().Be(80_000m);
    }

    [Fact]
    public void TicketThreshold_StillReturnsExactlyOneMatchWithNullItemId()
    {
        var r = DiscountEvaluator.Evaluate(DiscountType.TicketThreshold, null, 1,
            600_000m, 1, [], new[] { T(500_000m, value: 5m), T(600_000m, value: 15m) });

        r!.Matches.Should().ContainSingle();
        r.Matches[0].ItemId.Should().BeNull();
        r.Matches[0].DiscountValue.Should().Be(15m);
        r.EffectiveDiscountAmount.Should().Be(90_000m);
    }
```

- [x] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --filter "FullyQualifiedName~DiscountEvaluatorTests"`

Expected: build error — `'Result' does not contain a definition for 'Matches'`. Every existing test in this file that reads `r!.DiscountValue`, `r.ApplyType` or `r.MatchedItemId` will also fail to compile. That is expected; Step 3 changes the shape and Step 5 migrates them.

- [x] **Step 3: Change the evaluator**

Replace the `Result` record and the `Evaluate` body in `src/Rpom.Application/DiscountPolicies/DiscountEvaluator.cs`. The `ItemBucket`, `ConditionSpec` records and `GetEffectiveDiscountAmount` are unchanged.

```csharp
    /// <summary>One winning condition. ItemId is null for TICKET_THRESHOLD.</summary>
    public sealed record Match(
        int? ItemId, string ApplyType, decimal DiscountValue, decimal EffectiveAmount);

    /// <summary>
    ///     Every condition this policy wins with, plus the total used to rank policies against
    ///     each other. TICKET_THRESHOLD yields exactly one match; QUANTITY_ITEM yields the best
    ///     condition per ItemId, so a policy naming three items can discount all three.
    /// </summary>
    public sealed record Result(IReadOnlyList<Match> Matches, decimal EffectiveDiscountAmount);

    public static Result? Evaluate(
        string discountType,
        string? daysOfWeek,
        int today,
        decimal ticketSubtotal,
        int ticketAreaId,
        IReadOnlyList<ItemBucket> items,
        IReadOnlyList<ConditionSpec> conditions)
    {
        // Check day-of-week gate.
        if (daysOfWeek is { Length: > 0 })
        {
            var allowed = daysOfWeek.Split(',').Select(d => int.Parse(d.Trim())).ToHashSet();
            if (!allowed.Contains(today))
            {
                return null;
            }
        }

        // TICKET_THRESHOLD keeps one winner for the whole policy; QUANTITY_ITEM keeps one per named
        // item. They are tracked separately because a Dictionary rejects a null key outright —
        // Dictionary<int?, T> throws ArgumentNullException, it does not treat null as a key.
        Match? bestTicket = null;
        var bestByItem = new Dictionary<int, Match>();

        foreach (var c in conditions)
        {
            // Optional area scope.
            if (c.AreaId is { } areaId && areaId != ticketAreaId)
            {
                continue;
            }

            bool matched = discountType switch
            {
                DiscountType.TicketThreshold =>
                    c.ThresholdAmount is { } ta && ticketSubtotal >= ta,

                DiscountType.QuantityItem =>
                    c.ItemId is { } itemId && c.QuantityThreshold is { } qt
                    && items.Where(i => i.ItemId == itemId).Sum(i => i.TotalQuantity) >= qt,

                _ => false
            };

            if (!matched)
            {
                continue;
            }

            decimal effectiveAmount = GetEffectiveDiscountAmount(
                discountType, ticketSubtotal, items, c);

            if (discountType == DiscountType.TicketThreshold)
            {
                if (bestTicket is null || effectiveAmount > bestTicket.EffectiveAmount)
                {
                    bestTicket = new Match(null, c.ApplyType, c.DiscountValue, effectiveAmount);
                }

                continue;
            }

            // Tiered conditions on the same item both match; only the better one may count, or a
            // ladder would stack into a discount neither tier promised.
            int itemKey = c.ItemId!.Value;   // matching above already proved this is set
            if (!bestByItem.TryGetValue(itemKey, out Match? current)
                || effectiveAmount > current.EffectiveAmount)
            {
                bestByItem[itemKey] = new Match(itemKey, c.ApplyType, c.DiscountValue, effectiveAmount);
            }
        }

        if (bestTicket is not null)
        {
            return new Result([bestTicket], bestTicket.EffectiveAmount);
        }

        if (bestByItem.Count == 0)
        {
            return null;
        }

        var matches = bestByItem.Values.OrderBy(m => m.ItemId).ToList();
        return new Result(matches, matches.Sum(m => m.EffectiveAmount));
    }
```

- [x] **Step 4: Do not run tests yet**

The Application project no longer compiles — `DiscountResolver`, `SendOrder` and `ApplyDiscountPolicy` still read the old fields. That is expected and is fixed in Tasks 2-4. Move on.

- [x] **Step 5: Migrate the existing evaluator tests to the new shape**

In `tests/Rpom.Application.Tests/Operations/DiscountEvaluatorTests.cs`, rewrite every assertion that reads a collapsed field. The mapping is mechanical — apply it to all 16 existing tests:

| Old assertion | New assertion |
|---|---|
| `r!.DiscountValue.Should().Be(X)` | `r!.Matches[0].DiscountValue.Should().Be(X)` |
| `r!.ApplyType.Should().Be(X)` | `r!.Matches[0].ApplyType.Should().Be(X)` |
| `r!.MatchedItemId.Should().Be(X)` | `r!.Matches[0].ItemId.Should().Be(X)` |
| `r!.EffectiveDiscountAmount.Should().Be(X)` | unchanged |
| `r.Should().BeNull()` | unchanged |

Example, for the existing `TicketThreshold_PicksHighestValue`:

```csharp
    [Fact]
    public void TicketThreshold_PicksHighestValue()
    {
        var r = DiscountEvaluator.Evaluate(DiscountType.TicketThreshold, null, 1,
            600_000m, 1, [], new[] { T(500_000m, value: 5m), T(600_000m, value: 15m) });
        r!.Matches[0].DiscountValue.Should().Be(15m);
    }
```

- [x] **Step 6: Continue to Task 2**

Do not commit — the build is red until Task 4. The 21 tests in this class (16 migrated + 5 new) are run at the end of Task 4.

---

## Task 2: DiscountResolver returns a percent per item

**Files:**
- Modify: `src/Rpom.Application/Cashier/Pricing/DiscountResolver.cs:20-67`
- Test: `tests/Rpom.Application.Tests/Pricing/DiscountResolverTests.cs`

- [x] **Step 1: Write the failing test**

Append to `tests/Rpom.Application.Tests/Pricing/DiscountResolverTests.cs`, inside the existing class. Add this helper next to the existing `QuantityItem` helper at the top of the class:

```csharp
    private static DiscountResolver.PolicySpec QuantityItems(
        params (int ItemId, decimal Quantity, string ApplyType, decimal Value)[] rows) =>
        new(DiscountType.QuantityItem, DaysOfWeek: null,
            rows.Select(r => new DiscountEvaluator.ConditionSpec(
                null, r.ItemId, r.Quantity, null, r.ApplyType, r.Value)).ToList());
```

Then the tests:

```csharp
    [Fact]
    public void QuantityItem_TwoMatchingItems_EachGetsItsOwnPercent()
    {
        var r = DiscountResolver.Resolve(
            QuantityItems(
                (42, 3m, DiscountApplyType.Percent, 10m),
                (77, 2m, DiscountApplyType.Percent, 20m)),
            today: 1, ticketSubtotal: 505_000m, ticketAreaId: 1,
            buckets: new[]
            {
                new DiscountEvaluator.ItemBucket(42, 3m, 90_000m),
                new DiscountEvaluator.ItemBucket(77, 2m, 400_000m),
            });

        r.Applies.Should().BeTrue();
        r.TicketDiscountPercent.Should().Be(0m);
        r.LineDiscountPercentByItem.Should().HaveCount(2);
        r.LineDiscountPercentByItem[42].Should().Be(10m);
        r.LineDiscountPercentByItem[77].Should().Be(20m);
    }

    [Fact]
    public void QuantityItem_FixedAmount_DerivedAgainstThatItemsOwnSubtotal()
    {
        var r = DiscountResolver.Resolve(
            QuantityItems(
                (42, 3m, DiscountApplyType.Fixed, 9_000m),
                (77, 2m, DiscountApplyType.Fixed, 40_000m)),
            today: 1, ticketSubtotal: 490_000m, ticketAreaId: 1,
            buckets: new[]
            {
                new DiscountEvaluator.ItemBucket(42, 3m, 90_000m),
                new DiscountEvaluator.ItemBucket(77, 2m, 400_000m),
            });

        r.LineDiscountPercentByItem[42].Should().BeApproximately(10m, 0.0001m);
        r.LineDiscountPercentByItem[77].Should().BeApproximately(10m, 0.0001m);
    }

    [Fact]
    public void QuantityItem_FixedAboveItemSubtotal_CappedPerItemAt100()
    {
        var r = DiscountResolver.Resolve(
            QuantityItems(
                (42, 3m, DiscountApplyType.Fixed, 500_000m),
                (77, 2m, DiscountApplyType.Percent, 20m)),
            today: 1, ticketSubtotal: 490_000m, ticketAreaId: 1,
            buckets: new[]
            {
                new DiscountEvaluator.ItemBucket(42, 3m, 90_000m),
                new DiscountEvaluator.ItemBucket(77, 2m, 400_000m),
            });

        r.LineDiscountPercentByItem[42].Should().Be(100m);
        r.LineDiscountPercentByItem[77].Should().Be(20m);
    }

    [Fact]
    public void TicketThreshold_LeavesTheItemMapEmpty()
    {
        var r = DiscountResolver.Resolve(
            TicketThresholdPercent(200_000m, 10m),
            today: 1, ticketSubtotal: 250_000m, ticketAreaId: 1, buckets: []);

        r.Applies.Should().BeTrue();
        r.TicketDiscountPercent.Should().Be(10m);
        r.LineDiscountPercentByItem.Should().BeEmpty();
    }
```

- [x] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --filter "FullyQualifiedName~DiscountResolverTests"`

Expected: build error — `'Result' does not contain a definition for 'LineDiscountPercentByItem'`.

- [x] **Step 3: Change the resolver**

Replace the `Result` record and the `Resolve` body in `src/Rpom.Application/Cashier/Pricing/DiscountResolver.cs`. `PolicySpec` is unchanged.

```csharp
    public sealed record Result(
        bool Applies,
        decimal TicketDiscountPercent,
        IReadOnlyDictionary<int, decimal> LineDiscountPercentByItem)
    {
        public static readonly Result None =
            new(false, 0m, new Dictionary<int, decimal>());
    }

    public static Result Resolve(
        PolicySpec policy,
        int today,
        decimal ticketSubtotal,
        int ticketAreaId,
        IReadOnlyList<DiscountEvaluator.ItemBucket> buckets)
    {
        DiscountEvaluator.Result? eval = DiscountEvaluator.Evaluate(
            policy.DiscountType, policy.DaysOfWeek, today,
            ticketSubtotal, ticketAreaId, buckets, policy.Conditions);

        if (eval is null)
        {
            return Result.None;
        }

        if (policy.DiscountType == DiscountType.TicketThreshold)
        {
            DiscountEvaluator.Match m = eval.Matches[0];
            decimal percent = m.ApplyType == DiscountApplyType.Percent
                ? m.DiscountValue
                : ticketSubtotal == 0m ? 0m : m.DiscountValue / ticketSubtotal * 100m;

            return new Result(true, Cap(percent), new Dictionary<int, decimal>());
        }

        var byItem = new Dictionary<int, decimal>();
        foreach (DiscountEvaluator.Match m in eval.Matches)
        {
            if (m.ItemId is not { } itemId)
            {
                continue;
            }

            decimal itemSubtotal = buckets
                .Where(b => b.ItemId == itemId)
                .Sum(b => b.TotalLineSubtotal);

            decimal percent = m.ApplyType == DiscountApplyType.Percent
                ? m.DiscountValue
                // A FIXED amount is derived against the item it names, not the whole bill, so two
                // items each carrying their own fixed amount stay independent.
                : itemSubtotal == 0m ? 0m : m.DiscountValue / itemSubtotal * 100m;

            byItem[itemId] = Cap(percent);
        }

        return new Result(true, 0m, byItem);
    }

    private static decimal Cap(decimal percent) => percent > 100m ? 100m : percent;
```

- [x] **Step 4: Migrate the existing resolver tests**

In `tests/Rpom.Application.Tests/Pricing/DiscountResolverTests.cs`, rewrite the assertions on the removed fields across the 7 existing tests:

| Old assertion | New assertion |
|---|---|
| `r.MatchedItemId.Should().BeNull()` | `r.LineDiscountPercentByItem.Should().BeEmpty()` |
| `r.MatchedItemId.Should().Be(42)` | `r.LineDiscountPercentByItem.Should().ContainKey(42)` |
| `r.LineDiscountPercent.Should().Be(X)` | `r.LineDiscountPercentByItem[42].Should().Be(X)` |
| `r.TicketDiscountPercent...` | unchanged |

- [x] **Step 5: Continue to Task 3**

Still red — `TicketRecomputeService` and the two audit strings have not been updated. The 11 tests here (7 migrated + 4 new) run at the end of Task 4.

---

## Task 3: TicketRecomputeService applies every matched item

**Files:**
- Modify: `src/Rpom.Infrastructure/Pricing/TicketRecomputeService.cs:66-77`
- Test: `tests/Rpom.Application.Tests/Cashier/DiscountIntegrationTests.cs`

- [x] **Step 1: Write the failing test**

The class already seeds everything this test needs: `_item1Id` is Phở at 50.000 and `_item2Id` is Bún at 40.000 (both VAT 8%, area service charge 5%), and `OpenAndSendAsync(quantity1, quantity2)` opens a ticket, adds both items and sends the order. Neither policy seeded by `SeedAsync` is auto-apply, so nothing attaches during the send and the manual apply below is free to attach.

Append to `tests/Rpom.Application.Tests/Cashier/DiscountIntegrationTests.cs`:

```csharp
    [Fact]
    public async Task Apply_QuantityItem_TwoMatchingItems_DiscountsBoth()
    {
        // Phở 3 × 50.000 = 150.000 → condition qty>=3 → 10% → 15.000
        // Bún 2 × 40.000 =  80.000 → condition qty>=2 → 20% → 16.000
        // Both conditions live on ONE policy. Before this change only Bún was discounted,
        // because its 16.000 beat Phở's 15.000 and the evaluator kept only the winner.
        var comboId = await SeedTwoItemQuantityPolicyAsync();
        var ticketId = await OpenAndSendAsync(quantity1: 3m, quantity2: 2m);

        var apply = await new ApplyDiscountPolicy.Handler(
                _ctx, Staff(), Clock(), Guard(), TicketRecompute(), Version())
            .Handle(new ApplyDiscountPolicy.Command(ticketId, comboId), CancellationToken.None);
        apply.IsSuccess.Should().BeTrue();

        _ctx.ChangeTracker.Clear();
        var lines = await _ctx.OrderItems.Where(o => o.TicketId == ticketId).ToListAsync();

        lines.Where(l => l.ItemId == _item1Id)
            .Should().OnlyContain(l => l.LineDiscountPercent == 10m);
        lines.Where(l => l.ItemId == _item2Id)
            .Should().OnlyContain(l => l.LineDiscountPercent == 20m);

        var ticket = await _ctx.Tickets.FirstAsync(t => t.Id == ticketId);
        ticket.DiscountAmount.Should().Be(31_000m);   // 15.000 + 16.000
    }
```

Add this helper next to `SeedAutoPolicyAsync` at the bottom of the class:

```csharp
    /// <summary>QUANTITY_ITEM policy naming BOTH seeded items — Phở at 10%, Bún at 20%.</summary>
    private async Task<int> SeedTwoItemQuantityPolicyAsync(bool isAutoApply = false)
    {
        var now = DateTime.UtcNow;
        var policy = new DiscountPolicy
        {
            Code = "COMBO2",
            Name = "Giảm theo món",
            DiscountType = DiscountType.QuantityItem,
            IsAutoApply = isAutoApply,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now,
        };
        policy.Conditions.Add(new DiscountPolicyCondition
        {
            ItemId = _item1Id,
            QuantityThreshold = 3m,
            ApplyType = DiscountApplyType.Percent,
            DiscountValue = 10m,
            DisplayOrder = 1,
            CreatedAt = now,
            UpdatedAt = now,
        });
        policy.Conditions.Add(new DiscountPolicyCondition
        {
            ItemId = _item2Id,
            QuantityThreshold = 2m,
            ApplyType = DiscountApplyType.Percent,
            DiscountValue = 20m,
            DisplayOrder = 2,
            CreatedAt = now,
            UpdatedAt = now,
        });
        _ctx.DiscountPolicies.Add(policy);
        await _ctx.SaveChangesAsync();
        return policy.Id;
    }
```

- [x] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --filter "FullyQualifiedName~Apply_QuantityItem_TwoMatchingItems_DiscountsBoth"`

Expected: FAIL — the Phở lines carry `LineDiscountPercent == 0` and `DiscountAmount` is 16.000, not 31.000, because `TicketRecomputeService` still writes a single entry. (After Tasks 1 and 2 the project does not compile until Step 3 lands, so a build error on `res.MatchedItemId` is this task's expected failure, not a separate problem.)

- [x] **Step 3: Apply the whole map**

In `src/Rpom.Infrastructure/Pricing/TicketRecomputeService.cs`, replace the three-branch block:

```csharp
                if (!res.Applies)
                {
                    ticket.DiscountPolicyId = null;   // no longer qualifies → remove
                }
                else if (res.MatchedItemId is { } matchedId)
                {
                    lineDiscountPercentByItem[matchedId] = res.LineDiscountPercent;
                }
                else
                {
                    ticketDiscountPercent = res.TicketDiscountPercent;
                }
```

with:

```csharp
                if (!res.Applies)
                {
                    ticket.DiscountPolicyId = null;   // no longer qualifies → remove
                }
                else
                {
                    // A QUANTITY_ITEM policy can name several items, so every matched item gets its
                    // own percent; a TICKET_THRESHOLD policy leaves this map empty and fills the
                    // ticket-wide percent instead.
                    ticketDiscountPercent = res.TicketDiscountPercent;
                    foreach ((int itemId, decimal percent) in res.LineDiscountPercentByItem)
                    {
                        lineDiscountPercentByItem[itemId] = percent;
                    }
                }
```

The line that reads the map further down (`lineDiscountPercentByItem.GetValueOrDefault(o.ItemId, 0m)`) is unchanged.

- [x] **Step 4: Continue to Task 4**

Only the two audit strings are left before the solution compiles again.

---

## Task 4: Audit summaries name every discounted item

**Files:**
- Modify: `src/Rpom.Application/Cashier/SendOrder/SendOrder.cs:403`
- Modify: `src/Rpom.Application/Cashier/ApplyDiscountPolicy/ApplyDiscountPolicy.cs:129`

Both lines read `{ApplyType} {DiscountValue}` off a single collapsed match and no longer compile.

- [x] **Step 1: Fix the SendOrder summary**

In `src/Rpom.Application/Cashier/SendOrder/SendOrder.cs`, replace:

```csharp
                Summary = $"Auto discount \"{bestPolicy.Code}\" applied: {bestEval.ApplyType} {bestEval.DiscountValue}"
```

with:

```csharp
                Summary = $"Auto discount \"{bestPolicy.Code}\" applied: "
                          + string.Join(", ", bestEval.Matches.Select(m =>
                              m.ItemId is { } id
                                  ? $"item {id} {m.ApplyType} {m.DiscountValue}"
                                  : $"{m.ApplyType} {m.DiscountValue}"))
```

- [x] **Step 2: Fix the ApplyDiscountPolicy summary**

In `src/Rpom.Application/Cashier/ApplyDiscountPolicy/ApplyDiscountPolicy.cs`, replace:

```csharp
                Summary = $"Discount policy \"{policy.Code}\" applied: {evalResult.ApplyType} {evalResult.DiscountValue}",
```

with:

```csharp
                Summary = $"Discount policy \"{policy.Code}\" applied: "
                          + string.Join(", ", evalResult.Matches.Select(m =>
                              m.ItemId is { } id
                                  ? $"item {id} {m.ApplyType} {m.DiscountValue}"
                                  : $"{m.ApplyType} {m.DiscountValue}")),
```

- [x] **Step 3: Build the solution**

Run: `dotnet build`

Expected: `Build succeeded.` with 0 errors. This is the first green build since Task 1.

- [x] **Step 4: Run every discount test**

Run: `dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --filter "FullyQualifiedName~DiscountEvaluatorTests|FullyQualifiedName~DiscountResolverTests|FullyQualifiedName~DiscountIntegrationTests"`

Expected: PASS — 21 evaluator, 11 resolver, 12 integration. `Apply_FixedAmount_DistributesExactly` is the one to watch: it covers a TICKET_THRESHOLD FIXED policy, which this change must leave untouched.

- [x] **Step 5: Commit Tasks 1-4 together**

```bash
git add src/Rpom.Application/DiscountPolicies/DiscountEvaluator.cs \
        src/Rpom.Application/Cashier/Pricing/DiscountResolver.cs \
        src/Rpom.Infrastructure/Pricing/TicketRecomputeService.cs \
        src/Rpom.Application/Cashier/SendOrder/SendOrder.cs \
        src/Rpom.Application/Cashier/ApplyDiscountPolicy/ApplyDiscountPolicy.cs \
        tests/Rpom.Application.Tests/Operations/DiscountEvaluatorTests.cs \
        tests/Rpom.Application.Tests/Pricing/DiscountResolverTests.cs \
        tests/Rpom.Application.Tests/Cashier/DiscountIntegrationTests.cs
git commit -m "feat(discount): apply a QUANTITY_ITEM policy to every item it names"
```

---

## Task 5: Auto-apply ranks a policy by its total

**Files:**
- Test: `tests/Rpom.Application.Tests/Cashier/DiscountIntegrationTests.cs`

No production code changes. `SendOrder.cs:377-383` already compares `EffectiveDiscountAmount`; Task 1 changed what that number means. This task pins the new ranking so it cannot regress silently.

- [x] **Step 1: Write the test**

Both policies must exist before the send, because `OpenAndSendAsync` runs the auto-apply inside `SendOrder`. `SeedAutoPolicyAsync` already takes the percent, and `SeedTwoItemQuantityPolicyAsync` from Task 3 already takes `isAutoApply`, so no new helper is needed.

Append to `tests/Rpom.Application.Tests/Cashier/DiscountIntegrationTests.cs`:

```csharp
    [Fact]
    public async Task SendOrder_PrefersMultiItemPolicy_WhenItsTotalIsLarger()
    {
        // Two auto policies compete on the same ticket (subtotal 230.000):
        //   COMBO2 (QUANTITY_ITEM): Phở 15.000 + Bún 16.000 = 31.000
        //   AUTO15 at 10%          : 10% of 230.000          = 23.000
        // Ranking on the single best condition scored COMBO2 at 16.000 and picked the bill policy,
        // handing the customer less than the system could give.
        var comboId = await SeedTwoItemQuantityPolicyAsync(isAutoApply: true);
        await SeedAutoPolicyAsync(percent: 10m);

        var ticketId = await OpenAndSendAsync(quantity1: 3m, quantity2: 2m);

        _ctx.ChangeTracker.Clear();
        var ticket = await _ctx.Tickets.FirstAsync(t => t.Id == ticketId);
        ticket.DiscountPolicyId.Should().Be(comboId);
        ticket.DiscountAmount.Should().Be(31_000m);
    }
```

- [x] **Step 2: Run the test**

Run: `dotnet test tests/Rpom.Application.Tests/Rpom.Application.Tests.csproj --filter "FullyQualifiedName~SendOrder_PrefersMultiItemPolicy_WhenItsTotalIsLarger"`

Expected: PASS.

- [x] **Step 3: Commit**

```bash
git add tests/Rpom.Application.Tests/Cashier/DiscountIntegrationTests.cs
git commit -m "test(discount): pin policy ranking to the multi-item total"
```

---

## Task 6: Full suite and documentation

**Files:**
- Modify: `CHANGES.md`
- Modify: `CLAUDE.md` (section 28 area — discount rules)
- Modify: `~/CapstoneProject/docs/07-features/09-discount-policies.md`
- Modify: `~/CapstoneProject/docs/04-specs/Business_Rules.md`

- [x] **Step 1: Run the whole test suite**

Run: `dotnet test`

Expected: PASS. `SetMenuValidator`, pricing and reporting suites must be untouched by this change; if anything outside the discount classes fails, stop and investigate before continuing.

- [x] **Step 2: Update the repo changelog**

Add an entry at the top of `CHANGES.md`, above the most recent dated section:

```markdown
## A QUANTITY_ITEM policy discounts every item it names (2026-09-01)

`DiscountEvaluator` collapsed a policy to one winning condition, so a policy naming three items
discounted only the highest-scoring one and the other conditions were silently unused — no error,
no warning. It now returns the best condition **per ItemId**, and `DiscountResolver` turns that into
a percent per item. `TicketRecomputeService` needed only to copy the map; the line it reads it
through was already keyed by ItemId.

Tiered conditions on the same item still collapse to their best tier — summing them would stack
"buy 3 → 10%" and "buy 5 → 15%" into 25% for a customer who bought 5.

Policy ranking follows: `EffectiveDiscountAmount` is now the sum across matched items, because the
number that picks a policy has to equal the money that policy gives away. A multi-item policy can
therefore now win auto-apply against a TICKET_THRESHOLD policy that previously beat it.

TICKET_THRESHOLD is unchanged end to end, and no stored contract moved: `OrderItem.LineDiscountPercent`
keeps its shape, so print, e-invoice, customer display and reports needed no change.
```

- [x] **Step 3: Update the repo rules**

In `CLAUDE.md` section 28, replace the discount bullet describing single-match behaviour with:

```markdown
- **QUANTITY_ITEM áp cho MỌI món khớp**, mỗi món một `LineDiscountPercent` riêng. Nhiều condition cùng một `ItemId` (bậc thang) thì chỉ lấy bậc cao nhất, KHÔNG cộng dồn.
- `EffectiveDiscountAmount` dùng để xếp hạng policy = **tổng** các món khớp, không phải condition tốt nhất — số dùng để chọn phải bằng số thực trả.
- TICKET_THRESHOLD không đổi: một match, `ItemId = null`, áp cho mọi dòng.
```

- [x] **Step 4: Update the feature doc**

In `~/CapstoneProject/docs/07-features/09-discount-policies.md`, update the section describing QUANTITY_ITEM evaluation to state that every matched item is discounted, that tiers on one item collapse to the best tier, and that policy ranking uses the sum. Add to the Business Rules table in that file:

```markdown
| BR-DP-xx | A QUANTITY_ITEM policy discounts every item whose condition matches, each at its own percent. | **Verified** — `DiscountEvaluator` returns the best match per ItemId |
| BR-DP-xx | Tiered conditions on the same item collapse to the highest-scoring tier; they never stack. | **Verified** — `DiscountEvaluator` groups by ItemId before summing |
| BR-DP-xx | Policies are ranked by the total discount they deliver across all matched items. | **Verified** — `Result.EffectiveDiscountAmount` is the sum of matches |
```

Renumber `BR-DP-xx` to follow the last existing id in that table.

- [x] **Step 5: Update the business rules spec**

In `~/CapstoneProject/docs/04-specs/Business_Rules.md`, find the BR row covering QUANTITY_ITEM discount selection and correct it to describe per-item application. If no such row exists, add one following the numbering of its neighbours.

- [x] **Step 6: Commit**

```bash
git add CHANGES.md CLAUDE.md
git commit -m "docs: record per-item QUANTITY_ITEM discounting"
```

The two files under `~/CapstoneProject/docs/` live in a separate repository with no remote; commit them there separately or leave them staged for the maintainer, per that repo's working habit.

---

## Verification checklist

- [ ] `dotnet build` succeeds with 0 errors
- [ ] `dotnet test` passes in full
- [ ] A ticket with a two-item QUANTITY_ITEM policy shows a discount on both items in `GET /api/cashier/tickets/{id}`
- [ ] A ticket with a TICKET_THRESHOLD policy still discounts every line at one rate
- [ ] Tiered conditions on one item still yield the single best tier
- [ ] Demo seed still produces the same totals (`GIAM_BIA` names one item, so its behaviour cannot change)

---

## Execution notes (2026-09-01)

Implemented on branch `feat/quantity-item-multi-match-discount`, cut from `main`.

**One bug in this plan's own sample code, caught at runtime.** The first draft keyed the winners as
`Dictionary<int?, Match>` and used `null` as the TICKET_THRESHOLD key. `Dictionary` rejects a null
key outright — `ArgumentNullException: Value cannot be null. (Parameter 'key')` — regardless of TKey
being a nullable value type. 15 evaluator tests went red on it. The fix, now reflected in Task 1
above, tracks TICKET_THRESHOLD in a separate `Match? bestTicket` and keeps the dictionary as
`Dictionary<int, Match>`.

**The two integration tests were written after the implementation**, so they were verified backwards:
`res.LineDiscountPercentByItem` was temporarily wrapped in `.Take(1)` to simulate the old
single-match behaviour, and both tests failed (2 failed, 0 passed) before the change was restored.
They do discriminate.
