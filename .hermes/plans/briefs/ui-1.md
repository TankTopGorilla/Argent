# Brief — UI-1: the desktop cannot edit a multi-length rack

Repo: `C:/Users/Berke/Desktop/TPNA_V2` · branch `feat/occtsharp` · HEAD `b8d6094`
Shell: git-bash on Windows. Native tools (dotnet, git) take `C:/...` paths, not `/c/...`.
Read this brief in full before doing anything.

## MANDATORY FIRST STEP — your own plan

Before you edit ANY file under `src/` or `tests/`, write
`.hermes/plans/briefs/ui-1-subplan.md` containing:

1. the exact types/members you will add or change, each with `file:line`;
2. every construction site of any type you give a new member to, counted (`grep -c`);
3. the RED test names in the order you will write them, with literal expected values;
4. the cumulative suite totals you expect (see "Baseline" below);
5. the rollback point;
6. the risks you see.

Report that path. Do not edit product code before that file exists. A sub-plan that merely restates
this brief is rejected.

## The gap (verified)

The domain, the nester, the CLI (`--stock-batch 6000x4 12000x2`), the reports and `PrototypeOptions`
**all** already support a real multi-length rack with finite counts and reusable remnants. The desktop
Setup screen still edits **one** stock length, an unlimited supply of it. So the single most useful
feature built this week cannot be reached by clicking.

`TODO(gap-3)` marks exactly this in two places:
- `src/TPNA_V2.Application/AppSettings.cs:20-24` — the settings record remembers one `StockLengthMm`
- `src/TPNA_V2.Desktop/ViewModels/SetupViewModel.cs:106-109` — the screen edits one stock length

## What exists already (do not rebuild it)

- `PrototypeOptions` (`src/TPNA_V2.Application/PrototypeOptions.cs:5-22`) **already has**
  `ImmutableArray<StockBatch> StockBatches = default` and `double RemnantThresholdMm = 300`.
- `PrototypeRunner` (`src/TPNA_V2.Application/PrototypeRunner.cs:28-40`) already converts that into a
  `StockInventory` and passes both to `JobSettings`. **Empty/`default` batches mean "unlimited single
  length"**, which is the current desktop behaviour — so the existing default path must keep working
  untouched.
- `StockBatch(LengthMm, Count)` and `StockInventory` live in `src/TPNA_V2.Domain/StockInventory.cs`.
  `Count` is `int.MaxValue` for unlimited. Duplicate lengths and non-positive counts are rejected there.

**Conclusion:** this is a **settings + view-model + XAML** task. Do not touch `Nesting/`, `Nester.cs`,
the reports, or the domain inventory types.

## What to build

### 1. `AppSettings` gains a rack (backward compatible)

Add to the `AppSettings` record:

```csharp
ImmutableArray<StockBatch> StockBatches = default,   // empty = the single-length behaviour
double RemnantThresholdMm = 300,
```

as **optional** parameters (the record already uses defaults + an `init` property for `RecentJobs`; follow
that pattern). Requirements:

- An **old settings file with no `stockBatches` key must still load** and must behave exactly as today
  (one length, unlimited). `AppSettingsStore` must not throw on the missing key — verify how it reads
  and prove it with a test that loads a JSON file containing only the old keys.
- `StockBatch` must round-trip through `System.Text.Json`. Check whether it serialises as you expect
  (a positional record serialises by constructor parameter names); if it does not round-trip, add a
  small DTO rather than changing the domain type. **Do not add JSON attributes to a Domain type.**

### 2. `SetupViewModel` edits a list of stock rows

- A `StockRowViewModel` (or equivalent) with `LengthMm` and `CountMm`-style fields plus an
  `IsUnlimited` flag (unlimited = `int.MaxValue`), and add/remove commands.
- The screen starts from the loaded settings: if `StockBatches` is empty, show **one** row with the
  configured `StockLengthMm` and unlimited, so the first launch looks exactly like today.
- `BuildOptions()` must set `StockBatches` (empty when the user has not changed anything, so the code
  path is byte-identical for old behaviour) and `RemnantThresholdMm`.
- `Snapshot()` must persist the rows.
- Validation: every length finite and `> 0`; every count `>= 1` (or unlimited); no duplicate lengths;
  **and the legacy `StockLengthMm` must stay consistent** — decide and document how `StockLengthMm`
  relates to the list (recommended: it remains the "unlimited single length" value and is only used
  when the list is empty/unedited). State the decision in your sub-plan.

### 3. `SetupView.xaml` — add the rack editor

The settings grid has **exactly 10 `RowDefinition`s (rows 0–9) and all are used**
(`SetupView.xaml:71-82`; rows 8 = Strategy, 9 = Common cuts). You must **add a `RowDefinition`** for
your new block — do not reuse an existing row, and do not let the grid overflow.

