# Sub-plan — Job Setup Phase 1: remove the cutting list, add directory discovery + `--qty`

**Repo** `C:/Users/Berke/Desktop/TPNA_V2`, branch `feat/occtsharp`, HEAD `ab126c9` (tracked tree clean).
Parent plan `.hermes/plans/2026-11-22_110700-job-setup-import-dialog.md`; brief `.hermes/plans/briefs/jobsetup-p1.md`.
Written **before** any edit to `src/` or `tests/`.

---

## 0. Measured baseline (not the brief's numbers)

| Claim in brief | Measured at `ab126c9` | Verdict |
|---|---|---|
| HEAD `536b5d0` | `ab126c9` | stale by one commit; harmless |
| 81 refs / 18 files for `CuttingListPath\|CuttingList.Load\|CuttingListRow` | **82 refs / 19 files** (`grep -rn` as written, `.cs`+`.xaml`, no bin/obj) | **brief low by 1 ref / 1 file** — the extra file is `src/TPNA_V2.Desktop/Views/SetupView.xaml` (binds `CuttingListPath`) |
| 2 test files "are about" CSV format | true, but there is a **third**: `tests/TPNA_V2.Cli.Tests/PartFileResolverTests.cs` tests `PartFileResolver`, which the brief itself says must not survive | brief incomplete |
| "The only CSV-derived value the binding chain used was `CuttingListLengthMm`" | **false**: `PrototypeRunner.cs:127-133` also feeds `row.LeftEndCut`/`row.RightEndCut` into `MirrorCandidate`, and `EndCutMirrorWarnings.cs:92-128` cross-checks the measured ends against those cells. That is output (report.md §5 / plan.json warnings), not geometry | **brief wrong — see §1.2** |
| Removing `CuttingListLengthMm` is warning-only | **false**: it is the *only* input to the `BindingRule.LengthUnitSuspect` **failure** rule (`BindingRuleChain.cs:97-109`). With no listed length the rule can never fire | **brief wrong — see §1.3** |
| `--cutting-list` at `:16`, `:145`, help `:240` | exactly `Program.cs:16`, `:145`, `:240` | correct |
| SQ gate `f342c1a0…` hash | never asserted in `src/` or `tests/` — it was a documented manual gate (plans + `out/` logs). Nothing to delete in code; replacement numbers verified present in `out/p5/sq-base/plan.json`, `out/v5-sq/plan.json`, `out/fin3-sq/plan.json` (`stocks 4, commonCuts 5, remnantMm 4474`) | clarified |

Pre-existing RED (do not touch): `IsolatedWorkerRealTests.ProseJunkStepIsHandledInsideTheChildProcessOnly`.

`tests/TPNA_V2.Geometry.IntegrationTests/*` contain **no** `--cutting-list` invocation at `ab126c9`
(`grep -rn '\-\-cutting-list' tests/TPNA_V2.Geometry.*` → nothing; they build `ExportRequest` JSON in
process and drive the worker with `--export` only). So the brief's "they also shell out with
`--cutting-list`" is stale — **no integration-suite argument list needs touching.**

---

## 1. Decisions this phase makes

### 1.1 Discovery contract

New type `src/TPNA_V2.Application/PartDirectory.cs` (replaces `PartFileResolver`):

```
Discover(partsDirectory, format) -> IReadOnlyList<string>   // absolute, ordinal-sorted
```
- extensions: `STEP` → `.step`, `.stp`; `IGES` → `.igs`, `.iges` (case-insensitive).
- recursive (`SearchOption.AllDirectories`), preserving the capability the deleted resolver had
  (`PartFileResolver.cs:22-23` used `AllDirectories` + `OrderBy(... StringComparer.Ordinal)`), and
  because `TestFiles/<group>/STEP/` sits one level under the group folder.
- missing directory → `DirectoryNotFoundException` naming it.
- **zero parts → `InvalidOperationException`** naming the directory and format. A silently empty job
  would otherwise write a 0-stock report and exit 0 — the mirror image of the failure this phase
  is fixing.
- two files with the same stem (e.g. `P1.step` and `P1.stp`) → `InvalidOperationException` naming
  both paths. A stem is the `--qty` key, so an ambiguous stem must be refused, not guessed.

### 1.2 The mirror disclosure loses its CSV cross-check (brief correction)

