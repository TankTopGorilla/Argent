# A2 sub-plan — reject a rack bar whose start gap + clamp leaves no usable span

Author: subagent (A2). Brief: `.hermes/plans/briefs/a2.md`. Repo `C:/Users/Berke/Desktop/TPNA_V2`,
branch `feat/occtsharp`, HEAD `b1768ec` (brief cites `8d493d4`; the only commit on top is the brief
itself, `b1768ec plans: briefs for A2 …` — no product code differs).

Measured baseline (my run, not the brief's numbers):
- `dotnet test tests/TPNA_V2.Domain.Tests -c Release` → `Passed! - Failed: 0, Passed: 170` (`out/a2-logs/base-domain.txt`)
- `dotnet test tests/TPNA_V2.Cli.Tests -c Release` → `Passed! - Failed: 0, Passed: 103` (`out/a2-logs/base-cli.txt`)

## The rule, stated once

A bar of length `L` is usable for a job iff `L − StartGapMm − RightClampDeadzoneMm > 0` — strictly
positive. That is the same inequality the single-length constructor check already applies to
`StockLengthMm` at `src/TPNA_V2.Domain/Jobs.cs:72`, generalised to every bar on the rack. Nothing may
be silently dropped and no part length is consulted: `JobSettings` is built before recognition, so it
honestly cannot know part lengths. The reason string therefore stops at the arithmetic and does not
claim anything about parts.

## Exact changes

### 1. `src/TPNA_V2.Domain/Jobs.cs`

| Where | Change |
|---|---|
| `:1` | add `using System.Globalization;` (number formatting, invariant) |
| `:78-88` (constructor tail) | after the existing field assignments (incl. `Inventory = inventory ?? StockInventory.Unlimited(stockLengthMm)` at `:87`), add one loop over `Inventory.ByLength`; throw `ArgumentException(…, nameof(inventory))` on the first bar where the predicate is false |
| `:94-95` (next to `UsableLengthFor`, unchanged) | new public `bool TryGetUsableLength(double stockLengthMm, out double usableMm, out string? reason)` |
| `:103-107` (`ValidateNonNegative` area) | new private static `FormatMm(double)` → `ToString("0.###", CultureInfo.InvariantCulture)`, mirroring `StockInventory.cs:140` |

Predicate body:

```csharp
public bool TryGetUsableLength(double stockLengthMm, out double usableMm, out string? reason)
{
    usableMm = UsableLengthFor(stockLengthMm);          // L − gap − clamp, same formula as :95
    if (double.IsFinite(usableMm) && usableMm > 0)
    {
        reason = null;
        return true;
    }

    reason = $"a {FormatMm(stockLengthMm)} mm bar cannot be used: start gap {FormatMm(StartGapMm)} mm " +
             $"+ right clamp {FormatMm(RightClampDeadzoneMm)} mm leave {FormatMm(usableMm)} mm of usable length";
    return false;
}
```

Constructor tail:

```csharp
foreach (StockBatch bar in Inventory.ByLength)   // cheapest-to-name (shortest) bar first
{
    if (TryGetUsableLength(bar.LengthMm, out _, out string? reason))
        continue;

    throw new ArgumentException(
        $"{reason} (stock inventory: {Inventory.Describe()}). " +
        "Every bar on the rack must leave a positive usable span after the start gap and the right clamp deadzone.",
        nameof(inventory));
}
```

**Why the existing check at `:72-77` is untouched and runs first.** With no inventory the loop walks the
single default bar `Unlimited(StockLengthMm)`, whose account is the same `L − gap − clamp` that `:72`
just proved `> 0`, so the loop can never fire on the single-length path. Its message text, its
`>= stockLengthMm` boundary and its lack of a `paramName` all stay byte-identical.

### 2. Tests — `tests/TPNA_V2.Domain.Tests/RackUsableSpanTests.cs` (new file)

Not `EndCutSymmetryTests.cs` (other subagent's). RED tests, in write order, with literal expectations:

| # | Test name | Literal expectation (pre-implementation compile is the first RED) |
|---|---|---|
| T1 | `TryGetUsableLength_accepts_a_bar_with_a_positive_span` | `6000 / gap 100 / clamp 500` → `true`, `usableMm == 5400`, `reason == null`; `format` for `usableMm` is exact double `5400` |
| T2 | `TryGetUsableLength_rejects_a_span_of_exactly_zero_and_states_the_arithmetic` | `6000 / 0 / 6000` → `false`, `usableMm == 0`, `reason == "a 6000 mm bar cannot be used: start gap 0 mm + right clamp 6000 mm leave 0 mm of usable length"` (exact `Assert.Equal`) |
| T3 | `TryGetUsableLength_rejects_a_negative_span` | `3000 / 100 / 2800` → `false`, `usableMm == -900`, reason contains `"a 3000 mm bar"` and `"leave -900 mm"` |
| T4 | `A_rack_with_a_bar_that_cannot_hold_the_gap_and_clamp_is_rejected_naming_the_bar` | rack `{12000×1, 6000×1}`, `stockLengthMm: 12000`, gap `0`, clamp `6000` → `ArgumentException` with `ParamName == "inventory"`, message contains `"a 6000 mm bar cannot be used"` and `"1 × 6000 mm, 1 × 12000 mm"` and NOT `"a 12000 mm bar cannot be used"` |
| T5 | `A_rack_where_every_bar_is_usable_is_accepted_and_plans_identically_to_the_single_length` | SQ list (19 instances: 260×2, 1840×2, 1320×4, 1040×2, 960×4, 1760×1, 500×4), gap 3, clamp 0: plain `6000` vs rack `{6000×4}` → same stock count `4`, identical `Shape` string (stock index @ length : instance @ start F6), identical `LeftoverMm` sequence, identical `ConsumedByLength` = `[(6000.0, 4)]` |
| T6 | `The_single_length_path_keeps_its_original_message_and_never_mentions_the_rack` | no inventory, `6000 / 5500 / 0 / 500` → message exactly `"Start gap + right clamp deadzone must leave a positive usable span (got 5500 + 500 >= 6000)."`, and does NOT contain `"stock inventory"`; `ParamName` is `null` (as today) |
| T7 | `Only_the_bar_that_cannot_hold_the_clamp_is_named_in_the_rejection` | rack `{12000×1, 6000×2}` with the same settings as T4 → message names `6000`; asserts the message begins with the short-bar sentence and that the rack is described `2 × 6000 mm, 1 × 12000 mm` |

Cumulative suite totals expected: Domain **170 → 177** (+7), Cli **103** unchanged (no CLI test file is
mine to edit; the CLI is proved end-to-end in VERIFY instead). Geometry.Integration untouched.

### 3. Mutation proof (after GREEN)

- M1: `usableMm > 0` → `usableMm > double.NegativeInfinity` in `TryGetUsableLength` → T2, T3, T4 must fail.
- M2: `usableMm > 0` → `usableMm >= 0` → T2 and T4 must fail (only the exactly-zero boundary test bites).
- Restore, re-run, paste `Passed!` again.

## Rollback point

`git stash` / `git checkout -- src/TPNA_V2.Domain/Jobs.cs tests/TPNA_V2.Domain.Tests/RackUsableSpanTests.cs`
(NEW file: delete it). HEAD `b1768ec` is untouched; nothing else is modified. No commit.

## Risks

1. **A legitimate existing rack may now be rejected.** Every current `JobSettings` call with an
   inventory uses clamp `0` (`StockInventoryTests.Rack` at `:220-226`, `:134-136`), so none is affected.
   `PrototypeRunner` builds settings from operator input; a clamped short bar becomes a hard error by
   design (the brief forbids silently dropping it).
2. **Message churn.** The single-length message is pinned by T6 and by
   `JobSettingsAndToleranceTests.Invalid_settings_are_rejected` (`:67-68`), which only asserts the throw
   type. Both stay green.
3. **Desktop parity.** `SetupViewModel.Validate` (`:508-511`) still checks only the reference length, so
   the Setup screen can still show a green button for a bad rack — but the run now fails at
   `PrototypeRunner.cs:32` before recognition. `src/TPNA_V2.Desktop` is not mine to edit; a UI pre-check
   is follow-up, not a divergence in the *rule*.
4. **The brief's literal bad-rack CLI command leaves a positive span.** `--stock-batch 6000x1 --clamp 5500`
   → `6000 − 0 − 5500 = 500 mm > 0`, so under the rule the brief itself states (item 5: exactly 0 →
   rejected, strictly positive → accepted) that bar is *usable* and must not be rejected. I will run it
   (pre-fix, to capture the "part does not fit any stock" blaming that A2 is about; post-fix, to show no
   false rejection) and run the genuinely unusable rack `{12000×1, 6000×1} --clamp 6000` → span exactly
   `0` for the short bar, which must fail fast naming it. Reported as a deviation with the arithmetic.
5. **Nester duplication.** `Nester.TryNewTube` (`:216-227`) keeps its own `usableEnd <= StartGapMm` test;
   it is the fit kernel and the brief forbids touching the fit maths. It is the same inequality, and the
   constructor now guarantees it can never be false for a rack it accepted, so the two cannot diverge on
   a constructed job.

## Results (appended after execution)

Baseline measured: Domain **170**, Cli **103** — both match the controller.

| Step | Result |
|---|---|
| RED r1 (constructor rejection + 2 pins, old API) | `Failed! - Failed: 2, Passed: 172, Total: 174` (`out/a2-logs/red1.txt`) |
| RED r2 (new method absent) | `error CS1061: 'JobSettings' does not contain a definition for 'TryGetUsableLength'` ×3 |
| Mutation M1 (`> 0` → `> −∞`) | `Failed! - Failed: 4, Passed: 173, Total: 177` |
| Mutation M2 (`> 0` → `>= 0`) | `Failed! - Failed: 3, Passed: 174, Total: 177` — exactly the zero boundary |
| GREEN Domain (final) | `Passed! - Failed: 0, Passed: 179, Total: 179` |
| GREEN Cli (final) | `Passed! - Failed: 0, Passed: 103, Total: 103` |
| Build | 0 errors; 3 warnings, all pre-existing in files unmodified vs HEAD |

Final line numbers: constructor loop `Jobs.cs:91-105`, `TryGetUsableLength` `Jobs.cs:114-136`,
`FormatMm` `Jobs.cs:150-151`, `using System.Globalization` `Jobs.cs:2`. Tests:
`tests/TPNA_V2.Domain.Tests/RackUsableSpanTests.cs` (9 facts, `:15-174`).

CLI, genuinely unusable rack (`12000x1 + 6000x1`, `--clamp 6000`) — exit 2 in **112 ms**, no output
directory created:
`error: a 6000 mm bar cannot be used: start gap 0 mm + right clamp 6000 mm leave 0 mm of usable length
(stock inventory: 1 × 6000 mm, 1 × 12000 mm). Every bar on the rack must leave a positive usable span
after the start gap and the right clamp deadzone. (Parameter 'inventory')`

CLI, good rack (`6000x4`): `stocks=4 unplaced=0 blocked=0 review=0` (1069 ms), and `plan.json` is
identical to `--stock 6000` except the declared rack count field — 19 placements, same stations.

**Deviation confirmed:** the brief's literal bad-rack command (`--stock-batch 6000x1 --clamp 5500`)
leaves `6000 − 0 − 5500 = 500 mm > 0`, i.e. a *legal* single-length bar, so it still plans and reports
`stocks=1 unplaced=18` with the part-blaming text. It is the single-length path, which item 3 pins
unchanged. The rejection needs a rack with more than one length (or a clamp that meets the bar).

