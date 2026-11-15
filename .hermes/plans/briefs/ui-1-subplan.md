# UI-1 sub-plan — desktop edits a real multi-length stock rack

Brief: `.hermes/plans/briefs/ui-1.md`. Repo `C:/Users/Berke/Desktop/TPNA_V2`, branch `feat/occtsharp`.

Measured start state (I measured, did not trust): `git rev-parse --short HEAD` = **731d831**, whose history
contains `51646ba plans: brief for UI-1` and `b8d6094` as ancestors (`git merge-base --is-ancestor b8d6094 HEAD`
→ true). Working tree is clean apart from untracked `.hermes/plans/` files. Measured baseline:
`TPNA_V2.Desktop.Tests` **37 passed / 37**, `TPNA_V2.Cli.Tests` **89 passed / 89** — matches the brief exactly.

## 0. Two probe results that drive the design

Probed with a throwaway `net10.0` console project in the scratch dir against the real
`TPNA_V2.Domain.csproj` (no repo files touched):

1. **A `default` `ImmutableArray<T>` THROWS on serialize.** `JsonSerializer.Serialize` of a record with
   `ImmutableArray<StockBatch> StockBatches = default` throws
   `InvalidOperationException: This operation cannot be performed on a default instance of ImmutableArray<T>`
   from `IEnumerableDefaultConverter.OnWriteResume`. Because `AppSettingsStore.SaveTo` swallows every
   exception (`AppSettings.cs:138-141`), adding the member without a guard would silently stop saving
   settings **forever** while every test that only checks `Load` still passes. This is the single largest trap
   in this task.
2. **`[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]` fixes it**, and the
   positional record reads/writes `{"LengthMm":6000,"Count":3}` for free (a positional record serialises by
   constructor parameter names). Measured: with the attribute, writing `default` omits the key entirely, a
   legacy file round-trips to a file with **no** `StockBatches` key, `"stockBatches": null` still throws with
   the built-in converter (→ whole settings file resets to defaults), and the built-in converter also writes
   a redundant `"IsUnlimited": false` into every batch.

Consequences, both proven in the probe: I use the `WhenWritingDefault` attribute on the **Application**
record parameter (never on a Domain type) plus one small `JsonConverter<ImmutableArray<StockBatch>>` in
Application that (a) maps `null` to `default` so a hand-edited `"stockBatches": null` cannot wipe the whole
settings file, and (b) writes only `LengthMm`/`Count`. `StockBatch` itself stays attribute-free.

## 1. Types and members, with file:line as they are today

### 1a. `src/TPNA_V2.Application/AppSettings.cs`

| change | anchor today |
|---|---|
| drop the `TODO(gap-3)` paragraph (`AppSettings.cs:20-24`), replace with the rack contract | `AppSettings.cs:15-25` |
| append two optional record params after `CommonCuts` | `AppSettings.cs:36` |
| extend the hand-written `Equals` | `AppSettings.cs:69-81` |
| leave `GetHashCode` semantics but fold the new values in | `AppSettings.cs:83-84` |
| `WriteOptions` / `ReadOptions` gain the batch converter | `AppSettings.cs:94`, `AppSettings.cs:96` |
| normalise a `null` batch array the way `RecentJobs` already is | `AppSettings.cs:113-117` |

New signature:

```csharp
public sealed record AppSettings(
    string PartsDirectory = "",
    string CuttingListPath = "",
    string OutputDirectory = "",
    double StockLengthMm = 6000,
    double StartGapMm = 0,
    double InterPartGapMm = 3,
    double RightClampDeadzoneMm = 0,
    double KerfMm = 0,
    string Strategy = "best-fit",
    bool CommonCuts = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    ImmutableArray<StockBatch> StockBatches = default,
    double RemnantThresholdMm = 300)
```

New type in the same file (Application, **not** Domain):

```csharp
internal sealed class StockBatchArrayConverter : JsonConverter<ImmutableArray<StockBatch>>
```

Registered by `WriteOptions`/`ReadOptions` only. It must NOT be applied to any Domain type: `StockBatch` keeps
its plain positional-record shape.

### 1b. `src/TPNA_V2.Desktop/ViewModels/StockRowViewModel.cs` (new file)