`MirrorCandidate` (Application) keeps `DefinitionId`, `Quantity`, `LeftEnd`, `RightEnd`, and **drops
`LeftCell`/`RightCell`**. `EndCutMirrorWarnings` keeps the disclosure that does not depend on a list:

> `mirror risk: <id> (N instances): the two ends differ — left: …; right: … — so the exported solid
> may be the axial mirror of the design. Verify the first part against the drawing.`

The three-way "list agrees / agrees only after a swap / matches neither" cross-check, plus
`TryParseCell`/`Matches`/`CellSpec`, goes with the CSV: with no list there is nothing to compare,
and fabricating agreement would be worse than saying less. `EndCutMirrorWarningsTests` loses its
cell-specific cases (`A_part_that_matches_only_after_swapping_says_so`,
`A_cell_that_is_not_a_saw_angle_is_reported_as_unchecked`,
`A_two_angle_cell_matches_a_complex_end`) and keeps the symmetric/asymmetric/order/determinism
cases. **This is a real reduction in operator information and is called out in the report.**

### 1.3 The unit-mismatch rule dies with the CSV (brief correction)

`BindingFacts` loses `CuttingListLengthMm` (8 params, was 9). Consequently:
`BindingRule.LengthUnitSuspect`, `BindingDecision.CuttingListWarningToleranceMm`, `UnitFactors`,
`TryUnitFactor`, and the whole `if (facts.CuttingListLengthMm is > 0) { … }` arm go.
`tests/TPNA_V2.Domain.Tests/BindingUnitMismatchTests.cs` (3 tests, all about the rule) is deleted
with it, as is `BindingRuleTests.A_cutting_list_length_mismatch_is_a_warning_not_a_rejection`.
The gate forces this: `BindingFacts.CuttingListLengthMm` contains the token `CuttingList`.

### 1.4 `DefinitionReport.CuttingListLengthMm` and `PrototypeResult.SourceEncoding` go too

Both are CSV-only and both would fail the grep gate / describe a file that no longer exists.
- `DefinitionReport` drops `CuttingListLengthMm` → `report.md` loses its "Cutting-list length"
  column and `plan.json` loses `cuttingListLengthMm` (this is *why* the byte-identical hash gate
  cannot survive).
- `PrototypeResult.SourceEncoding` (the cutting-list codepage) and its `report.md` bullet and
  `PrototypeRunner` assignment go.

### 1.5 Quantity override

- `PrototypeOptions` gains a **trailing optional** `ImmutableArray<PartQuantity> Quantities = default`.
- `PartQuantity(string Stem, int Quantity)` — a stem keyed exactly as `--qty <stem>=<n>`.
- Pure selection function in `PartDirectory.cs`:
  `Select(IReadOnlyList<string> discoveredPaths, ImmutableArray<PartQuantity> quantities)`
  → ordered `IReadOnlyList<SelectedPart>` with `Id`/`Name` = stem, `Path`, `Quantity`.
  - default quantity 1 for every discovered file;
  - `--qty stem=0` **removes** the part from the returned list (discovered, not requested);
  - a `--qty` stem that matches no discovered file → `ArgumentException` naming the stem (a typo
    must not silently nest 1);
  - the same stem declared twice → `ArgumentException` (two numbers for one part is a trap);
  - negative dead on arrival: `--qty` syntax validates `0..int.MaxValue` in `ParseNest`.

### 1.6 New CLI surface

```
tpna nest --parts <dir> [--qty <stem>=<n>]... [other options unchanged]

Required:
  --parts <dir>            directory searched (recursively) for the STEP/IGES parts; every part
                           discovered is requested once

Optional:
  --qty <stem>=<n>         repeatable. Quantity for one discovered part (stem = file name without
                           extension). 0 skips that part. Default 1.
```
`--cutting-list` is absent from `KnownOptions`. A stale script gets:
`error: unknown option '--cutting-list' (the cutting list was removed; use --parts <dir> and
--qty <stem>=<n>)`, exit 2 — it names the option **and** the replacement, from a small
`RemovedOptions` map, so this is a breadcrumb rather than a supported flag.

### 1.7 Desktop

- `RecentJob`: `(Timestamp, PartsDirectory, StockCount)` — the CSV cell was never used by anything.
  An existing `settings.json` carrying `"CuttingListPath"` still loads (unknown JSON members are
  ignored by `System.Text.Json`); **UNVERIFIED by an added test unless one is cheap — see §5.**
