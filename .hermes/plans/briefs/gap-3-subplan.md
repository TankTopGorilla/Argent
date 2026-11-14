# Sub-plan — Gap 3: stock inventory, finite counts, remnants

Brief: `.hermes/plans/briefs/gap-3.md`. Branch `feat/occtsharp`, HEAD `d31ccd4`.
Measured baseline at this HEAD (controller-verified, re-measured here before any edit):

| Artifact | Value |
|---|---|
| Domain suite | `Passed! Failed: 0, Passed: 159, Total: 159` |
| Cli suite | `Passed! Failed: 0, Passed: 78, Total: 78` |
| SQ `plan.json` | `937a08b5a3ec121566df226b74ef880d4b7c46b7d3266d7fbcb2481d4c39fd2f`, `stocks=4 unplaced=0` |
| SQ `report.md` | `e66bf6c358147c96901f63a3d34b8ea08efb725e9e2c4591e26a7812fa9a24d2` |
| SQ per-stock leftovers | 51 / 208 / 65 / 4471 mm (only the last is ≥ a 300 mm reusable threshold) |

Baselines are kept under `scratch/gap3/sq-baseline/` (untracked) for the after-diff.

## 1. Model (Domain, pure — no CAD/OCCT types)

### 1.1 New file `src/TPNA_V2.Domain/StockInventory.cs`

```csharp
public sealed record StockBatch                      // LengthMm finite > 0, Count >= 1
{
    public double LengthMm { get; }
    public int Count { get; }                        // int.MaxValue == unlimited
    public bool IsUnlimited => Count == int.MaxValue;
    public StockBatch(double lengthMm, int count);
}

public sealed record StockInventory                  // ctor takes IEnumerable<StockBatch>;
{                                                    //   ≥1 batch, no duplicate lengths
    public ImmutableArray<StockBatch> Batches { get; }
    public bool IsEmpty => Batches.IsDefaultOrEmpty;
    public bool IsUnlimited => Batches.Length == 1 && Batches[0].IsUnlimited;
    public double LongestMm { get; }
    public static StockInventory Unlimited(double lengthMm);   // batch(lengthMm, int.MaxValue)
    public static StockInventory Of(params StockBatch[] batches);
    public string Describe();          // "4 × 6000 mm, 2 × 12000 mm" | "unlimited × 6000 mm"
    public string DescribeExhausted(); // "4 bars of 6000 mm and 2 of 12000 mm are fully used"
}
```

`DescribeExhausted` is the brief's sentence verbatim: first batch `"N bars of L mm"`, later
`"N of L mm"`, joined `", "` … `" and "`. Lengths use invariant `0.###` (`6000`, `6000.5`).

### 1.2 `src/TPNA_V2.Domain/Jobs.cs`

- `JobSettings` (`:12-78`) gains
  - `:36` `public double RemnantThresholdMm { get; }` — default `300`, documented ("leftover below this is waste, at or above it is a reusable remnant").
  - `:37` `public StockInventory Inventory { get; }` — never null; `null` argument ⇒ `StockInventory.Unlimited(StockLengthMm)`.
  - ctor `:38-44` gains two trailing optional params: `StockInventory? inventory = null, double remnantThresholdMm = 300`. Every existing construction (`stockLengthMm: 6000, …`) is untouched.
  - `:67-71` `RightClampStartMm`/`UsableLengthMm` keep their meaning for the single-length case and become
    `RightClampStartFor(double stockLengthMm)` / `UsableLengthFor(double stockLengthMm)`; the two properties delegate with `StockLengthMm`. Same formula ⇒ bit-identical for one length.
  - validation: threshold finite ≥ 0.

### 1.3 `src/TPNA_V2.Domain/Nesting.cs`

