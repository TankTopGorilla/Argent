# TPNA_V2 — Project Handbook

> Living document. **Every working session appends a dated entry to §11 and updates §12 (Backlog).**
> Keep it factual: what was done, what was verified, what is next. No marketing.

---

## 1. What this is, and where it stands

TPNA_V2 nests profile/tube parts into stock lengths. Input: a folder of STEP/IGES parts plus a
PartTable cutting list. Output: a nesting plan (per-stock placement), and one STEP file per stock
containing the **transformed original part solids** — never a boolean-cut stock.

**Status at `v0.2-step-export` (2026-11-08):** working prototype, end-to-end on real CAD.

| Area | State |
|---|---|
| CAD import + recognition | Working. Rectangular tube + round pipe verified on real fixtures. Sigma rejected by design. Coped pipe times out (bounded). |
| Cross-section grouping | Working, with explicit review outcomes; never silently merges. |
| Nesting (axial length) | Working: interval model, 1e-6 epsilon, 3 strategies, independent validator. |
| Binding / repair | Working: ordered rule chain over measured facts; repair refused when it contradicts the solid. |
| Prototype CLI | Working: `nest` and `export` commands, Markdown + JSON reports. |
| STEP export | Working: one file per stock, canonical stock frame, orientation verified on a 60×40 section. |
| GUI / MCP parity | Not started. |
| Kerf / cut-plane mating | Not modelled; common cuts are a visible Unsupported. |

Tags: `v0.1-nesting-prototype` (kernel + CLI), `v0.2-step-export` (STEP export).

---

## 2. Quick start

```bash
cd C:/Users/Berke/Desktop/TPNA_V2

# build (SDK 10.0.302 building net8.0 targets; do not retarget)
dotnet build TPNA_V2.sln -c Release

# fast suites
dotnet test tests/TPNA_V2.Domain.Tests -c Release
dotnet test tests/TPNA_V2.Cli.Tests -c Release
dotnet test tests/TPNA_V2.Recognition.Isolation.Tests -c Release

# real CAD suite (~30–40 min; run at acceptance, not per change)
dotnet test tests/TPNA_V2.Geometry.IntegrationTests -c Release

# nest a job
dotnet run --project src/TPNA_V2.Cli -c Release -- nest \
  --parts "TestFiles/40x40x4SquareTubeWorkbenchChasisParts/naming/STEP" \
  --cutting-list "TestFiles/40x40x4SquareTubeWorkbenchChasisParts/naming/PartTable 40x40x4.csv" \
  --stock 6000 --gap 3 --strategy best-fit --out out/sq

# export one STEP per stock from the plan
dotnet run --project src/TPNA_V2.Cli -c Release -- export --plan out/sq/plan.json --out out/sq/stocks
```

CLI exit codes: `0` clean, `1` plan produced but review/unplaced/blocked items exist, `2` run failed.
`nest` prints one line: `stocks=N unplaced=N blocked=N review=N report=<path>`.

Useful options: `--start-gap <mm>`, `--clamp <mm>`, `--strategy ffd|best-fit|random`, `--format STEP|IGES`,
`--worker <exe>`, `--timeout <seconds>` (per worker request, default 900), `--common-cuts true` (reports the
affected parts as blocked — common cuts are not implemented).

---

## 3. Architecture

Ten projects. **Dependency rule is the architecture** — do not break it:

```
TPNA_V2.Domain          pure C#, no CAD/native types. All product rules live here.
   ▲                    (InternalsVisibleTo: Recognition.Isolation, Domain.Tests)
   │
TPNA_V2.Recognition.Isolation   parent-facing boundary: wire protocol + validation, DTOs,
   ▲                            IsolatedPartRecognizer, IsolatedExporter, mapping.
   │
   ├── TPNA_V2.Geometry         child-side OCCT work: import, measurement, export writer.
   │        ▲
   │        └── TPNA_V2.Recognition.Worker   child process entry (`--request/--response`,
   │                                          `--export/--response`)
   │
   └── TPNA_V2.Cli              net8.0 host. References Domain + Isolation ONLY.
                                Never references Geometry; never loads OCCT.
```

Tests: `TPNA_V2.Domain.Tests`, `TPNA_V2.Cli.Tests`, `TPNA_V2.Recognition.Isolation.Tests`,
`TPNA_V2.Geometry.IntegrationTests` (real CAD through the worker), `TPNA_V2.TestWorker` (synthetic
child used by isolation tests).