- `SetupViewModel`: drop `_pickCuttingList`, `CuttingListPath`, `BrowseCuttingListCommand`,
  `BrowseCuttingList`, and the `HasPaths` clause; keep everything else identical.
- `ShellViewModel(MainWindow)` lose the `pickCuttingList` delegate.
- `SetupView.xaml`: delete the "Cutting list (.csv)" row and renumber rows 2..11 → 1..10 (and drop
  one `RowDefinition`), so the form does not open with a hole. Subtitle text loses "and cutting list".
- `SmokeRun`: `--smoke <parts> <out> <stock> <gap> <kerf> <commonCuts> [<stem>=<n> ...]`
  (was 7 fixed positionals with `<csv>`); trailing extras are `--qty` specs, which is what makes the
  three real-fixture gate runs reproducible through the desktop code path.

---

## 2. Files

### Deleted (with the feature)
| File | Why |
|---|---|
| `src/TPNA_V2.Application/CuttingList.cs` | the reader |
| `src/TPNA_V2.Application/PartFileResolver.cs` | the cutting-list-specific resolver the brief forbids keeping |
| `tests/TPNA_V2.Cli.Tests/CuttingListTests.cs` | tests the deleted reader |
| `tests/TPNA_V2.Cli.Tests/CuttingListFormatTests.cs` | tests a format that no longer exists |
| `tests/TPNA_V2.Cli.Tests/PartFileResolverTests.cs` | tests the deleted resolver (replaced by `PartDirectoryTests.cs`) |
| `tests/TPNA_V2.Domain.Tests/BindingUnitMismatchTests.cs` | tests a rule whose only input is deleted |

### New
| File | Contents |
|---|---|
| `src/TPNA_V2.Application/PartDirectory.cs` | `PartQuantity`, `SelectedPart`, `Discover`, `Select` |
| `tests/TPNA_V2.Cli.Tests/PartDirectoryTests.cs` | discovery count/order/format/empty/dup-stem + selection qty/0-skip/unknown-stem/duplicate |
| `tests/TPNA_V2.Cli.Tests/PartSelectionWiringTests.cs` | runner-level proof that `PrototypeRunner` uses discovery + quantities + the 0-skip, with a bogus worker (no CAD) |

### Migrated
`src/TPNA_V2.Application/{PrototypeOptions,PrototypeRunner,PrototypeResult,ReportWriter,EndCutMirrorWarnings}.cs`,
`src/TPNA_V2.Domain/Binding/BindingRuleChain.cs`,
`src/TPNA_V2.Cli/Program.cs`,
`src/TPNA_V2.Desktop/{SmokeRun,ShellViewModel,MainWindow.xaml.cs,SelfTest.cs,ViewModels/SetupViewModel.cs,Views/SetupView.xaml}`,
`tests/TPNA_V2.Cli.Tests/{ProgramTests,PrototypeRunnerTests,AppSettingsStoreTests,OpenProfileBindingTests,EndCutMirrorWarningsTests,MirrorWarningWiringTests,ReportWriterTests,HtmlReportWriterTests,PlanDocumentTests}.cs`,
`tests/TPNA_V2.Desktop.Tests/{PreviewWireTests,RunViewModelTests,SettingsPersistenceTests,SetupViewModelTests,SetupViewRenderTests,StockRackTests,ResultsViewModelTests}.cs`,
`tests/TPNA_V2.Domain.Tests/BindingRuleTests.cs`.

---

## 3. RED list (observed before the production change)

Behavioural REDs are written first, against the **current** tree, so they fail on assertions rather
than on a missing type:

1. `ProgramTests.A_stale_cutting_list_flag_is_rejected_as_an_unknown_option_naming_it`
   → asserts `exit 2` + `"unknown option '--cutting-list'"` in stderr. Today the flag is *known*,
   so the message is absent → **RED on assertion**.
2. `ProgramTests.A_quantity_override_is_accepted_by_the_nest_command`
   → `nest --parts <tmp> --qty "P1=2"` asserts stderr does **not** contain `unknown option`.
   Today `--qty` is unknown → **RED on assertion**.
3. `ProgramTests.An_invalid_quantity_spec_is_a_usage_error` (theory: `P1=`, `P1=abc`, `P1=-1`,
   `=2`, `P1`) → today error text is "unknown option '--qty'" not the value message → **RED**.
