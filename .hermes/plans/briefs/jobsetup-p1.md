# Brief — Job Setup Phase 1: remove the cutting list entirely

**Repo** `C:/Users/Berke/Desktop/TPNA_V2`, branch `feat/occtsharp`, HEAD `536b5d0`.
Parent plan: `.hermes/plans/2026-11-22_110700-job-setup-import-dialog.md`.
**You own this phase end to end.** Write `.hermes/plans/briefs/jobsetup-p1-subplan.md` BEFORE any edit to
`src/` or `tests/`.

---

## 1. Goal

The `PartTable.csv` must stop being an input to this product. The user's words, which are the whole
justification: *"CSV does not stay. we dont get csv files from solidworks output. I had to prepare them
with ai."*

A shop exports STEP files from SolidWorks. Nobody there is going to hand-author a CSV. So the CSV reader,
its required option, its CLI flag and its binding fact all go, and the **file dialog** (Phase 4) plus
**directory discovery** (this phase) become the only ways a part list arrives.

## 2. Measured blast radius — verified, use these exact files

`grep -rln "CuttingListPath\|CuttingList.Load\|CuttingListRow"` → **81 references across 18 files**:

**Delete with the feature:**
- `src/TPNA_V2.Application/CuttingList.cs` (the reader)
- `src/TPNA_V2.Application/PartFileResolver.cs` (its only caller; replace with directory discovery or delete)
- `tests/TPNA_V2.Cli.Tests/CuttingListTests.cs`
- `tests/TPNA_V2.Cli.Tests/CuttingListFormatTests.cs`

**Migrate (they merely pass a path):**
- `src/TPNA_V2.Application/{PrototypeOptions,PrototypeRunner,AppSettings}.cs`
- `src/TPNA_V2.Cli/Program.cs` (`--cutting-list` at `:16`, `:145`, help text `:240`)
- `src/TPNA_V2.Desktop/{SmokeRun.cs,ViewModels/SetupViewModel.cs}`
- `tests/TPNA_V2.Cli.Tests/{ProgramTests,PrototypeRunnerTests,AppSettingsStoreTests,OpenProfileBindingTests}.cs`
- `tests/TPNA_V2.Desktop.Tests/{PreviewWireTests,RunViewModelTests,SettingsPersistenceTests,SetupViewModelTests,SetupViewRenderTests,StockRackTests}.cs`

**Not yours:** `tests/TPNA_V2.Geometry.IntegrationTests/*` also shell out with `--cutting-list`, but they
are real-CAD suites the controller runs. Note them in your report; do not edit them unless a build forces
it, and if it does, change only the argument list, never an assertion.

## 3. Replacement input contract

The CLI must stay usable as the dev/test harness (the controller and every integration suite drive it).

- `--parts <dir>` — discover `*.step;*.stp`, or `*.igs;*.iges` when `--format IGES`. Sorted ordinal for
  determinism. **This already exists as a directory**; today it is only used together with a CSV. After
  this phase the directory alone defines the part list.
- Every discovered file defaults to **quantity 1**.
- `--qty <stem>=<n>` — repeatable override. `--qty "P1-C channel 80 X 8 x 860=6"`. Value `0` = **skip**
  that part (it stays discovered but is not requested).
- `--cutting-list` must be **REMOVED**, and passing it must fail as an unknown option that NAMES it, so a
  stale script errors loudly instead of silently nesting every part once. Add a test for exactly that.

## 4. What must NOT change

- **`TPNA_V2.Domain` is untouched.** `PartRequest(definition, quantity)` already carries what nesting
  needs (`Parts.cs:110-118`), and `definition.LengthMm` is already MEASURED (`DomainMapper.cs:89`), not
  read from CSV.
- **Placements must not move.** The only CSV-derived value the binding chain used was
  `CuttingListLengthMm`, and that arm is a *warning* only (`BindingRuleChain.cs:97`). Remove the member
  and the arm; assert that placement outcomes are identical.
- **The nesting kernel is untouched.**

## 5. The gate that must be replaced, not weakened

The project has long asserted the square-tube job's `plan.json` is **byte-identical**
(sha256 `f342c1a058d10e70…`). **That gate cannot survive this phase**, because the CSV length was a
warning fact stored in the plan, so removing it necessarily changes the JSON.

Replace it with explicit value assertions — do **not** delete it and do **not** assert the old hash:

```
stocks        = 4
placements    = 19
commonCuts    = 5
remnantMm     = 4474
unplaced = 0, blocked = 0, review = 0
```

Say this plainly in your report and in the code: the hash is retired because the input contract changed,
and the numbers above are what was actually true. Silently loosening a gate is worse than changing it
with a reason.

## 6. Tests

- Delete the two CSV-format suites with the feature (they test a format that no longer exists).
- Migrate each `--cutting-list` invocation to `--parts` + `--qty`.
- **New coverage:**
  1. directory discovery returns the expected file count for a fixture directory;
  2. `--qty <stem>=6` produces 6 requests for that part;
  3. `--qty <stem>=0` skips it entirely (no request);
  4. `--cutting-list` is rejected as unknown and the message names the option;
  5. a job with **no** `--qty` at all nests every discovered part once.
- **Mutation-check** the new discovery path and the `--qty 0` skip: break each and show the red.

## 7. Rules

- **Domain stays pure.** No CAD types, no `ProjectReference`.
- **`TestFiles/` is read-only.**
- **Rebuild the recognition worker** before driving the CLI with real fixtures — it carries its own
  `Geometry.dll`.
- **Redirect long output** to a file; never pipe through `grep`/`tail`.
- Real fixture quantities are known and must be passed explicitly, since the CSV no longer carries them:
  - `U profile - 80x8`: P1=6, P2=2, P3=2, P4=1
  - `L Profile`: P1=1, P2=2, P3=2, P4=6
- Stage explicit paths; **do not commit** — the controller reviews and commits.
- Known pre-existing red, out of scope, do not fix or weaken:
  `IsolatedWorkerRealTests.ProseJunkStepIsHandledInsideTheChildProcessOnly`.

## 8. Report back

1. Sub-plan path, and every place this brief was wrong (with the measurement or `file:line`).
2. The RED line you saw first, then GREEN.
3. Each mutation and which test caught it.
4. Real-fixture runs for **both** U and L: the `--qty` string you used, plus `stocks/placements/review`
   and the SQ numbers (4 / 19 / 5 / 4474).
5. Confirmation that `grep -rn "CuttingList" src/ tests/` returns **nothing**.
6. Anything unverified — mark it **UNVERIFIED**.