**Data flow**

```
cutting list CSV ─┐
                  ├─► resolve files ─► worker (child) ─► PartObservation
parts folder ─────┘                                        │
                                                           ▼
                            DomainMapper (+ measured length) ─► ImportedPartDefinition
                                                           │
                              BindingDecision (rule chain) ─► placement-ready?
                                                           │
                                    CrossSectionGrouper ─► Job(s)
                                                           │
                                             Nester.Nest ─► NestResult
                                                           │  (NestPlanValidator gates it)
                                                           ▼
                                        report.md + plan.json ─► tpna export ─► stock STEP files
```

The parent never sees an OCCT type. A native fault kills the worker; the parent reports
`WorkerCrashed`/`WorkerTimeout` as an outcome, never as a geometry verdict.

---

## 4. Domain model (`src/TPNA_V2.Domain/`)

| File | Holds |
|---|---|
| `PartIdentity.cs` | `PartDefinitionId`, `PartInstanceId`, `JobId`, `PartEnd` |
| `Profile.cs` | `SectionShape`, `TubeProfileDimensions` / `PipeProfileDimensions`, `MeasuredProfile`, `ProfileCorrection`, `ProfileData` (+ status `Pending/Verified/CannotVerify/VerifiedContradiction`) |
| `EndCuts.cs` | `SquareEndCut`, `SimpleEndCut` (normal-vs-axis), `ComplexEndCut` (regions never collapsed), `ReviewRequiredEndCut` |
| `Parts.cs` | `ImportedPartDefinition` (profile, ends, contour, **`LengthMm`**, `WithProfile`), `PartRequest`, `PartInstance.Expand` |
| `Jobs.cs` | `JobSettings` (stock length, start gap, inter-part gap, right-clamp deadzone, common cuts), `Job` |
| `CrossSection.cs` | `CrossSectionIdentity`, `CrossSectionMatcher` (0.05 mm screen + contour proof), `CrossSectionGrouper` (reviews, never silent merges) |
| `ContourIdentity.cs` | 360-ray outer/inner support widths, canonical `Value`; constructor is `internal` (only the adapter/tests can mint) |
| `ContourEquivalence.cs` | Pairwise contour comparison (0.1 mm working tolerance), `Equivalent` / `MirrorOnly` / `Different` |
| `StockOrientation.cs` | `StockSectionFrame`, `StockOrientationContract` (rectangular stock: wide face up/down) |
| `StockFrame.cs` | `StockFrameBuilder.Build` — measured part → canonical stock frame (used by export) |
| `Nesting.cs` | Result records: `RigidTransform3D`, `Placement` (+`StartXMm`), `StockResult`, `NestResult` |
| `Nesting/AssemblyIntervals.cs` | `LengthMath` (ε = 1e-6), `TubePlan` (window `[start,end]`, `FreeGaps`, `TryFindStart`, `Add`, `WasteMm`) |
| `Nesting/NestingOptions.cs` | `NestStrategy`, `NestingOptions`, `UnplacedPart`, `NestOutcome` |
| `Nesting/Nester.cs` | The constructive kernel |
| `Nesting/NestPlanValidator.cs` | Independent plan validator (bounds, gaps, overlaps, transform rigidity) |
| `Nesting/PlacementTransform.cs` | Nominal stock-frame transform for the plan (identity rotation, `Tx = start`) |
| `Binding/BindingRuleChain.cs` | `BindingFacts` → `BindingDecision` (5 ordered rules, all failures collected) |
| `Binding/ProfileRepair.cs` | `TryApply` — refuses contradictions; refuses shape-family changes |

---

## 5. The nesting kernel — the rules that must not drift

**One-dimensional, axial only.** Parts are final cut lengths; a part is never split. The section is
proven identical to the stock's by grouping, so the only free variable is the axial station.
(A4 `ReversedTransform` is deferred: recognition is order-insensitive about ends; see §12.)

**Usable window is an interval, not a length.** `JobSettings.UsableLengthMm` is the *length* of
`[StartGapMm, RightClampStartMm]`. The kernel and validator work in **absolute stock stations**:

- `new TubePlan(startGap, rightClampStart, interPartGap)` — never `0..usableLength`
- first placement starts at `StartGapMm`; last must end at or before `RightClampStartMm`
- validator checks both bounds explicitly (this was a real defect, fixed in `df8e64d`)

