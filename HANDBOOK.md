# TPNA_V2 — Project Handbook

> Living document. **Every working session appends a dated entry to §11 and updates §12 (Backlog).**
> Keep it factual: what was done, what was verified, what is next. No marketing.

---

## 1. What this is, and where it stands

TPNA_V2 nests profile/tube parts into stock lengths. Input: a folder of STEP/IGES parts plus a
PartTable cutting list. Output: a nesting plan (per-stock placement), and one STEP file per stock
containing the **transformed original part solids** — never a boolean-cut stock.

**Status at `v0.5-desktop` + import robustness (2026-11-09):** working prototype with a desktop app,
end-to-end on real CAD — every tube fixture nests, exports and renders a plan in seconds, and the same
pipeline runs through the WPF UI (headless-verified and published). Imports are now guarded: a
multi-solid file is refused by name, and a 25.4×/1000× length mismatch is blocked as a unit error.
All four repo fixtures nest and export end-to-end; PIPE's mitered/coped stock re-imports as
5 solids with **zero pairwise intersection volume**.

**Branch `feat/occtsharp` (2026-11-11, not merged):** the CAD layer is ported to the
MIT-licensed **OcctSharp 8.0.1** wrapper + OCCT 8.0.1 on **.NET 10**, so the project can be
released without the unlicensed TianTeng wrapper. Fast suites, the full CAD suite and the
published app are verified on the branch; `master` remains the Occt.NET 7.9 / .NET 8
v0.5-desktop fallback. See `docs/occtsharp-migration-status.md` and
`THIRD-PARTY-NOTICES.md`.