```csharp
public sealed class StockRowViewModel : ObservableObject
{
    private double _lengthMm;
    private int _count = 1;          // the finite count, remembered while unlimited
    private bool _isUnlimited;

    public StockRowViewModel(double lengthMm, int count);   // count == int.MaxValue ⇒ unlimited
    public double LengthMm { get; set; }                     // SetProperty + OnChanged
    public int Count { get; set; }                           // reads int.MaxValue while unlimited
    public bool IsUnlimited { get; set; }                    // SetProperty + OnChanged
    public bool IsFiniteCount => !IsUnlimited;               // for the XAML IsEnabled
    public int EffectiveCount => IsUnlimited ? int.MaxValue : _count;
    public StockBatch ToBatch();                             // new StockBatch(LengthMm, EffectiveCount)
    internal event EventHandler? Changed;                    // hooked by the owner to revalidate
}
```

`ToBatch()` is the only place `int.MaxValue` is decided, so test 4 pins one line.

### 1c. `src/TPNA_V2.Desktop/ViewModels/SetupViewModel.cs`

| change | anchor today |
|---|---|
| fields: `_remnantThresholdMm`, `_stockRows`, `_syncingStockLength` | `SetupViewModel.cs:21-32` |
| read the two new settings members | `SetupViewModel.cs:52-59` |
| keep `StockLengthMm` as a façade over the rows instead of a field | `SetupViewModel.cs:106-120` |
| new `StockRows` (`ObservableCollection<StockRowViewModel>`), `RemnantThresholdMm` | near `SetupViewModel.cs:182-186` |
| `AddStockRowCommand`, `RemoveStockRowCommand` | near `SetupViewModel.cs:218-224` |
| `Snapshot()` forwards the rack | `SetupViewModel.cs:285-298` |
| `BuildOptions()` forwards `StockBatches` + `RemnantThresholdMm` | `SetupViewModel.cs:301-314` |
| `Validate()` gains the rack + remnant rules | `SetupViewModel.cs:316-354` |

No constructor parameter is added: the existing `AppSettings defaults` parameter already carries the rack,
so **`SelfTest.cs:48` does not need to change**. I still render it and read `setup.png` (test 7 / VERIFY).

### 1d. `src/TPNA_V2.Desktop/Views/SetupView.xaml`

- `RowDefinition` count 10 → **11** (`SetupView.xaml:71-82`): one new row 10 for the rack block.
  Rows 0–9 keep their contents.
- Row 3's stock-length `TextBox` (`SetupView.xaml:111-116`) becomes the **Remnant minimum (mm)** field, so the
  legacy length has exactly one editor (row 1 of the rack list) instead of two. Row 3 stays used.
- New row 10 (all three columns): `FieldLabel` "Stock rack", then an `ItemsControl` bound to `StockRows`
  whose `DataTemplate` is length `TextBox` + count `TextBox` + "Unlimited" `CheckBox` + "Remove" `Button`
  (`CommandParameter={Binding}`), bounded `MaxHeight="132"` inside a `ScrollViewer`, then an
  "Add stock length" `Button` bound to `AddStockRowCommand`. Only existing styles, no new packages.
- Zero `PackageReference` added: `TPNA_V2.Desktop.csproj` is untouched.

## 2. Construction sites of every type gaining a member (`grep -c`)

- `new AppSettings(` — **13** total (`grep -rn 'new AppSettings(' --include=*.cs src/ tests/ | wc -l`):
  3 inside `AppSettings.cs` itself (107, 111, 122 — the defaults path), 1 in `Desktop/SelfTest.cs:48`,
  4 in `tests/TPNA_V2.Desktop.Tests` (SettingsPersistenceTests 29/71/120, SetupViewModelTests 12, 129, 180),
  3 in `tests/TPNA_V2.Cli.Tests/AppSettingsStoreTests.cs` (15, 49, 69). All pass named/positional args that stop
  at `CommonCuts`, and both new parameters are **optional at the end**, so **0 call sites need an edit**.
  That is deliberate: it is what keeps old settings *and* old tests compiling and behaving identically.
- `new SetupViewModel(` — **5** (`grep -rn 'new SetupViewModel(' --include=*.cs src/ tests/ | wc -l`):
  `SelfTest.cs:48`, `ShellViewModel.cs:35`, `SettingsPersistenceTests.cs:77`, `SettingsPersistenceTests.cs:102`,
  `SetupViewModelTests.cs:129`. **0 edits** — no constructor parameter is added.