**Gap accounting.** N parts in a tube consume `sum(lengths) + (N-1) * gap`. A gap bounded on both
sides pays a gap on each side. Every comparison uses `LengthMath.EpsilonMm = 1e-6` (TubesT parity).

**Strategies** (`NestStrategy`): `FirstFitDecreasing`, `BestFitDecreasing`, `RandomizedBestFit`
(seeded; attempt 0 is the deterministic best-fit plan, so it is never worse). Adding a variant =
one enum value + one selection arm + tests. No magic strategy ints.

**Determinism.** Same job + same options ⇒ identical plan. Ties break to the earliest station, then
instance id ordinal.

**Validator gates every plan.** `Nester.Build` calls `NestPlanValidator.Validate`; violations throw
rather than returning a plan. The validator re-derives requirements from the job — it must never be
softened to make a plan pass.

**Common cuts are Unsupported, visibly.** `AllowCommonCuts = true` ⇒ `NestOutcome.Unsupported`;
the CLI reports the affected parts as **blocked** with the reason. Never silently ignored.

---

## 6. Recognition, binding and the support matrix

Recognition measures: axis, stations, 360-ray section at 40%/60%, family/dimensions, ends, and the
axial span (the `LengthMm` that drives nesting). The wire carries primitives only; `ContourIdentity`
is minted parent-side from measured arrays.

Binding (`BindingDecision`) is an ordered rule chain over measured facts:
`ProfileMeasured → WallPlausible → ContourEstablished → LengthKnown → EndsClassified`.
All failures are collected. A cutting-list length that disagrees with the measurement by more than
0.5 mm is a **warning**, never a rejection — the measurement is authoritative.

**Measured support (stock 6000, gap 3, 2026-11-08):**

| Fixture | Family | Result |
|---|---|---|
| `40x40x4SquareTubeWorkbenchChasisParts` | RectangularTube 40×40×4 | 4 stocks, 19/19, 80.0 % |
| `45x45x2SquareTubeFrame` | RectangularTube 45×45×2 | 1 stock, 4/4, 28.1 % |
| `60x40x3.2RectangularTubeStairChasisParts` | RectangularTube 60×40×3.2 | 10 stocks (minimum), 12/12, 73.1 % |
| `32x2TubeProfileFrame` P1–P2 | RoundPipe 32×2 | 1 stock, 4/4, 39.0 % |
| `32x2TubeProfileFrame` P3 (coped R16) | RoundPipe 32×2 | **WorkerTimeout** at 300 s → review (bounded, tree killed) |
| `45x45SigmaProfileFrame` | SigmaProfile 45×45 | **MeasurementFailed**: 108/360 rays fit the single-interval model → 4 review |

Evidence file: `out/support-matrix.md`.

---

## 7. STEP export — contract and limits

`tpna export --plan out/job/plan.json --out out/job/stocks` writes `<sanitizedJobId>_<index:000>.step`
per stock. Each file is a compound of **transformed original solids** (no booleans).

**Frame (proven):** axis → +X; measured **thin** section direction → +Z; basis right-handed
(`X × Y = Z`); part's measured minimum station → `StartMm`; section centred on Y/Z.
Consequence: the wide face is horizontal (60×40 exports as Y = 60, Z = 40). Verified on all ten
RECT stocks; a square section could not prove this.

**Verification performed:** exported SQ plan → 4 files / 19 solids, X spans 0→5949; an exported
RECT stock re-imports and measures `4298.227 mm`, same as the source part.

**Limits (stated, not hidden):**
- **Axial orientation is measured-canonical.** The measured axis sign decides which end faces the
  start. A part whose two ends differ may export axially mirrored until a handedness contract exists.
- No kerf, no cut-plane mating, no common cuts.
- `Placement.Transform` in `plan.json` remains **nominal** (identity rotation, `Tx = start`); the
  authoritative export transform is computed worker-side by `PartExporter` from the solid.
- Export is fail-closed: any item failure fails the whole stock; a file is deleted if its solid
  count does not match the placement count.

---

## 8. Invariants (never violate)