| Area | State |
|---|---|
| CAD import + recognition | Working. Parametric face read for prismatic tubes (round/square/rect); a coped pipe measures in ~1 ms; sigma rejected by design (not a tube). Multi-solid files are refused by name (never body-picked); inch STEP/IGES conversion is done by OCCT and pinned by tests. |
| Cross-section grouping | Working, with explicit review outcomes; never silently merges. |
| Nesting (axial length) | Working: interval model, 1e-6 epsilon, 3 strategies, independent validator, **kerf** (`gap + kerf` per boundary), **common cuts** (square/square, one kerf at the shared boundary). |
| Binding / repair | Working: ordered rule chain over measured facts; repair refused when it contradicts the solid. |
| Prototype CLI | Working: `nest` and `export` commands, Markdown + JSON reports. |
| STEP export | Working: one file per stock, canonical stock frame, orientation verified on a 60×40 section. Round pipes use the parametric section. Every placement/stock check uses **edge-sampled true stations**, never `Bnd_Box` (P1's 45° faces make the box report 695.576 for a 682.000 part). |
| Visual plan | Working: `report.html` beside the Markdown — one inline-SVG bar per stock, parts to scale, gap/clamp/waste shaded, review reasons listed. |
| Desktop app | Working: WPF setup → run (phase progress, cancel) → results (native bars, capacity, waste, red shared-cut marker) → export. `--selftest` renders every screen; a published copy runs with the worker beside the exe. |
| MCP parity | Not started. |
| Miter/cope shared cuts | Not modelled (`EndCut` has no handedness); square/square shared cuts work. |
| Cope end profile | Working (2026-11-13): **sampled from the saddle's patch surfaces** (`ProfileKind=BOUNDARY`), never a fitted plane. See the cut-kind table below. |

| Cut kind | State |
|---|---|
| Square end | Working; profile constant, zero clearance. |
| Simple miter | Working; profile solved analytically from the true cut plane. |
| Complex end (two planar regions) | Working; regions carried separately, never collapsed to one angle. |
| **Cope / saddle** | Working (2026-11-13): profile **sampled from the patch surfaces** (`ProfileKind=BOUNDARY`), never a fitted plane. A plane fit landed ~11.5 mm inside the material on P3 and made the whole 32×2 job abort; the derived extent now equals the measured span exactly. |
| Sigma profile | **Not supported** — a sigma profile cannot be laser cut. Recognised and rejected with a named reason. |

Tags: `v0.1-nesting-prototype` (kernel + CLI), `v0.2-step-export` (STEP export),
`v0.3-parametric-visual` (parametric recognition + `report.html`), `v0.4-kerf-common-cuts`,
`v0.5-desktop` (application library + WPF app).

---

## 2. Quick start

```bash
cd C:/Users/Berke/Desktop/TPNA_V2

# build (SDK 10.0.302; on feat/occtsharp every project targets net10.0)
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

# desktop app (WPF)
dotnet run --project src/TPNA_V2.Desktop -c Release
dotnet run --project src/TPNA_V2.Desktop -c Release -- --selftest   # renders every screen, exit 0
dotnet run --project src/TPNA_V2.Desktop -c Release -- --smoke \
  "TestFiles/40x40x4SquareTubeWorkbenchChasisParts/naming/STEP" \
  "TestFiles/40x40x4SquareTubeWorkbenchChasisParts/naming/PartTable 40x40x4.csv" \
  out/ui-smoke 6000 3 0 false                                        # real job, no window
bash tools/publish-desktop.sh                                       # publish/ + publish/worker
```

CLI exit codes: `0` clean, `1` plan produced but review/unplaced/blocked items exist, `2` run failed.
`nest` prints one line: `stocks=N unplaced=N blocked=N review=N report=<path>`.

Useful options: `--start-gap <mm>`, `--clamp <mm>`, `--strategy ffd|best-fit|random`, `--format STEP|IGES`,
`--worker <exe>`, `--timeout <seconds>` (per worker request, default 900), `--kerf <mm>`,
`--common-cuts true` (merge square/square ends into one cut).

---

## 3. Architecture

Seven source projects (plus tests). **Dependency rule is the architecture** — do not break it:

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
   └── TPNA_V2.Application      orchestration: runner, report writers, plan reader, export service.
        ▲                       References Domain + Isolation only. No Geometry types.
        ├── TPNA_V2.Cli         net8.0 host: args, console, exit codes.
        └── TPNA_V2.Desktop     WPF. Calls Application; never Geometry, never OCCT types.
```

Tests: `TPNA_V2.Domain.Tests`, `TPNA_V2.Cli.Tests`, `TPNA_V2.Desktop.Tests`,
`TPNA_V2.Recognition.Isolation.Tests`, `TPNA_V2.Geometry.IntegrationTests` (real CAD through the
worker), `TPNA_V2.TestWorker` (synthetic child used by isolation tests).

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
| `32x2TubeProfileFrame` (P1–P3) | RoundPipe 32×2 | **1 stock, 5/5**, 39.0 % — P3 coped measured 790.569 mm on the parametric path, no timeout |
| `45x45SigmaProfileFrame` | SigmaProfile 45×45 | **MeasurementFailed** by design — not a laser-cut tube profile; dropped from the roadmap |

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
7. `AllowCommonCuts = true` merges square/square ends into one cut; an incompatible end pair is left
   as a normal gap — never a silent merge.
8. A plan that fails `NestPlanValidator` is never returned.
9. Never weaken a test or a tolerance to make a fixture pass.

---

## 9. Testing and timings

| Suite | Count | Runtime | Notes |
|---|---:|---:|---|
| `TPNA_V2.Domain.Tests` | 151 | <1 s | pure rules: intervals, kernel, validator, kerf, common cuts, binding, repair, frame math |
| `TPNA_V2.Cli.Tests` | 51 | <1 s | cutting list, resolver, report, plan reader, export record, worker resolution |
| `TPNA_V2.Desktop.Tests` | 37 | <1 s | MVVM, setup validation, run progress/cancel, results, export, settings |
| `TPNA_V2.Geometry.ImportTests` | 9 | ~2 s | generated inch STEP/IGES, multi-solid refusal, end-profile builder (no fixtures) |
| `TPNA_V2.Recognition.Isolation.Tests` | 68 | ~7 s | protocol + process isolation with a synthetic worker |
| `TPNA_V2.Geometry.IntegrationTests` | 105 | ~40 min | real fixtures through the production worker; P1 profile and mitered/coped export added (full gate pending after Phase A) |

Real-job timings (SQ, 7 definitions / 19 instances): **~2.5 s** since the parametric face read (A6);
the 360-ray scan is now only a fallback. Desktop `--smoke` end-to-end including export: ~3 s.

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

### 2026-11-08 (evening) — fix pass and parametric recognition (A6)

**FIX_PLAN F1–F12** (`FIX_PLAN.md`, commits `5df7fea`…`3ae4fdb`): a failed stock's NaN bbox broke
`export.json` and made every partial batch exit 2 with no reasons; written stocks were never checked
on disk; export ignored the stock length and overlapping parts (1 mm gate against the plan's 1e-6);
STEP files were written non-atomically; the solid count was never re-read; one zero-stock job made a
plan unexportable; the plan reader ignored start gap, clamp and inter-part gap; review was counted in
definitions while everything else counted instances (`out/sigma/report.md` printed "None." beside four
unresolved parts); multi-line worker text broke the tables; `nest --help` exited 2; invalid settings
burned a full recognition run; the nominal transform was not tied to its station.

**Parametric recognition (A6)** (`85964eb`): a probe proved P3's cope is 10 cylinder faces
(R16×8 + R14×2), wall 2.000, length 790.569, readable in 0.27 ms. The reader takes the body axis from
the largest **axial-extent** face group, takes wall radii only from **coaxial** faces (a cope patch's
radius is the mating tube's OD), and keeps the ray scan as fallback. The full PIPE PartTable nests
5/5 with P3 ready; the timeout class is gone. Also fixed the `SurfaceProperties` epsilon binding —
the RECT end-region "areas" were perimeters (265.85/179.53 → 537.84/317.84 mm²).

**Dropped: sigma.** It is a cold-formed profile, not a laser-cut tube; rejection is correct and it is
no longer a roadmap item.

**Throughput (measured):** the same 19-part SQ job now completes in **2.5 s** wall-clock, down from
~4 minutes — roughly 90×, and now import-bound. Recognition performance is no longer a roadmap item;
worker parallelism is unnecessary.

**Visual plan** (`4f47289`, `a6ab8e6`): `report.html` beside the Markdown — one inline-SVG bar per
stock, parts to scale with a 2 px minimum so offcuts stay visible, start-gap/clamp/waste shading,
review/blocked reasons, invariant numbers, escaped text, no JS. Verified by rendering it and reading
the screenshot: 4 bars, 19 segments, legend matching the alternating hues.

### 2026-11-09 — kerf and common cuts (v0.4)

**K1–K8**, commits `007de8f`, `7ecaf7c`, `f408674`, `c54360d`, `0807544`, `7bc77aa`, `1a55396`,
`ec30bf7`, plus the acceptance fix `eb8e94e`.

- **Kerf**: `JobSettings.KerfMm`, separation between separately-cut neighbours = `gap + kerf`; the
  interval kernel pays it in `TryFindStart`/`WasteMm`/`IsValid`.
- **Common cuts**: a deterministic per-stock post-pass (`CommonCutMerger`) merges a boundary when
  the left part's right end and the right part's left end are both `SquareEndCut`; separation becomes
  one kerf and the right-hand part (and everything after it) shifts left by the excess. Each boundary
  is recorded once, on the right-hand placement (`ThisEnd = Left`). Miter/cope shared cuts are refused
  because `EndCut` has no handedness.
- **Surface**: `--kerf`, reports (`report.md`, `plan.json`, `report.html`), and `PlanDocument` all
  enforce the same rule; an old plan without kerf still loads.

**Acceptance (real SQ list, stock 6000, gap 3):** `--kerf 0` reproduces the v0.3 stations exactly
(19/19, 4 stocks); `--kerf 2` enforces 5 mm separations, 4 stocks; `--kerf 2 --common-cuts true`
gives **5 shared boundaries, every one exactly 2 mm**, 4 stocks; export `4/4 written, 19 solids`.
RECT with `--kerf 0` is still 10 stocks/12 placements.

**Bug found at acceptance:** the merger measured each boundary against the already-shifted previous
part, double-counting the accumulated shift; a run of three merged parts produced −1 mm and −7 mm
separations. Fixed in `eb8e94e` by measuring on the original stations, with a four-part regression
test (two-part tests pass even with the bug).

### 2026-11-09 — application library and desktop app (v0.5)

**E-A–E7**, commits `6f1f543`, `f6a8ea7`, `b0916b9`, `9b6e5e6`, `1a3ab87`, `afc18e1`.
- Nine files moved to `TPNA_V2.Application` (Domain + Isolation refs only); `ExportCommand` stays a CLI
  host shell over `ExportService`; `StockBarGeometry` shared with the HTML writer.
- `RunProgress` (five phases), `AppSettings` + recent jobs, a settings store with injected paths.
- **Parity gate:** the extracted CLI produced byte-identical `plan.json` (`6ee485e3…`) and
  `report.md` (`8f8a46d8…`) to `out/sq-kerf0`.

**U1–U10 + fixes**, commits `0f1ce92`, `b3f01ff`, `b6ceaf3`, `2239d38`, `34d3fd9`, `1904ee1`,
`a271d03`, `20f4fbc`, `f923046`, `77e3703`, `5c6efb8`, `b8e60d6`, `752c93e`, `e5e957c`.
- WPF shell (rail + four screens), hand-rolled MVVM, zero packages; `--selftest` renders every screen
  offscreen and asserts 4 bars / 19 part rects / 4 tracks / 1 cut mark.
- `--smoke` runs the real worker + export headlessly; a published copy under `%TEMP%` returns
  `stocks=4 unplaced=0 blocked=0 review=0` and `written=4`.
- Visual defects found by reading the PNGs, not the tests: missing capacity track, invisible shared
  cut, alternating palette that read as a false signal, 6+1 card wrap, white-on-pale disabled button,
  "1 common cuts". All fixed and re-rendered.
- Publishing needed a `ResolveFileToPublish` target for the Occt natives; the app resolves
  `<base>/worker/` first, proven by renaming it (fails with a clear message, no repo fallback).

### 2026-11-09 — import robustness (A/B/C)

Commits `f85fffa`, `ab1f3d8`, `e05caf5`, `81925ac`.

- **Probe first:** OCCT already converts inch STEP (25.4 mm written as `INCH` re-reads 25.400) and inch
  IGES (Global unit flag 1 re-reads 645.16 = 25.4 × 25.4). No scaling layer was added.
- **New fast suite** `TPNA_V2.Geometry.ImportTests` (4 tests, ~2 s): STEP/IGES inch pins, single-solid
  control, and a two-solid refusal.
- **Multi-solid:** `CadImporter` now refuses `solids > 1` before the sewing ladder, with
  `2 solids in the file — one part per file is expected; split the file or export a single body`.
- **Unit mismatch:** `BindingRule.LengthUnitSuspect` blocks placement when measured/list ratio is
  within 0.5 % of 25.4 or 1000 (either direction). No auto-scaling, no generic warning. Domain 132.
- **Acceptance:** SQ `plan.json` byte-identical to `out/sq-kerf0` (`6ee485e3…`), RECT 10 stocks,
  PIPE 1 stock; multi-solid CLI exit 1, `review=1`, the reason in report §1/§3.
- **Two traps found:** `write.step.unit` is rejected until a `STEPControl_Writer` exists (the test
  helper set it too early); and the CLI runs the **worker with its own `Geometry.dll`**, so a green
  in-process test printed the old message until the worker was rebuilt.

### 2026-11-10 — fixture validation on the published app + round-pipe export fix

All four repo fixtures through the **published** desktop worker (copied to a temp dir, no repo fallback).

| Fixture | Nest | Export |
|---|---|---|
| SQ 40×40×4 (7 defs / 19) | 4 stocks, 80.0 % | 4/4, 19 solids |
| RECT 60×40×3.2 | 10 stocks, 73.1 % | 10/10, 12 solids |
| SQ45 45×45×2 | 1 stock | 1/1, 4 solids |
| PIPE 32×2 | 1 stock, 5 parts | **failed** — mitered parts, see below |

- SQ with `--kerf 2 --common-cuts true`: 4 stocks, 80.1 %, **5 shared cuts**, 4/4 exported.
- **Fixed:** PIPE's coped P3 export re-measured its section with the 360-ray classifier (~0.8 s/ray;
  killed at 120 s). `PartExporter` now takes the parametric ROUND section — a round section is
  rotation-invariant, so the scan's only extra output (the angle) is meaningless — and keeps the scan
  for square/rect, where the angle orients the frame. Regression test
  `The_worker_exports_a_coped_round_pipe_without_a_ray_scan_timeout`: RED at 60 s, GREEN in ~1 s.
  Export tests 7/7 · Domain 132 · CLI 51.
- **Corrected 2026-11-10 — the 695.576 "extent" was a `Bnd_Box` artifact.** Dense edge sampling
  (9,624 points) gives z ∈ [−341, +341] = **682.000**, and the volume (122,515.158 / 188.4956 =
  649.96 mean length) agrees. The box followed the untrimmed UV rectangle of the two trimmed 45°
  faces and added 2 × 6.788. Phase A measured the true end profiles: left 0…32, right −32…0
  (both inward), so the station span was already the true extent and the export gate was the only
  bbox user. Fixed in `d56df92`: every placement/stock check now uses edge-sampled stations.
  PIPE exports 1 stock / 5 solids; all pairwise `BRepAlgoAPI_Common` volumes are 0.000000.

### 2026-11-10 — profile-aware validation (Phase B)

Commits `e00d5d2`, `ef63756`.

- `EndProfile` + `EndProfileMath` are pure Domain; profiles ride on `ImportedPartDefinition`; the
  mapper takes PLANAR samples and treats `CONSTANT`/`UNMEASURED` as Constant (the datum plane is the
  maximum material extent, so that fallback can never under-reserve).
- `NestPlanValidator` now checks the stock ends (`start + L.Min`, `start + span + R.Max`) and every
  boundary (`max(R_A − L_B) + (kerf | gap + kerf)`) at all 360 samples.
- **Found and fixed a real hole in the first cut:** a constant side zeroed the term even when the
  other profile protruded. Exact math: `max(0 − L) = −L.Min`, `max(R − 0) = R.Max`. Domain 151.
- Real plans unchanged with the validator live: PIPE `963be33…` and SQ `6ee485e3…` byte-identical.

### 2026-11-13 — cope profiles fixed, sigma retired, ray-fallback stalls found

Commits `0398949`, `77ed715`, `c07c34d`, `8475d2d`, `8458130` (branch `feat/occtsharp`).

- **Cope ends now measured from their patch surfaces**, never a fitted plane. A cope is a saddle
  stitched from `Cylinder` patches; plane-fitting those centroids put the cut plane 11.5 mm inside
  the material at both ends of P3, so the profiles claimed 23 mm of phantom material
  (`span + maxR − minL = 813.587` vs the real `790.569`), the nester reserved clearance that could
  not be paid, and **the whole 32×2 job aborted**. Two fixes, both from the true surface:
  admission (a face localised at an end is a cut candidate even when it cannot be plane-fitted —
  P3 went from 1 of 3 patches to 3 of 3) and measurement (`ProfileKind=BOUNDARY`, sampled from the
  patch surfaces and binned by θ). Result: extent **790.5694 = span exactly**, the job nests
  **5 parts / 1 stock / 1.6 s**, and the exported stock re-imports as **5 solids with pairwise
  intersection volume 0.000000 mm³**.
- **New invariant test** `ExtentIdentityTests`: `span + maxR − minL` must equal the edge-sampled
  span, and a saw-trimmed end must never report material outside its datum. This is the cheapest
  test that separates a real profile from a fitted plane on a non-planar end.
- **Sigma is retired as a product decision** — a sigma profile cannot be laser cut. The 24-ray
  multi-interval probe was unreliable (missed the T-slot on P2), so it is now refused by a
  **face-count topology screen** (`MaxSectionFaces = 64`): sigma's 257 faces / 151 cylinders vs 6–18
  for every supported fixture. Refusal time **190–240 s → ~1 s**, with a named reason.
- **Surface types are not portable between formats.** The same Ø32 pipe is `Cylinder`+`Plane` as
  STEP and `SurfaceOfRevolution`+`BSplineSurface` as IGES — identical normals, identical length.
  Gating on the enum rejected every IGES part from the parametric path and dropped it into the ray
  scan at ~450 ms/ray. The census now classifies by **measurement**: plane by enum *or* flat fit
  (0.05 mm residual); cylinder by radial-normal axis plus the perpendicular distance from a surface
  point to that axis line (`InspectRadius` casts to `Geom_Circle` and throws on a revolution
  surface). **IGES pipe: 240 s → 260 ms**, `ROUND`, `682.000` identical to STEP.
- **Known gap, and it is what still makes the full gate slow:** IGES **square/rect** fixtures
  (18 faces, flat sides as `BSplineSurface`, corners as revolution bands) are still rejected by the
  parametric reader and fall into the ray fallback — measured **28 s and 95 s in `centre-offset`
  alone**. Root cause is architectural: we classify faces, while TubesT classifies the section
  **contour** (`TubesT_Extraction/RECOGNITION.md` §5.1, adoption item A7, never adopted).
  **`TODO.md` P0 covers the fix** via `OcctSharp.TechnicalDrawing.CreateSection` + `CopyPolylines`.
- Fast suites at this point: Domain 151, CLI 52, Isolation 68, Import 9, Desktop 37 — all green.
  All four STEP fixtures nest in 1.2–1.8 s; SQ `plan.json` still `6ee485e3…`.

### 2026-11-14 — section-by-contour recognition (A7), phases A–E

Commits `ad58273`, `aa95ef2`, `e0581f0`, `0298190`, `1a215f7`, `b992c9c`, `05b15fe`, `2f30ce7`.

- **The design defect was the face census.** `ParametricSectionReader` asked *"is this face a
  cylinder?"* — a question whose answer is format-dependent. The same Ø32 pipe is
  `Cylinder`+`Plane` as STEP and `SurfaceOfRevolution`+`BSplineSurface` as IGES. `TubesT_Extraction/
  RECOGNITION.md` §5.1 had already shown TubesT reads a **2D contour polyline** and never a face-type
  census (adoption item A7, ranked candidate #1 and never adopted). Phase A spiked the API
  (`TechnicalDrawing.CreateSection` + `CopyPolylines`) and measured the constants; B built the
  pure math (`SectionContour`), C the CAD bridge (`ContourSectionReader`), D wired it in.
- **Path order is now**: import → **face census** (~1–15 ms, stays first) → **cross-section contour**
  (6–1900 ms) → **face-count screen** → 360-ray fallback. The census keeps first refusal so every
  STEP fixture keeps its exact measured numbers; the cut is confined to parts the census cannot read.
- **What the cut actually delivers** (this is the surprise that mattered): `CreateSection` returns a
  compound of bare **edges** (0 faces, 0 wires) and `CopyPolylines` returns one **open** polyline per
  edge — `DrawingPolyline.Closed` was false on every polyline ever measured, including a 180° arc.
  Loops exist only after endpoint stitching (`SectionContourMath.Stitch`). Winding is equally
  untrustworthy (PIPE arrives both loops CCW, SQ45 and RECT both CW, SIGMA mixed), so orientation is
  normalised from signed area and containment. Dimensions come from **support widths** in the stock
  axis's `(u, v)` frame, not from face geometry: a square tube rolled 30° about its axis measures
  61.5 × 61.5 mm in plain extents but still 45.000 in support width.
- **The contour verdict replaces a face-count special case.** More than two loops *is* the
  multi-interval verdict: sigma measures 6 loops and is refused semantically, where the old code
  needed `MaxSectionFaces = 64` to notice a 257-face shape at all.
- **Gate: 45+ min → 63 s.** Full `TPNA_V2.Geometry.IntegrationTests`: **115 total / 114 passed /
  1 failed** (the pre-existing `ProseJunkStepIsHandledInsideTheChildProcessOnly`, which expects
  `WorkerCrashed` and gets `LoadFailed` — reproduced with the phase D changes stashed before this
  work, out of scope, assertion untouched). Slowest test 12.9 s
  (`ExportWorkerRealTests.The_worker_exports_two_placements_into_one_step_stock`).
- **IGES 45×45×2 job: 1.42 s**, `stocks=1 unplaced=0 blocked=0 review=0`, 28.1 % utilisation. That
  path used to spend **28–95 s in `centre-offset` alone** before a 360-ray sweep. SQ `plan.json` is
  still byte-identical (`6ee485e3…`).
- **A second, independent cause was fixed on the way** (`b992c9c`): the flat-fit fallback in
  `ClassifySurface` (reached only for IGES, whose saw-cut planes arrive as `BSplineSurface`)
  canonicalised the fitted **normal** but stored the offset computed from the **unflipped** normal.
  `Canonical()` flips a normal whose dominant component is negative, so for those faces `(n, d)`
  described a different plane and `TryPlaneSection` read a span containing the part's axial *length*
  instead of the wall — four approved IGES 40×40×4 fixtures measured **2036 × 4636 mm**. Fixed
  inside `TryFlatFit` before `d` is computed; 7 regression cases pin all seven IGES square fixtures.

**Reachability audit (phase E) — what was retired: nothing.** A disposable probe replayed
`PartRecognizer.Observe`'s ladder over all **44** fixture files (`TestFiles/*/naming/{STEP,IGES}`,
both readers forced on every part):

| First stage that ends the part | Files | Verdict |
|---|---:|---|
| 1 — face census accepts | **36** | includes **all four IGES groups** — `b992c9c` fixed the census, so the census, not the cut, reads IGES square/rect now |
| 2 — contour accepts | **0** | the accept branch is unreached by every current fixture |
| 3 — face-count screen (257 > 64) | **8** | sigma, both formats |
| 4 — `HasMultipleMaterialIntervals` reached | **0** | **no fixture reaches the 96-ray probe** |

Both cheap readers agree wherever both accept: worst census-vs-contour delta **6.6E-03 mm** (round
pipe, 31.9934 vs 32.0000 — inside the 0.05 mm dimension screen) and **≤2.8E-14 mm** on every
square/rect. So the contour path is a **live safety net with no current customer**, not dead code:
deleting it would turn a future census refusal on a ≤64-face part into 2 × 360-ray sweeps at up to
450 ms/ray. `MaxSectionFaces` is *more* load-bearing than when it was written (8 of 44 files) and
`HasMultipleMaterialIntervals` is the only cheap refusal left between a refused section and that
scan. `ContourSectionReader.Approximate`/`SamplesPerCurve` are both referenced by the call site;
the `sectionSource=contour` / `method=sectionCut` / `censusReason` evidence tokens are still emitted
and still correct, but are **unobserved in production** until a part reaches stage 2.

**Unverified, and worth saying out loud:** ~~the contour **accept** branch has no committed test.~~
**CLOSED 2026-11-14 (`09cacbc`).** Phase E's audit found that nothing in `tests/` called `TryRead` on a
real solid, and the integration test that once pinned `sectionSource=contour` was relaxed in `2f30ce7`.
`ContourSectionTryReadTests` now pins the CAD half permanently: six cases over real STEP **and** IGES
solids (round pipe, square with R4/R2 fillets, rectangular with unequal axes, sigma refused by loop
count), each requiring the cut to agree with the face census within 0.02 mm. **Mutation-checked** —
degrading `SamplesPerCurve` 64 → 4 makes the Ø32 pipe classify as `RectangularTube` and two cases fail.
Still stale: the comment at `ContourSectionIntegrationTests.cs:255` says "phase E removes the screen
that follows it" — phase E kept the screen deliberately.

**Handoff for the prototype push:** `TODO.md` is now the authoritative list of what separates this from
a workshop tool. The largest verified gap is that **measured end-cut angles never reach the plan or the
report** — the 60×40 stair job carries 54.14°/27.07°/62.93° and a two-region cut, but an operator
reading `report.md` sees only lengths and start stations.

### 2026-11-14 — five workshop-readiness gaps closed (`192737c` … `56ab4ed`)

Five subagent-driven gaps, each with its own sub-plan under `.hermes/plans/briefs/gap-N-subplan.md`,
each verified independently by the controller (re-run suites, own oracle, own probe).

**Gap 1 — cut angles reach the operator (`192737c`).** `EndCut` was measured for every part and then
dropped by `PlacedRow`/`PlanPlacement`. `report.md` §3 is now a per-stock cut schedule
(seq/part/length/left cut/right cut/start/end + remnant) and `report.html` renders the same tables.
`EndCutDto` lives in Application, not Domain, with a stable kind vocabulary
`SQUARE/SIMPLE/COMPLEX/REVIEW_REQUIRED`; an unknown or null end becomes `REVIEW_REQUIRED` naming its
runtime type, never a silent square. **Controller oracle: all 12 end angles on the 60×40 job reproduce
the cutting list to 2 dp, including P6's two-region {35.862, 54.138} end.**

**Gap 4 — square/rect export no longer hangs (`029bfbe`).** Measured: published `--smoke` nested in ~2 s
then sat in the export worker's 360-ray sweep until killed at 300 s; reproduced from the repo build, so
not a stale publish. Root cause `PartExporter.ParametricRoundSection` returned null unless
`Family == "RoundPipe"`, so every square/rect definition paid `SolidMeasurement.ScanSection`.
`SectionProfileAngle` (Domain, pure arithmetic) is now the ONE rule both the classifier and the export
section call. **Result: 300 s timeout → 1.64 s, 4/4 stocks, 19/19 solids, zero ray scans; PIPE 1.42 s /
5 solids unregressed; gate 54 s → 34 s.**

Safety contract worth keeping: a section the reader HAS measured but cannot orient now **fails the
placement by name** (no usable profile / axis-basis mismatch / unknown family) instead of falling into
a multi-minute sweep. `null` is still possible, so the ray path remains the genuine fallback — it is
just no longer reachable for a shape that has a parametric section.

**Gap 2 — real shop cutting lists load (`d31ccd4`).** `CuttingList` demanded six exact headers and `,`
only. Now: EN+TR header aliases (`Adet`/`Uzunluk`/`Sol Kesim`/`Dosya Adı`…), quote-aware `;` detection,
per-field decimal commas (`54,14` → `54.14`), Profile optional, and `TryLoad` reports **every** bad row
in one pass with the customer's own column name. **Controller probe: an independently written Turkish
semicolon decimal-comma file produced a `plan.json` byte-identical to its clean English twin.** Bare
`Kesim` is deliberately not aliased (ambiguous between length and end cut).

**Gap 3 — finite multi-length rack with remnants (`d237556`).** `StockInventory`/`StockBatch`; the nester
opens the **shortest** feasible bar with count left and reports
`no stock available: 3 bars of 6000 mm are fully used` instead of silently planning a fourth.
Remnants (≥ threshold, default 300 mm) are separated from waste and carry `remnantMm`/`wasteMm` with
`remnant + waste == leftover` enforced in the `StockResult` ctor. **Controller check: unlimited
inventory reproduces the pre-gap station list bit-for-bit; the `plan.json` diff is 21 added keys, 0
removed, 1 changed — the 4471 mm offcut reclassified from waste to remnant.** Old plans (no
`stockLengthMm`) still export.

**Gap 5 — unseen shapes measured, not guessed (`56ab4ed`).** Nine synthetic shapes probed first, then
fixed only from that evidence. Three real silent mis-measurements were found and are now refusals:
a hexagon measured as `RectangularTube 38.971×44.138`, an oval as a rectangle, and a **bent tube
measured as a straight `RoundPipe` of length 164.049**. Mechanism: a support-width peak-count screen
(1 = curved, 2 = rectangle, 3 = hexagon), a prismatic gate (mid-span section reproduced at 40 % within
0.1 mm), and a mid-span retry ladder for side holes. Bevel, 0.5 mm wall and cross-hole were already
correct and are now pinned. 50-part job **2.15 s** (~30 ms/part).

**Acceptance run from the published artifact** (`publish/`, rebuilt from scratch — 62 OCCT DLLs, 9
licence files, no stale `Occt.NET.dll`): `--selftest` PASS; SQ 4 stocks/19 solids in **2.0 s** (the
same run that timed out at 300 s the day before); 45×45×2, 60×40×3.2 and 32×2 all `written == stocks`
in 1.2–1.9 s; **PIPE re-proven 5 solids, 553 481.590 mm³, worst pairwise common volume 0 mm³**.

Every exported stock was then re-read and checked pairwise with `BRepAlgoAPI_Common` (`scratch/final-accept`,
a controller-written probe that bypasses the one-part-per-file import guard because a stock file is
deliberately multi-root). All disjoint, all counts exact:

| Stock file | solids | volume mm³ | worst pairwise common |
|---|---:|---:|---:|
| `RoundPipe-32x2_1_001` (coped) | 5 | 553 481.590 | **0** |
| `RectangularTube-40x40x4_1_001` | 4 | 3 123 211.253 | **0** |
| `RectangularTube-40x40x4_1_002` | 5 | — | **0** |
| `RectangularTube-40x40x4_1_003` | 6 | — | **0** |
| `RectangularTube-40x40x4_1_004` | 4 | — | **0** |
| `RectangularTube-45x45x2_1_001` | 4 | 500 548.668 | **0** |

A first run of this table reported `VERDICT: FAIL` on all six — that was **my probe invoked with
`expected=0`**, so only the count assertion failed while the load-bearing overlap check passed. Re-run
with the true counts (4/5/6/4 from `export.json`), every stock passes. Recorded because a FAIL line in
an acceptance log is exactly the kind of thing a later reader trusts without re-reading the command.
The one PIPE export warning (`P3 placed section extents 32.000 × 35.327`) is pre-existing from
`e7f374c` and comes from the coped end, not from the export change.

**Correction to my own plan, recorded so it is not repeated:** the gap-1 brief asserted "a square end
reads 90° normal-vs-axis". That is wrong. `EndCutKind.Square` documents 0° (`EndCuts.cs:12`),
`SimpleEndCut` rejects 90° (`EndCuts.cs:58`), and the cutting-list saw angle is `90 − normal`
(`TestPaths.cs:40`). The child caught it, the brief was patched, and the report states the true
convention — including that the number on a customer's cutting list is the saw setting, not the normal.

### 2026-11-26 — End-cut-aware bar sequencing, axial roll export & categorized stock rack (`d4bd61b` … `0613c04`)

Implemented Phases 1–4 of [`FIX_PLAN_BAR_SEQUENCING_AND_RACK.md`](FIX_PLAN_BAR_SEQUENCING_AND_RACK.md):

- **Phase 1 (`d4bd61b`, perf fix `0613c04`) — `BarSequencer` + section-legal axial roll math:** `EndProfileMath` (`AllowedOrientations`, `RollAxial`, `ToCanonicalStockBasis`, `TransformEnds`, `FindBestMiterMating`) and `BarSequencer` (Held-Karp exact DP for `n <= 10`, precomputed `TransitionEdge` greedy + local search for `n > 10`) optimize per-bar cut order and `(IsReversed, RollDegrees)` orientations: Square bar start at station 0 first, matching `Square↔Square` and parallel miter/miter common-cut chains next, recovered miter overlap, Square trailing end, then minimal flip/roll tie-break. On the 7-part `40x40x4` workbench fixture (`6000 3 2 true`), Stock 1 sequences `P6 -> P3 -> P2 -> P4 (rolled 180°)` and Stock 2 `P5 -> P1 -> P7` (5 shared cuts across 2 stocks; 0 unplaced).
- **Phase 2 (`a23515d`) — Canonical `EndProfile` basis & `RollDegrees` export:** `PartRecognizer` records `SectionObservation.ProfileAngleDeg`; `DomainMapper` canonicalizes measured `EndProfile` samples via `EndProfileMath.ToCanonicalStockBasis`; `RollDegrees` threads from `Placement` through `plan.json`, `ExportDtos`, `PartExporter`, `StockFrameBuilder`, desktop results (`⟲ <deg>°`), and CSV/HTML/labels/markdown reports. `MiterCommonCutExportTests.Square_tubes_with_perpendicular_world_planes_canonicalize_roll_and_export_with_zero_3d_collision` pins 0 mm³ 3D solid overlap on rolled/flipped mitered square tubes.
- **Phase 3 (`d42489e`) — Categorized stock rack promoted to primary:** `SetupView` promotes Categorized Stock Inventory (`ProfileRackRows`) to the main `Stock rack` row; saved remnants (`Pull into rack`) merge by canonical profile and length into categorized rows; `AllowUnlistedProfileFallback` (persisted in `AppSettings`/`JobFile`) toggles fallback bars vs strict unlisted-profile refusal in `PrototypeRunner`.
- **Phase 4 verification (`publish/` rebuilt via `tools/publish-desktop.sh`):** Release suites: `Domain.Tests` 265/265 (548 ms), `Recognition.Isolation.Tests` 97/97, `Cli.Tests` 260/260, `Desktop.Tests` 171/171, `Geometry.ImportTests` 126/126, `Geometry.IntegrationTests` 123/124 (1 pre-existing red: `ProseJunkStepIsHandledInsideTheChildProcessOnly`, Expected `WorkerCrashed` vs Actual `LoadFailed`). Standalone `publish/TPNA_V2.Desktop.exe --selftest` PASS; all 5 real-CAD `--smoke` fixtures (`40x40x4`, `60x40x3.2`, `32x2`, `U profile - 80x8`, `L Profile`) exit `0` with `unplaced=0`, `blocked=0`, `review=0`, `written == stocks`, `failed=0`.

### 2026-11-28 — v0.6 backlog completion: `--repair`, I/H beams, cope shared cuts, head trim & cross-bar compaction (`2a3accb` … `35ca964`)

Completed all five remaining Section 2 backlog items sequentially and verified across every supported profile family:

- **Phase 1 (`2a3accb`) — Technical hygiene & CLI `--repair`:** Updated `IsolatedWorkerRealTests.ProseJunkStepIsHandledInsideTheChildProcessOnly` for OCCT 8.0.1's clean out-of-process `LoadFailed` result; deterministically disposed intermediate `Shape moved` in `PartExporter.Frame`; wired repeatable `--repair <stem>:<key>=<value>[,...]` (`PartRepairSpec`, `PrototypeRunner.ValidateRepairs`/`ApplyRepair`, `ProfileRepair.TryApply`) with fail-fast validation and CLI/runner E2E tests.
- **Phase 2 (`2eeba1a`) — I / H beams (`IBeam`: IPE / HEA / HEB):** Added `SectionShape.IBeam` and `OpenProfileFamily.IBeam`, `ContourSectionReader.TryMeasureIBeam` (2-mouth detection + collinear `CountReflexRuns` fix for IGES + wing flange probes clearing root fillets + `Width >= Depth` support for wide-flange HEA/HEB), right-handed `LoopMm` canonicalization + 360 convex-hull support radii in `PartRecognizer`, unmeasured `COMPLEX` fallback retaining `CutFaceRegion`s in `SolidMeasurement`, `DomainMapper`/`PartExporter`/`MaterialEstimator`/`ProfileStockRack`/`SetupViewModel`/`Loc`/CLI `--repair` wiring, and 6-decimal (`Round6`) `plan.json` export precision in `ReportWriter`. Both `TestFiles/I Profile/STEP` and `IGES` (`HE100A`, 11 parts including 3D space-diagonal coped `P3`) nest on 3 stocks (`80.2%` utilization, 6 shared miter cuts, `review=0`) and export cleanly with `0 mm³` pairwise interference.
- **Phase 3 (`61655cf`) — Complementary cope / saddle shared cuts:** Added `EndProfileMath.TryCheckCopeMating` & `TryCheckSharedCutMating` across 360-bin measured `BOUNDARY` profiles (`Flatness <= 0.5 mm`, rejecting `UNMEASURED`/`CONSTANT`), 0–359° cyclic roll discovery on axisymmetric `RoundPipe` `ComplexEndCut` in `BarSequencer` and optimal `(EffortPenalty, FlatnessErrorMm)` selection in `CommonCutMerger`, independent `NestPlanValidator` shared-cut proof, fixed trimmed-face sampling in `SolidMeasurement.TryBuildBoundaryProfile`, plus `CopeCommonCutTests` and real OCCT 3D rotated saddle export tests (`0.000000 mm³` pairwise intersection). Also fixed a parallel `Console.Error` race in `Cli.Tests` (`[Collection("RecognitionCache")]` on `ProgramTests` and `PlanDocumentTests`).
- **Phase 4 (`fda5d05`) — Stock head-trim allowance:** Added `JobSettings.HeadTrimMm` (default `0`), `HeadTrimConsumedMm => HeadTrimMm > 0 ? HeadTrimMm + KerfMm : 0.0`, and `EffectiveStartMm => StartGapMm + HeadTrimConsumedMm` across `Nester`, `BarSequencer`, `NestPlanValidator`, `PrototypeOptions`/`Runner`/`AppSettings`/`JobFile`, `PlanDocument`, `ReportWriter`, `HtmlReportWriter`, `StockBarGeometry`, CLI `--head-trim`, Desktop `SetupView`/`ResultsView`/`StockBar`/`Palette`/`Loc` (EN + TR), preserving byte-identical parity when `HeadTrimMm == 0`.
- **Phase 5 (`35ca964`) — Common-cut-aware cross-bar compaction:** Unlocked merged-fit reflow in `BarSequencer.TryBuildReflowedSlots`; added `BatchIndex` tracking and deterministic `Nester.CompactAcrossBars` when `AllowCommonCuts == true` (Pass A unplaced rescue, Pass B atomic whole-bar elimination returning freed batch counts, Pass C shortest-feasible rack downsizing).
- **Phase 6 acceptance (`publish/` rebuilt via `tools/publish-desktop.sh`):** Release suites **1,132 / 1,132 passed, 0 failed, 0 skipped** (`Domain.Tests` 294, `Cli.Tests` 311, `Desktop.Tests` 173, `Isolation.Tests` 98, `ImportTests` 132, `IntegrationTests` 124). Published `publish/TPNA_V2.Desktop.exe --selftest` PASS (`4` bars, `19` rects, `3` 3D bodies / `76` triangles); standalone `publish/TPNA_V2.Desktop.exe --smoke` exited `0` (`unplaced=0, blocked=0, review=0, written == stocks, failed=0`) across all 7 real-CAD profile families (`40x40x4` false/true 80.0%/79.0% with 14 shared cuts, `45x45x2`, `60x40x3.2`, `32x2` coped pipe on 1 bar with 3 shared cuts, `U 80x8`, `L 110x110x9`, and `I HE100A` on 3 bars with 6 shared cuts), plus CLI checks on `I Profile/IGES`, `--head-trim 5` (`startMm=10`), and `--repair`.

---

## 12. Backlog

> **Next session starts at `TODO.md`** (repo root) — rewritten 2026-11-14 as the complete list of what
> separates this from a **workshop-ready prototype**. All five code gaps (cut angles, export hang,
> cutting-list formats, stock inventory, unseen shapes) are now **closed and verified**; what remains is
> the deferred multi-stock **desktop UI**, a **real customer job**, miter/cope shared cuts, and a
> third-party CAM opening an exported STEP.

### Roadmap v0.4 → a working, cuttable product (agreed 2026-11-08)

**Phase 1: DONE** — kerf + square/square common cuts (`v0.4-kerf-common-cuts`).
**Phase 2: DONE** — `TPNA_V2.Application` extracted, parity proven.
**Phase 3: DONE** — WPF app, published (`v0.5-desktop`).
**Phase 4: DONE for the repo fixtures** — import robustness, all four fixtures end-to-end, and
profile-aware kernel validation (12b) are DONE, and **12c (cope profile sampling) is DONE**
(2026-11-13): a cope end is measured from its saddle patch surfaces (`ProfileKind=BOUNDARY`),
never a fitted plane. Sigma is dropped as a product decision (it cannot be laser cut).
Remaining: miter/cope **shared cuts** (needs `EndCut` handedness) and real customer jobs.
**Implementation plan:** `.hermes/plans/2026-11-09_202211-application-and-desktop.md` (E1–E7 extraction,
U1–U10 desktop, with the offscreen-render and published-worker risks handled as named tasks).

**Phase 1 — manufacturing correctness (2.5–3 d)**

1. **Kerf** (0.5 d) — `KerfMm` in `JobSettings`, consumed at every cut. Semantics:
   separation between two separately-cut parts = `gap + kerf`; each stock end also consumes kerf.
   Acceptance: `--kerf 0` reproduces today's plans byte-identically; `--kerf 3` on a job that exactly
   fills the bar loses the last part to unplaced; kerf in report/plan/HTML.
2. **Common cuts** (1.5–2 d) — the largest remaining algorithm. A shared cut line between adjacent
   parts: compatible ends only (square/square, matching miter pairs; cope/cope only with matching
   saddle), separation = `kerf` (one cut, not two), `CommonCutPair` recorded in the plan, cut count and
   utilization reported, `--common-cuts` flips from "blocked" to supported. Export keeps both solids
   adjacent; the shared plane is the cut. Acceptance: the SQ fixture gains utilization and loses cuts;
   a miter pair shares one cut; an incompatible pair falls back to a normal gap with a warning.
3. **Handedness** (0.5 d) — decide Left/Right→axis mapping; a part whose ends differ is either
   exported correctly or refused with a named reason.

**Phase 2 — application library (1 d)**

4. **Extract `TPNA_V2.Application`** from `TPNA_V2.Cli`: `PrototypeRunner`, `ReportWriter`,
   `HtmlReportWriter`, `PlanDocument`, `ExportCommand`, `CuttingList`, `PartFileResolver`. CLI becomes
   a thin shell; WPF must not reference an Exe. No behaviour change: every suite green and CLI output
   identical.

**Phase 3 — desktop UI (4–5 d)**

5. **WPF shell + `--selftest`** (0.5 d) — `TPNA_V2.Desktop`, MVVM-lite, no business logic, headless
   self-test renders every screen and exits 0.
6. **Job setup** (1 d) — parts folder, cutting list, stock length, gap, kerf, start gap, clamp,
   strategy, common-cuts toggle; validate before running.
7. **Progress + cancel** (0.5 d) — per-part progress callback in the runner; the existing timeout and
   process isolation stay in the worker.
8. **Results** (1.5 d) — summary cards, per-stock bars drawn natively (share one `StockBarGeometry`
   with the HTML writer), placement table, review/blocked reasons. Verify by screenshot, not by tests.
9. **Export screen** (0.5 d) — output folder, run, written/failed list, open folder.
10. **Persistence** (0.5 d) — last folders/settings and recent jobs in `%APPDATA%`.

**Phase 4 — robustness (1.5 d)**

11. **Import robustness** — **DONE 2026-11-09** (`f85fffa`…`81925ac`): multi-solid files refused by
    name before sewing; inch STEP/IGES conversion pinned by tests; a 25.4×/1000× length mismatch
    blocked as `LengthUnitSuspect`.
12. **Real job validation** — **DONE for the repo fixtures (2026-11-10)**: all four fixtures nest and
    export end-to-end through the published app; PIPE is 5 solids with zero pairwise intersection
    volume. Customer jobs still open.
12b. **Profile-aware kernel validation** — **DONE 2026-11-10** (`e00d5d2`, `ef63756`): `EndProfile`
    in the Domain, profiles on every definition, validator checks both stock ends and every boundary
    at all 360 samples. Real plans byte-identical.
12c. **Cope profile sampling / shared-cut planes** (0.5–1 d) — P3's cope ends are still
    `UNMEASURED` and validate as Constant (conservative). Sample the saddle boundary per θ, then use
    coincident planes for miter/cope shared cuts (square/square only today).

**Phase 5 — distribution (1–1.5 d)**

13. **Packaging** (0.5–1 d) — single-folder publish with worker + OCCT natives, icon, version.
14. **Occt.NET wrapper license** — still undeclared; blocks giving the tool to anyone else.

**Total:** ~10–12 working days. Order rationale: kerf before common cuts (accounting builds on it);
both before the UI (no screen built twice); library extraction before the UI (no Exe reference);
UI before real-job validation (you validate through it).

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
- BCMP byte format — content model only.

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

- **`BRepGProp.SurfaceProperties(shape, out props)` is misbound in Occt.NET 7.9.0** — it returns the
  boundary edge length (a perimeter), not the area; the `Eps` overload is exact. Anything area-weighted
  (axis votes, end-region areas) was silently wrong.
- **A child agent will launch 10-minute real-CAD suites to self-validate** — a 40-minute slice became
  95 minutes of silence in a `process_manage wait` loop that cannot receive a steer. Give children one
  named test filter and let the controller run the gate.
- **A `WinExe` has no reliable stdout** — `--selftest`/`--smoke` must write their verdict to a file
  (`selftest/selftest.txt`, `smoke/smoke.txt`) and signal with the exit code.
- **WPF's generated `Main` swallows args** — a custom entry point needs `<StartupObject>` and an
  `App.xaml` without `StartupUri`; otherwise `--selftest` is never seen.
- **`RenderTargetBitmap` needs measure + arrange + an STA thread** — and a non-white pixel count,
  because a fully blank 1200×800 PNG is non-zero bytes and passes a size-only check.
- **Occt natives are copied on build but not on publish** — add a `ResolveFileToPublish` target for
  `occt/x64/*.dll` and verify the count in `publish/worker/occt/x64` (104 today).
- **A local `Foreground` on a button beats the template's disabled trigger** — style the button so the
  disabled label stays legible; the offscreen render caught white-on-pale text.
- **`FormattableString.Invariant` rejects a concatenation of interpolated strings** (`CS1503`);
  use `string.Create(CultureInfo.InvariantCulture, $"...")` with a single literal.
- **`Interface_Static.SetCVal("write.step.unit", …)` is rejected until the STEP controller has loaded** —
  construct `STEPControl_Writer` first; relying on another test having warmed it up is order-luck.
- **A green in-process geometry test does not prove the worker binary is current** — the CLI executes
  `TPNA_V2.Recognition.Worker` with its own `TPNA_V2.Geometry.dll`. Rebuild the worker after any
  Geometry change, then verify the operator-facing message in a real report.
- **Export re-measures the section, so it inherited the ray scan recognition had shed.** A coped round
  pipe costs ~0.8 s/ray; taking the parametric ROUND section makes it ~1 s. Do not use the scan for a
  round section: its angle cannot carry information.
- **`Bnd_Box` is not the solid.** P1's 45° cut faces make `BRepBndLib` report 695.576 for a 682.000
  part: it follows the untrimmed UV rectangle of the trimmed faces (2 × 6.788). Never use a box in a
  placement/export decision; measure edge-sampled stations (and end profiles). Dense edge sampling
  plus the volume is the oracle. True profiles are inward: left 0…32, right −32…0.

## 14. Where things live

| Path | What |
|---|---|
| `src/TPNA_V2.Domain/` | all product rules (see §4) |
| `src/TPNA_V2.Geometry/` | OCCT import, `Recognition/SolidMeasurement.cs`, `Export/PartExporter.cs` |
| `src/TPNA_V2.Recognition.Isolation/` | wire protocols + validation, `IsolatedPartRecognizer`, `IsolatedExporter`, mapping |
| `src/TPNA_V2.Recognition.Worker/` | child process: `--request/--response`, `--export/--response` |
| `src/TPNA_V2.Application/` | runner, report writers, plan reader, `ExportService`, settings |
| `src/TPNA_V2.Cli/` | `nest`/`export` host shell (args, console, exit codes) |
| `src/TPNA_V2.Desktop/` | WPF app: shell, four screens, `--selftest`, `--smoke` |
| `tests/` | the four suites + synthetic worker |
| `TestFiles/` | owner's real fixtures + PartTable cutting lists (never edited) |
| `TubesT_Extraction/` | reverse-engineering evidence and the adoption table |
| `docs/` | governing PRD, execution plan, phase reports |
| `.hermes/plans/` | this project's plan, briefing files, execution briefs |
| `out/` | generated reports, plans, exported STEPs (gitignored) |
| `HANDBOOK.md` | this file |

---

## 15. Session handoff — 2026-11-10 (v0.5 + import robustness + true end geometry)

**HEAD:** `df40525` (tag `v0.5-desktop` at `dc33678`) · **tree clean**.

**Suites:** Domain **151** · CLI **51** · Isolation **68** · Desktop **37** · Import **9** ·
Geometry **105/105** (26m29s, full gate after Phase A and the export fix).

**What works end-to-end**

- CLI: `nest` → `plan.json`/`report.md`/`report.html` → `export` → per-stock STEP, with kerf and
  common cuts.
- Desktop: Setup (validation + a message saying what is missing) → Run (phase progress, cancel) →
  Results (native bars with capacity track, waste, red shared-cut marker) → Export (worker-backed,
  written/failed list).
- `--selftest` renders all four screens offscreen and asserts the drawn element counts.
- `--smoke` runs the real 19-part SQ job headlessly: `stocks=4 unplaced=0 blocked=0 review=0`,
  export `written=4`, ~3 s.
- `bash tools/publish-desktop.sh` → `publish/` with `worker/` and 104 Occt natives; the copied folder
  passes both commands from `%TEMP%`.
- Import guards: a multi-solid file is refused with a named reason; a 25.4×/1000× length mismatch is
  blocked as a unit error instead of producing a plausible wrong-length part.
- Fixture validation on the published app: SQ 4/4 (19 solids), RECT 10/10 (12), SQ45 1/1 (4),
  PIPE 1/1 (5 solids, zero pairwise intersection volume); SQ with kerf 2 + common cuts → 5 shared
  cuts. SQ `plan.json` is byte-identical to the v0.4 baseline (`6ee485e3…`).

**Next task — cope profiles + shared-cut planes (12c):** sample P3's cope saddles and generalise
common cuts from square/square to coincident cut planes. Then handedness, then real customer jobs
through the UI, then an installer. Import robustness, fixture validation and profile validation are
done.

**Open decisions**

- Handedness: Left/Right → measured-axis mapping; export is still measured-canonical.
- Miter/cope shared cuts need face-level mating proof; square/square only today.
- Installer: MSIX vs folder + shortcut; both are blocked by the Occt.NET license question.

**Known limits to keep honest**

- No end-trim kerf; stock ends are assumed square.
- No re-fill of space recovered by merging (it becomes waste).
- Miter and cope shared cuts are not modelled (square/square only); mitered parts now export at
  their true stations. Per-θ profile validation is DONE (Domain 151); cope ends still validate as
  Constant (conservative) until 12c samples their saddles.
- Long-session native memory across many exports unverified.
- Occt.NET wrapper license still undeclared; blocks distributing to others.
- The narrow-window (4×2) summary layout is coded but only the 1200 px path is render-verified.

**Reproduce**

```bash
dotnet build TPNA_V2.sln -c Release
dotnet test tests/TPNA_V2.Domain.Tests -c Release
dotnet test tests/TPNA_V2.Cli.Tests -c Release
dotnet test tests/TPNA_V2.Recognition.Isolation.Tests -c Release
dotnet test tests/TPNA_V2.Desktop.Tests -c Release
dotnet test tests/TPNA_V2.Geometry.IntegrationTests -c Release      # ~31 min

dotnet run --project src/TPNA_V2.Desktop -c Release -- --selftest
dotnet run --project src/TPNA_V2.Desktop -c Release -- --smoke \
  "TestFiles/40x40x4SquareTubeWorkbenchChasisParts/naming/STEP" \
  "TestFiles/40x40x4SquareTubeWorkbenchChasisParts/naming/PartTable 40x40x4.csv" \
  out/ui-smoke 6000 3 0 false
```