- A compact list (ItemsControl/ListBox) of stock rows: length, count/unlimited, remove.
- An "Add stock length" button.
- A "Remnant minimum (mm)" field next to the existing numeric fields.
- Keep the existing visual language: `{StaticResource FieldLabel}`, `FieldBox`, `PrimaryButton`,
  `BrowseButton`, margins `0,0,12,14`. **No new NuGet packages** — the Desktop project has zero
  `PackageReference` and must keep it that way.
- The window must still fit at the current size; if the list can grow, give it a bounded height with a
  scrollbar rather than growing the window.

### 4. `--selftest` must still render every screen (exit 0)

`SelfTest.cs:48` constructs `new SetupViewModel(() => null, () => null, new AppSettings())` and renders
`SetupView`. If you add constructor parameters, **update that call site** and keep the render non-blank.
The self-test is the published artifact's acceptance gate; breaking it blocks release.

## RED first — TDD, no exceptions

Write the failing tests first and paste the real `Failed!` line(s). Minimum set:

1. **Old settings file loads unchanged**: a JSON file with only the pre-existing keys parses, and
   `BuildOptions().StockBatches` is empty (today's behaviour preserved).
2. **Rows round-trip**: settings with two batches persist and reload with the same lengths/counts.
3. **`BuildOptions` carries the rack**: two rows `6000×3` and `12000×1` produce
   `StockBatches.Length == 2` with the right length/count pairs, and `RemnantThresholdMm` reaches the
   options.
4. **Unlimited row** maps to `int.MaxValue`, not to `0` or `-1`.
5. **Validation rejects** a zero/negative length, a count `0`, and two rows with the same length —
   each with a message naming the problem, not a generic failure.
6. **Add/remove commands** change the row count and keep `StockLengthMm` consistent per your documented
   decision.
7. **`--selftest` still renders Setup** and `SetupView` is non-blank after your change.

If a test cannot fail when you break the implementation, it is not a test — say so and rebuild it.
For each new assertion, prove it bites by mutating the implementation once and pasting both results.

## Baseline — measure, do not trust

At HEAD `b8d6094` (controller-run): Domain **170**, Import **76**, Cli **89**, Recognition.Isolation
**68**, Desktop **37**, Geometry.Integration **115** total (114 pass + 1 known pre-existing failure).

**Do NOT run `tests/TPNA_V2.Geometry.IntegrationTests`** — the controller owns that gate.
Run `TPNA_V2.Desktop.Tests` and `TPNA_V2.Cli.Tests` (the settings store lives in Application and is
tested from both). Report your own measured baseline; if it differs from mine, say so instead of
adjusting your numbers.

## VERIFY — run and paste output

```
dotnet build TPNA_V2.sln -c Release                 # 0 errors
dotnet test tests/TPNA_V2.Desktop.Tests -c Release --nologo
dotnet test tests/TPNA_V2.Cli.Tests -c Release --nologo
```

Then render the screens and **look at them**:

```
dotnet run --project src/TPNA_V2.Desktop -c Release -- --selftest
```

Paste the tail (it prints per-screen `png-bytes`, `non-white-pixels`, `reason`). A screen that renders
blank or with `reason != ok` fails this task. If you can, also confirm the stock-row list is visible in
`setup.png` — state what you actually observed, not that it "should" be there.

## Hard constraints

- **No new NuGet packages anywhere** (Desktop has zero; keep it zero).
- **Do not modify `TestFiles/`.**
- Do not touch the nesting kernel, the domain's `StockInventory`, or the report writers.
- Do not change `PrototypeRunner`'s default path when `StockBatches` is empty — that is the
  backward-compatibility guarantee.
- Never pipe a long command through `grep`/`tail`; redirect to a file and read it.
- No `dotnet format`. Format your own hunks by hand.
- Hand-rolled MVVM: there is no MVVM framework. Follow `ObservableObject` / `SetProperty` as the
  existing view models do.
- Do not weaken an existing assertion. `IsolatedWorkerRealTests.ProseJunkStepIsHandledInsideTheChildProcessOnly`
  is a known pre-existing failure — out of scope.
- **Do not commit.** The controller commits after review.

## Final report format

1. Sub-plan path.
2. Changes per file with `file:line`.
3. Your documented `StockLengthMm` ↔ rack decision.
4. RED evidence: the exact `Failed!` line(s), plus the mutation proof for the new assertions.
5. GREEN evidence: exact `Passed!` lines for every suite you ran.
6. The `--selftest` tail, and what you actually saw in `setup.png`.
7. Deviations from this brief and why.
8. Anything you could not verify — say so plainly.