1. Native OCCT work stays in the child process. The CLI never references `TPNA_V2.Geometry`.
2. Domain and parent-facing contracts stay free of OCCT/native-loader types.
3. The 0.05 mm tolerance screens **dimensions only** — never clearance, kerf, or planarity.
4. The 0.1 mm contour threshold is a working rule, not an equivalence proof.
5. Filenames and cutting lists are **expectations**, never recognition answers.
6. Every instance is placed, unplaced, or **blocked with a reason** — never silently dropped.
7. `AllowCommonCuts = true` returns a visible Unsupported.
8. A plan that fails `NestPlanValidator` is never returned.
9. Never weaken a test or a tolerance to make a fixture pass.

---

## 9. Testing and timings

| Suite | Count | Runtime | Notes |
|---|---:|---:|---|
| `TPNA_V2.Domain.Tests` | 111 | <1 s | pure rules: intervals, kernel, validator, binding, repair, frame math |
| `TPNA_V2.Cli.Tests` | 12 | <1 s | cutting list, resolver, report, plan reader |
| `TPNA_V2.Recognition.Isolation.Tests` | 59 | ~7 s | protocol + process isolation with a synthetic worker |
| `TPNA_V2.Geometry.IntegrationTests` | 92 | ~33–40 min | real fixtures through the production worker; run at acceptance |

Real-job timings (SQ, 7 parts): ~4 min, dominated by recognition (~1 min/part). That is the known
Phase-2B debt: the OCCT classifier span on IGES.

TDD is mandatory: write the failing test, run it, see it fail, implement, run it, commit.
Never commit a red suite.

---

## 10. Working with subagents (what worked)

- Split the plan into per-phase briefs under `.hermes/plans/briefs/` (full code + exact commands),
  and give each child only its brief path. Do not make a child read a 3,000-line plan.
- Children report self-verified results — **always re-run the suites and read the diff yourself**
  before dispatching the next phase.
- One adversarial reviewer after implementation found two invariant violations the green tests
  missed (0-based stock window; silently dropped grouping reviews). Budget for that review pass.
- When a child reports a deviation, decide whether the brief or the child was wrong, and fix the
  brief/plan text too. Four brief defects were found this way (CS5001 placeholder, culture formatting,
  wrong test arithmetic, PascalCase/camelCase assumption).

---

## 11. Work log

### 2026-11-08 — TubesT adoption, prototype, export

**Planned.** Read `TubesT_Extraction/` (RECOMMENDATIONS/ALGORITHM/RECOGNITION) and the repo. Found:
`Nesting.cs` held only result records; parts had no length in the domain despite the worker measuring
it and putting it on the wire; no application assembly existed. Wrote
`.hermes/plans/2026-11-08_140711-tubesT-adoption-prototype.md` (adopt A1/A2/A3/A5-shape/A8; defer
A4/A6/A9 with reasons) and validated the plan's code by compiling/running it in a scratch copy
(99 tests, including the 4-stock claim).

**Built (11 commits, merged at `0610b50`, tag `v0.1-nesting-prototype`):**
1. `LengthMm` on the definition + `DomainMapper` mapping (`68e798a`, `9977e43`).
2. Interval/remnant model (`5d59597`).
3. Constructive kernel + strategy menu + validator (`6b81c5e`).
4. Strategy/validator coverage, four-stock proof (`6c2394c`).
5. Binding rule chain + verified repair (`c0c9ad8`).
6. Prototype CLI — cutting list, resolver, worker path, report, runner, entry point
   (`4c04e70`, `a8d546b`, `0a3143f`).
7. Review-fix pass: absolute stock window + blocked accounting (`df8e64d`, `7c45002`).

**Verified.** Domain 105, CLI 8, Isolation 59, Geometry 87 (40m 07s). Real runs: SQ 4 stocks/19 parts;
RECT 10 stocks/12 parts; both `unplaced=0 blocked=0 review=0`.

**Fixtures expanded (step 1).** SQ45 1 stock; PIPE P1–P2 1 stock; SIGMA 4 review (108/360 rays);
PIPE P3 coped → WorkerTimeout 300 s → review. `out/support-matrix.md`.

**STEP export (step 2, 3 commits, tag `v0.2-step-export`):**
- `6e64f7c` stock-frame builder + `SectionBasis` (10 tests).
- `e7f374c` worker export: `PartExporter`, export protocol/validator, `IsolatedExporter`, `--export`
  worker mode, real-worker test (2 solids, bbox 0→560, re-import measures 260).
- `5651a35` plan provenance + `tpna export`; SQ export 4 files / 19 solids; old plans rejected with a
  clear message.