- `PrototypeOptions` / `PrototypeRunner` / `JobSettings` / `StockInventory` — **0 edits**.
- Files touched in total: 3 edits + 1 new view model + 2 test files.

## 3. The documented `StockLengthMm` ↔ rack decision

**Rule: a single unlimited row is not a rack — it is the legacy single-length setting.**

1. `StockRows` is the only editor of stock lengths. `StockLengthMm` becomes a computed façade:
   - exactly one row, `IsUnlimited` ⇒ `StockLengthMm` is **that row's** `LengthMm`;
   - any other shape (several rows, or finite counts) ⇒ `StockLengthMm` is **`rows.Max(LengthMm)`**, which is
     byte-for-byte the rule the CLI already uses at `src/TPNA_V2.Cli/Program.cs:146`
     (`StockLengthMm: batches.IsDefaultOrEmpty ? Number("--stock", 6000) : batches.Max(b => b.LengthMm)`), so a
     desktop job and the equivalent `--stock-batch` command produce the same `PrototypeOptions`.
   - the setter writes the sole unlimited row; on a real rack it is a no-op because nothing binds it
     (documented in the code).
2. `BuildOptions().StockBatches` is **`default`** for the single-unlimited-row shape — not an array containing
   one `int.MaxValue` batch. `PrototypeRunner.cs:28-30` tests `IsDefaultOrEmpty`, so the runner takes the
   `inventory: null` path and `JobSettings` builds `StockInventory.Unlimited(StockLengthMm)` exactly as
   today. This is the byte-identical guarantee, and it is asserted (`StockBatches.IsDefaultOrEmpty`).
3. Any other shape emits a real `ImmutableArray<StockBatch>`, so `PrototypeRunner` builds a
   `StockInventory` and the nester plans against a finite rack.
4. Because of (2) the settings file for a legacy user keeps **no** `stockBatches` key at all, so an older
   build of the app reading the file back sees exactly what it wrote.

## 4. RED tests, in the order I will write them, with literal expected values

### `tests/TPNA_V2.Cli.Tests/AppSettingsStoreTests.cs` (settings/JSON, +4 tests)

1. `An_old_settings_file_without_a_stock_batches_key_loads_with_an_empty_rack`
   JSON on disk contains only `PartsDirectory`, `CuttingListPath`, `OutputDirectory`, `StockLengthMm: 6500`,
   `KerfMm: 1.5`, `Strategy: "ffd"`. Expect `StockLengthMm == 6500`, `KerfMm == 1.5`,
   `Strategy == "ffd"`, `StockBatches.IsDefaultOrEmpty == true`, `RemnantThresholdMm == 300`.
2. `A_rack_round_trips_through_the_settings_file`
   Save a record with `6000×3` and `12000×1`, `RemnantThresholdMm: 450`; load; expect `Length == 2`,
   `[0] == new StockBatch(6000, 3)`, `[1] == new StockBatch(12000, 1)`, `RemnantThresholdMm == 450`. This is
   the test that fails loudest if `default`-array serialisation regresses (load returns `new AppSettings()`
   and `Length` is 0 on a `default` array).
3. `A_legacy_settings_file_is_rewritten_without_a_stock_batches_key`
   Load the old file, save it back, assert the text does **not** contain `"StockBatches"` and reloading still
   yields `StockBatches.IsDefaultOrEmpty` and `StockLengthMm == 6500`.
4. `A_null_stock_batches_key_reads_as_the_legacy_default`
   `{"stockBatches": null, "stockLengthMm": 7000}` ⇒ `StockLengthMm == 7000`, `IsDefaultOrEmpty == true`
   (with the raw built-in converter this throws and the whole file resets to `6000`, so the test bites).

### `tests/TPNA_V2.Desktop.Tests/StockRackTests.cs` (new, 8 tests + 1 theory of 2 cases)

5. `An_old_settings_file_shows_one_unlimited_row_and_keeps_the_default_run_path`
   Load the old-key JSON through `AppSettingsStore.LoadFrom` into the VM. Expect `StockRows.Count == 1`,
   `StockRows[0].LengthMm == 6500`, `StockRows[0].IsUnlimited == true`, and on `BuildOptions()`:
   `StockBatches.IsDefaultOrEmpty == true` **and** `StockLengthMm == 6500` — today's behaviour, preserved.