- `StockResult` (`:113-136`) gains trailing optional ctor params:
  `double stockLengthMm = 0, double leftoverMm = 0, double remnantMm = 0, double wasteMm = 0`.
  - `StockLengthMm` — the bar this stock was cut from (0 = unknown, hand-built result).
  - `LeftoverMm` — usable span minus used span (same number today's `wasteMm` carries).
  - `RemnantMm` — `LeftoverMm` when `≥ threshold`, else 0.
  - `WasteMm` — `LeftoverMm − RemnantMm` (below-threshold leftover).
  All 12 existing `new StockResult(i, placements)` sites keep compiling; validator tests unaffected.
- new `public sealed record StockConsumption(double LengthMm, int Count);`
- `NestResult` (`:138-175`) gains `public ImmutableArray<StockConsumption> ConsumedByLength { get; }`,
  computed in the ctor from `Stocks` grouped by `StockLengthMm > 0`. Derived from the stocks
  themselves, so it cannot double count; no ctor signature change.

### 1.4 `src/TPNA_V2.Domain/Nesting/Nester.cs`

- `RunJob` (`:66-158`): `tubes` becomes `List<AllocatedTube>`, `private readonly record struct AllocatedTube(TubePlan Plan, double StockLengthMm)`; a per-batch `int[] remaining` starts at each `StockBatch.Count`.
- Opening (`:98-118`) replaces "always open a new bar":
  1. order batches by `LengthMm` ascending (stable);
  2. build the length-feasible candidates (fresh `TubePlan` for that length, `TryFindStart`);
  3. take the **first feasible candidate that still has count left** — shortest bar first, i.e. the offcut before a new full bar;
  4. decrement `remaining`, append the allocated tube.
  - none feasible at all ⇒ `unplaced` reason
    `"part length {L:F3} mm does not fit any stock: the longest bar is {max} mm (usable span {U:F3} mm)"` (keeps the `does not fit` substring the existing kernel test asserts).
  - feasible but every such batch is exhausted ⇒ `"no stock available: " + inventory.DescribeExhausted()`.
- `Build` (`:213-263`): per-stock `StockLengthMm`, `Leftover = max(0, UsableLengthFor(len) − usedSpan)` where `usedSpan` = sum of lengths + real separations (the exact formula `PrototypeRunner.ToReport` uses today), then `RemnantMm = leftover >= threshold ? leftover : 0`, `WasteMm = leftover − RemnantMm`. `remaining` accounting is cross-checked: total stocks must equal the declared consumption, else `InvalidOperationException`.
- `Score` (`:194-211`): waste per stock uses `UsableLengthFor(stock.StockLengthMm)` when known (identical value for one length).

### 1.5 `src/TPNA_V2.Domain/Nesting/NestPlanValidator.cs`

`:67, :78` use `job.Settings.RightClampStartFor(stock.StockLengthMm)`; falls back to `RightClampStartMm` when the stock's length is unknown (hand-built results). No check weakened.

## 2. Application / CLI / report

- `PrototypeOptions` (`:4-17`): `+ ImmutableArray<StockBatch> StockBatches = default, double RemnantThresholdMm = 300` (trailing optionals; existing `new PrototypeOptions(` sites keep compiling).
- `PrototypeRunner`:
  - `:28-34` build `JobSettings(..., inventory: batches.IsDefaultOrEmpty ? null : new StockInventory(batches), remnantThresholdMm: …)`;
  - `:64-71` `PrototypeRunSettings(..., Inventory, RemnantThresholdMm)`; `StockLengthMm` = longest batch when a batch list was given (keeps `settings.stockLengthMm` meaningful for a multi-length run);
  - `:246-287` projections: `StockRow(..., WasteMm: stock.LeftoverMm, RemnantMm: stock.RemnantMm, StockLengthMm: stock.StockLengthMm)` — the leftover number is unchanged; the classification is now the Domain's, not re-derived here; `JobReport(..., Consumed: outcome.Result.ConsumedByLength)`.
- `PrototypeResult` (`:25`, `:28-33`, `:51-58`, `:61-88`): `StockRow` gains `double? RemnantMm = null` (`null` = producer did not classify ⇒ legacy rendering) + `double StockLengthMm = 0`; `JobReport` gains `ImmutableArray<StockConsumption> Consumed = default`; `PrototypeRunSettings` gains `StockInventory Inventory`-ish optionals (`string InventoryText`, `double RemnantThresholdMm`) resolved to the unlimited default; `PrototypeResult` gains `TotalRemnants`, `TotalRemnantMm`, `TotalBarsByLength`.
- `ReportWriter` (`:24-36`, `:58-76`, `:147-195`, `:232-314`):
  - summary: `- stock inventory: **…**`, `- bars used: **3 × 6000 mm**`, `- remnants: **N pieces, total X mm**`;
  - jobs: `bars consumed: **…**` per job; stock table column header `Stock waste (mm)` → `Stock leftover (mm)` (same numbers);
  - cut schedule: heading names the bar length when known; classified rows print `Remnant …` at/above the threshold and `Waste at the right-hand end: **X mm** — below the 300 mm reusable minimum …` below it; **unclassified rows keep today's exact sentence** (ReportWriterTests `:212`);
  - `plan.json`: `settings.stockInventory: [{lengthMm, count|null}]`, `settings.remnantThresholdMm`; per stock `stockLengthMm`, `leftoverMm` (old `wasteMm` value), `remnantMm`, `wasteMm` (below-threshold only); per job `consumed: [{lengthMm, count}]`; `totals.remnants`, `totals.remnantMm`.
- `HtmlReportWriter` `:113`/`:226-230`: bar length per stock when known, remnant line uses `RemnantMm` when classified (legacy text otherwise).
- `TPNA_V2.Cli/Program.cs`: `--stock-batch <len>x<count>` (repeatable; `count` omitted ⇒ unlimited) and `--remnant-min <mm>` (default 300) in `KnownOptions` (`:12-17`), parsed at `:78-145`, documented at `:160-186`. `--stock-batch` together with `--stock` is a usage error (exit 2), never a silent pick.
- UI (`AppSettings`/`SetupViewModel`): **DEFERRED** — one stock row kept, `TODO(gap-3)` comment added in `AppSettings.cs` and `SetupViewModel.cs` naming `.hermes/plans/briefs/gap-3.md`. The CLI can already express the rack.

## 3. RED tests, in the order they will be written

New `tests/TPNA_V2.Domain.Tests/StockInventoryTests.cs`:

1. `StockBatch_rejects_a_non_positive_length_or_count` (type contract)
2. `StockInventory_Unlimited_is_the_single_unbounded_batch` (`IsUnlimited`, `LongestMm`, `Describe`)
3. `JobSettings_without_an_inventory_is_unlimited_at_its_stock_length`
4. `An_inventory_of_three_6000_bars_places_five_4000_mm_parts_only_three_times` — 3 placed, 2 unplaced, reason starts `no stock available:` and names `3 bars of 6000 mm … fully used`
5. `The_shortest_batch_that_fits_is_consumed_first` — `{6000,2}+{12000,1}`, 4 × 5000 ⇒ stock lengths `[6000, 6000, 12000]`
6. `A_part_longer_than_every_batch_names_the_longest_available_stock`
7. `Unlimited_6000_reproduces_the_single_length_plan_exactly` — same job nested with `inventory: null` vs `Unlimited(6000)`, identical `(index, instance, start)` shape; 4 stocks for the SQ list
8. `A_leftover_at_or_above_the_threshold_is_a_remnant_and_below_it_is_waste` — 400 mm ⇒ `remnantMm 400 / wasteMm 0`; 100 mm ⇒ `0 / 100`
9. `Bars_used_per_length_equal_the_inventory_consumption` — `ConsumedByLength` sums to `Stocks.Length`, equals the grouping, no double count
10. `An_exhausted_inventory_never_opens_a_bar_beyond_the_declared_count` — `{6000,1}` and 3 × 4000 ⇒ 1 stock, 2 unplaced

`tests/TPNA_V2.Cli.Tests/PlanDocumentTests.cs`:

11. `A_plan_with_inventory_and_remnant_keys_still_loads_for_export` — write through `ReportWriter`, load through `PlanDocument.Load`, `ExportService.BuildRequest` — the "prove `tpna export` survives" test.

`tests/TPNA_V2.Cli.Tests/ProgramTests.cs`:

12. `An_invalid_stock_batch_is_a_usage_error` (theory: `6000x`, `0x2`, `6000x0`, `abc`)
13. `Stock_and_stock_batch_together_are_a_usage_error`

`tests/TPNA_V2.Cli.Tests/ReportWriterTests.cs`:

14. `The_report_separates_remnants_from_waste_and_states_the_inventory` — summary lines, per-stock wording, `plan.json` keys.

Expected cumulative totals: **Domain 159 + 10 = 169**, **Cli 78 + 4 = 82**. Anything else is a
reconciliation finding, not a bonus.

## 4. Verification (in this order)

1. `dotnet build TPNA_V2.sln -c Release` → 0 errors.
2. `dotnet test tests/TPNA_V2.Domain.Tests` and `tests/TPNA_V2.Cli.Tests` → the totals above.
3. SQ fixture: `--stock 6000 --gap 3 --kerf 0` → compare to `scratch/gap3/sq-baseline/`: nester-relevant numbers (4 stocks, 19 placed, per-stock placements/start/end/length, leftovers 51/208/65/4471) **must be identical**; diffs must be exactly the new keys and the required report lines. A line-level diff of `plan.json` and `report.md` is attached to the report.
4. Same fixture with `--stock-batch 6000x4` → 0 unplaced (fits in the rack).
5. Same fixture with `--stock-batch 6000x3` → 1 unplaced instance with the `no stock available:` sentence in `report.md`.
6. `tpna export` on the produced plan directory (proves `PlanDocument.Load` ignores the new keys end-to-end).
7. Do **not** run `TPNA_V2.Geometry.IntegrationTests` (controller gate).

## 5. Rollback point

`git stash` / `git checkout -- .` returns to `d31ccd4`; nothing outside `src/`, `tests/`, `scratch/`
and this plan file is touched, and the baseline artefacts in `scratch/gap3/sq-baseline/` are the
reference to re-measure against. Commit is a single commit; no amend, no rebase, no push.

## 6. Risks

- **Byte-identity of the SQ plan.** `wasteMm` changes meaning (leftover → below-threshold waste). Mitigation: keep the old number under the new explicit `leftoverMm` key, prove `leftoverMm`/placements/stocks are unchanged, and enumerate the diff.
- **Report wording for classified stocks.** Unclassified (`RemnantMm == null`) rows keep the old sentence so the existing `ReportWriterTests` assertion at `:212` stays valid; classified rows deliberately change.
- **First-fit vs best-fit interaction.** Batch preference applies only where a bar is opened, never where an open bar is chosen — open-bar search order is untouched, so single-length plans are bit-identical.
- **Validator tightening.** Using the per-stock right-clamp start could reject a plan that passed before *only* if a stock's length differed from `settings.StockLengthMm` — impossible for single-length jobs.
- **`int.MaxValue` arithmetic.** Unlimited batches are never decremented past `MaxValue − 1`; only finite counts are compared against 0 and decremented, so no overflow.

## 7. Scope decision (stated up front)

Domain + nester + CLI + report + plan.json: **done**. Multi-row settings UI: **deferred**, with
`TODO(gap-3)` comments — the brief allows this explicitly.

## 8. As built (added after the work landed — measured, not planned)

- **11 Domain tests, not 10**: the empty/duplicate-rack contract is its own test, so the Domain
  suite went 159 → **170**, not 169. Cli 78 → **89** (1 report, 1 plan-reader, 7 invalid-spec
  theory cases, 1 `--stock`/`--stock-batch` conflict, 1 duplicate length).
- **RED was real for the Domain slice**: 7 behaviour tests failed with the model in place and the
  nester still opening unlimited bars (`Expected: 3, Actual: 5` stocks, `Expected 400, Actual 0`
  remnant, `Expected double[] [6000, 6000, 12000], Actual [0, 0]`, …). The CLI/report tests were
  written after the Application wiring, so they never showed a red bar — stated plainly rather
  than dressed up.
- **`wasteMm` in `plan.json` changed meaning** (leftover → below-threshold waste). The old number
  survives as the new `leftoverMm` key, and `remnantMm + wasteMm == leftoverMm` holds. For the SQ
  fixture the only changed value is stock 4's `wasteMm` 4471 → 0, matched by `remnantMm: 4471`.
- **SQ fixture (unlimited 6000)**: 4 stocks, 19 placed, utilization 0.80 and every placement
  station identical to the pre-change plan. `plan.json` diff = 18 added keys + that one value;
  `report.md` diff = 5 added lines, 4 headings now naming the bar length, 4 lines reclassified
  (3 waste, 1 remnant), 1 column header renamed. New hashes are recorded in the report.
- **Mixed rack measured end to end**: 2 × 6000 + 1 × 12000 plans all 19 parts on 3 bars (one
  fewer than the 4 × 6000 plan), with `consumed: 2 × 6000, 1 × 12000` in `plan.json`.
- **Shortage measured end to end**: 3 × 6000 → `no stock available: 3 bars of 6000 mm are fully
  used`; 1 × 6000 + 1 × 12000 → `no stock available: 1 bar of 6000 mm and 1 of 12000 mm are fully
  used`.
- **`tpna export` proven end to end** on the new plan.json: `stocks=4 written=4 failed=0`.