- Orientation proof: all 10 RECT stocks export Y = 60.0, Z = 40.0. Export → re-import measures
  4298.227 mm identically.
- Final suites: Domain 111, CLI 12, Isolation 59, Geometry 92 (33m 13s at E2).

---

## 12. Backlog

### Next (ordered by value)

1. **Handedness / axial-orientation contract** — the only known correctness gap in export. Today a
   part whose ends differ may be mirrored. Needs: decide how the cutting list's Left/Right maps to
   the measured axis (or an explicit operator confirmation), then block or flip asymmetric parts.
2. **Kerf + cut-boundary model** — add `KerfMm` (and a minimum offcut) to job settings, consume it per
   boundary, re-validate. Do not let a kerf number masquerade as cut-plane validation.
3. **WPF shell** — thin: folder + CSV + the five settings, run `PrototypeRunner`, show the report
   table, open the output folder. No business logic in the view. A hidden `--selftest` switch is
   mandatory for headless verification.
4. **Performance (Phase 2B)** — recognition dominates (~1 min/part); the bottleneck was located at
   the OCCT classifier span on IGES and never fixed.

### Later / optional

- Shared process harness (`IsolatedExporter` duplicates ~140 lines of `IsolatedPartRecognizer`).
- Per-job definition binding (`PlanDocument`): a hand-edited plan can point a 40×40 stock at a
  60×40 definition's `sourcePath`, because a job carries no definition list. Closing it needs a
  `definitionIds` field on every job in `ReportWriter` — a schema change for a case `tpna nest`
  cannot produce, so the reader only re-checks the geometry it can see.
- `--repair` operator syntax (`ProfileRepair` is implemented and tested but not exposed).
- Incremental re-nest (TubesT stores gap results; not needed yet).
- Reversal/handedness (`ReversedTransform`, A4) once ends carry direction.
- MILP backend (A9) only if optimality is ever required.

### Explicitly not doing

- D2C licensing, `config.ini` strategy override, Delphi idioms (A10).
- BCMP byte format — content model only. Parametric profile library (A6) has no consumer yet.

---

## 13. Pitfalls learned (do not relearn these)

- **An `Exe` project cannot build before `Main` exists** — `CS5001`. Create a placeholder in the same
  task that creates the project, replace it when the real host lands.
- **`UsableLengthMm` is a length, not a station.** Mixing the two puts parts inside the start clearance
  and the validator will certify it. Work in absolute stations everywhere.
- **Every part needs a fate.** Grouping reviews and Unsupported jobs must become `BlockedDefinition`
  entries; otherwise totals say 0 while parts vanish.
- **Culture leaks.** Report tables are invariant; a `{value:F3}` in a message is not. Pin invariant
  formatting in every user-visible number.
- **`write_file` refuses a pre-existing file it has not read** — use `patch` or read first.
- **A running worker locks its own binaries** — build specific projects, never kill a live measurement.
- **`gp_Trsf.SetValues` is row-major with translation in column 4** — read the matrix back after
  building it; a silent transposition mirrors every part and symmetric bounds hide it.
- **Don't trust a plan's arithmetic** — two test expectations and the RECT stock estimate were wrong
  when checked against the real run.

---

## 14. Where things live

| Path | What |
|---|---|
| `src/TPNA_V2.Domain/` | all product rules (see §4) |
| `src/TPNA_V2.Geometry/` | OCCT import, `Recognition/SolidMeasurement.cs`, `Export/PartExporter.cs` |
| `src/TPNA_V2.Recognition.Isolation/` | wire protocols + validation, `IsolatedPartRecognizer`, `IsolatedExporter`, mapping |
| `src/TPNA_V2.Recognition.Worker/` | child process: `--request/--response`, `--export/--response` |
| `src/TPNA_V2.Cli/` | `nest`, `export`, reports, plan reader |
| `tests/` | the four suites + synthetic worker |
| `TestFiles/` | owner's real fixtures + PartTable cutting lists (never edited) |
| `TubesT_Extraction/` | reverse-engineering evidence and the adoption table |
| `docs/` | governing PRD, execution plan, phase reports |
| `.hermes/plans/` | this project's plan, briefing files, execution briefs |
| `out/` | generated reports, plans, exported STEPs (gitignored) |
| `HANDBOOK.md` | this file |