6. `Two_rows_persist_and_reload_with_the_same_lengths_and_counts`
   VM with rows `6000×3` and `12000` unlimited, `RemnantThresholdMm = 450`; run the command with an injected
   `persist`; reload the file into a fresh VM. Expect `StockRows.Count == 2`, `[0].LengthMm == 6000`,
   `[0].Count == 3`, `[1].LengthMm == 12000`, `[1].IsUnlimited == true`, `RemnantThresholdMm == 450`.
7. `Build_options_carries_a_two_length_rack_and_the_remnant_minimum`
   Rows `6000×3`, `12000×1`; `RemnantThresholdMm = 450`. Expect `StockBatches.Length == 2`,
   `StockBatches[0] == new StockBatch(6000, 3)`, `StockBatches[1] == new StockBatch(12000, 1)`,
   `RemnantThresholdMm == 450`, `StockLengthMm == 12000` (the CLI's max-length rule).
8. `An_unlimited_row_maps_to_int_max_value_not_zero_or_minus_one`
   Rows `6000` unlimited + `12000×2`. Expect `StockBatches[0].Count == int.MaxValue` (2147483647),
   `StockBatches[0].IsUnlimited == true`, and explicitly `!= 0` and `!= -1`.
9. `A_zero_or_negative_row_length_is_rejected` (Theory: `6000×3` plus a bad row of `0`, then `-1`)
   Bad row second, so the legacy first row validates. Expect `IsValid == false`,
   `ValidationMessage == "Stock length (row 2) must be a finite number greater than 0."` (exact string),
   and `RunCommand.CanExecute(null) == false`.
10. `A_zero_count_row_is_rejected`
    Rows `6000×3`, `12000×0`. Expect `ValidationMessage == "Stock count (row 2) must be at least 1 bar, or
    mark the row unlimited."`, `IsValid == false`.
11. `Two_rows_with_the_same_length_are_rejected`
    Rows `6000×3`, `6000×1`. Expect `ValidationMessage == "The rack lists 6000 mm twice; combine them into
    one row."`, `IsValid == false`.
12. `Add_and_remove_change_the_row_count_and_keep_the_legacy_length_consistent`
    Start with one row `6000` unlimited (`StockLengthMm == 6000`). `AddStockRowCommand.Execute(null)` ⇒
    `Count == 2`. Remove the added row ⇒ `Count == 1`, `StockLengthMm == 6000`. Then set the single row's
    length to `7200` ⇒ `StockLengthMm == 7200` and `BuildOptions().StockLengthMm == 7200` with
    `StockBatches.IsDefaultOrEmpty` (the façade follows the row).
13. `Setup_view_renders_a_non_blank_screen_with_the_rack`
    Render `SetupView` on an STA thread at 1200×800 the way `SelfTest.cs:107-134` does; expect
    `pngBytes > 1024`, `nonWhitePixels > 0`, and the visual tree to contain 2 `StockRowViewModel`-bound row
    editors after adding a row. If STA rendering proves impossible from xunit, I will say so instead of
    faking it, and rely on `--selftest` + the inspected `setup.png`.

### Mutation proof (one per new assertion group)

For each, mutate the implementation once, paste the `Failed!` line, restore:
M1 `Equals`/`GetHashCode` ignore `StockBatches` → test 2 must fail;
M2 `BuildOptions` drops `StockBatches` → tests 6/7/8 must fail;
M3 `EffectiveCount => _isUnlimited ? 0 : _count` → test 8 must fail on `2147483647`;
M4 duplicate-length check deleted → test 11 must fail;
M5 count `< 1` check deleted → test 10 must fail;
M6 remove `WhenWritingDefault` → tests 2 and 3 must fail (this is probe finding #1, and it is the mutation that
proves the whole class of "silently never saves" bugs is now covered).

## 5. Cumulative suite totals I expect

| suite | baseline | new | expected |
|---|---|---|---|
| `TPNA_V2.Desktop.Tests` | 37 | 8 tests + 1 theory × 2 cases = **10 cases** (items 5–13, where 9 is a 2-case theory) | **47** |
| `TPNA_V2.Cli.Tests` | 89 | **4** (items 1–4) | **93** |

`Domain.Tests`, `Geometry.ImportTests`, `Recognition.Isolation.Tests`, `Cli.Tests` untouched in behaviour;
`Geometry.IntegrationTests` **not run** (controller owns that gate). `--selftest` must exit 0 with all four
screens `reason: ok`.

## 6. Rollback point

HEAD `731d831` is the rollback point; nothing is committed. To undo: `git checkout -- src/TPNA_V2.Application/AppSettings.cs
src/TPNA_V2.Desktop/ViewModels/SetupViewModel.cs src/TPNA_V2.Desktop/Views/SetupView.xaml` plus
`git clean -f src/TPNA_V2.Desktop/ViewModels/StockRowViewModel.cs tests/TPNA_V2.Desktop.Tests/StockRackTests.cs`
and `git checkout -- tests/TPNA_V2.Cli.Tests/AppSettingsStoreTests.cs`. No generated file, no migration, no
schema version: the settings file is tolerant both ways by construction (no key = old behaviour).

## 7. Risks (as planned, with what actually happened)

1. **Silent save failure** if the `default` `ImmutableArray` reaches the serializer. Mitigated by the
   `WhenWritingDefault` attribute + converter, and pinned by tests 2/3 and mutation M6. Highest severity,
   lowest visibility — this is why the probe came first.
2. **`AppSettings.Equals` is hand-written.** Forgetting the new members makes `Assert.Equal(settings, loaded)`
   pass while the rack is silently dropped. Mitigated by M1 and by asserting the loaded batches directly.
3. **Duplicate-length rule uses exact `double` equality**, matching `StockInventory.cs:52-63`. `6000` and
   `6000.0000001` are therefore different lengths here too — consistent with the domain, documented.
4. **Grid overflow** in the 1200×800 selftest render. Mitigated by a bounded `MaxHeight` + `ScrollViewer` on
   the row list (the page already sits in a `ScrollViewer`), and by actually looking at `setup.png`.
5. **`StockLengthMm` façade recursion** (row change → VM → row). Not needed: the façade getter only reads,
   so there is no write path back into the row. The planned `_syncingStockLength` guard was removed when the
   compiler showed it was never assigned.
6. **Start-gap + clamp validation now compares against the longest bar**, so a short bar that cannot hold
   `StartGap + Clamp` is not rejected at the UI. Deliberate: `JobSettings` only validates against
   `StockLengthMm`, and the CLI behaves the same. I will not invent a stricter rule the domain does not have.
7. **STA render test** (item 13) may not be reproducible from xunit's thread pool. If it is not, I report the
   failure honestly and lean on `--selftest`, per the brief.
8. `RemnantThresholdMm` is a new key in every saved file. An older build ignores it; no migration needed.

## 8. Outcome — what changed against this plan, and why

Measured result: Desktop **48** passed (37 + 11 cases), Cli **103** passed. The Cli figure is **not** 89 + 5:
a concurrent worker is implementing the CL-1 encoding brief in the same tree and added 9 tests of its own.
My own Cli filter (`FullyQualifiedName~AppSettingsStoreTests`) is 8 passed. Domain 170 / Import 76 /
Recognition.Isolation 68 re-measured unchanged; Geometry.IntegrationTests not run.

Deviations from the plan above:

1. **`StockRowViewModel.Count` is now read-only and the screen binds `FiniteCount`.** The plan had one
   settable `Count`. Rendering the screen showed the count box containing a clipped `21474836…` on the
   unlimited row — `int.MaxValue` leaking into a 70 px editor. Split into `FiniteCount` (what the operator
   types, remembered while unlimited) and `Count` (what the domain sees). That added an 11th desktop case.
2. **A 6th Cli test was added** (`Two_settings_that_differ_only_in_the_rack_are_not_equal`) because the
   planned M1 mutation did **not** bite: `Assert.Equal(settings, loaded)` in the round-trip test was already
   satisfied by the individual batch assertions, so deleting the rack from `Equals` went unnoticed. The new
   test makes the `Equals` clauses load-bearing.
3. **`_syncingStockLength` was never needed** — the `StockLengthMm` getter only reads, so no re-entrancy
   exists. The compiler's CS0649 caught it and it was removed rather than kept as dead state.
4. **`SetupViewRenderTests` counts `FrameworkElement.Tag == "stock-row"`**, the same idiom `SelfTest` uses
   for `part`/`track`/`cut-mark`, rather than a bespoke control type.