4. `PartDirectoryTests.*` (7 cases: count, ordinal order, IGES extension set, missing directory,
   zero parts, duplicate stem, selection defaults/override/skip/unknown/duplicate)
   → the type does not exist: the suite fails to **build**. Recorded as the compile RED, then the
   type is written and the same cases go assertion-green. (Report distinguishes compile-RED from
   assertion-RED honestly.)
5. `PartSelectionWiringTests.*` (3 cases: discovery count reaches `Definitions`, `--qty 6` yields
   quantity 6 in the `DefinitionReport`, `--qty 0` yields no definition) → these need
   `PrototypeOptions.Quantities`; written after the type exists but **before** `PrototypeRunner`
   consumes it, so they are assertion-RED while the runner still hard-requires `CuttingListPath`.
   Practical order: implement the type + options member, write these three, run → RED because the
   runner ignores `Quantities` (defaults to 1) → then wire the runner.

Mutation checks (§4) come last, each followed by a restore + green re-run.

---

## 4. Mutations

| # | Mutation | Must be caught by |
|---|---|---|
| M1 | `Discover`: `SearchOption.AllDirectories` → `TopDirectoryOnly` | `PartDirectoryTests.Discovery_finds_every_STEP_file_recorded_by_the_fixture_directory` (count drops) |
| M2 | `Discover`: drop `OrderBy(... Ordinal)` (return enumeration order) | `PartDirectoryTests.Discovery_is_ordinal_sorted…` |
| M3 | `Select`: drop the `Quantity > 0` filter (keep the 0 row) | `PartDirectoryTests.A_zero_quantity_part_is_discovered_but_not_requested` **and** `PartSelectionWiringTests.A_zero_quantity_part_is_not_requested_by_the_runner` (wiring, not just the pure function) |
| M4 | `PrototypeRunner`: ignore `options.Quantities` (`quantity = 1` for every part) | `PartSelectionWiringTests.An_explicit_quantity_reaches_the_definition_report` (wiring mutation) |
| M5 | `Program`: accept `--qty` but never pass it into `PrototypeOptions` | `ProgramTests.A_quantity_override_is_accepted_by_the_nest_command` |
| M6 | `Program`: drop the `RemovedOptions` branch and add `--cutting-list` back to `KnownOptions` | `ProgramTests.A_stale_cutting_list_flag_is_rejected_as_an_unknown_option_naming_it` |
| M7 | `Select`: unknown `--qty` stem silently ignored | `PartDirectoryTests.A_quantity_for_an_undiscovered_part_is_refused_by_name` |

---

## 5. Definition of done

1. `grep -rn "CuttingList" src/ tests/` (also excluding bin/obj) → **nothing**.
2. Every suite green (Domain, Cli, Desktop, Recognition.Isolation, Geometry.ImportTests); the one
   documented pre-existing RED in `IsolatedWorkerRealTests` unchanged. Geometry.IntegrationTests are
   the controller's; touched only if the build demands it, and then only argument lists.
3. Real fixtures, real worker, through `tpna nest`:
   - SQ: `--parts TestFiles/40x40x4…/naming/STEP` with `P1…=2 P2…=2 P3…=4 P4…=2 P5…=4 P6…=1 P7…=4`
     → **stocks 4, placements 19, commonCuts 5, remnantMm 4474, unplaced 0, blocked 0, review 0**,
     exit 0. This **replaces** the retired `plan.json` sha256 gate; the reason is written into the
     gate log and this plan rather than the gate being deleted.
   - U (`P1=6 P2=2 P3=2 P4=1`) and L (`P1=1 P2=2 P3=2 P4=6`): report stocks/placements/review.
4. Mutations M1–M7 each red, then green again.
5. Sub-plan on disk (this file); explicit paths staged; **no commit**.
6. `settings.json` written by the previous build (with `CuttingListPath`) still loads: covered by
   `AppSettingsStoreTests.An_old_settings_json_with_a_cutting_list_key_still_loads` — *only if* the
   token can be spelled without failing gate 1. It cannot (`CuttingListPath` is the literal), so
   this is **UNVERIFIED by test** and reported as such; `System.Text.Json` ignores unknown members
   by default, which is the mechanism, not a measurement.
