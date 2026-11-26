# FIX_PLAN — Bar Cut Sequencing, Miter Pairing & Default Categorized Stock Rack

**Date:** 2026-11-25  
**Base commit:** `4d1075c` (`feat/occtsharp`)  
**Trigger:** Hands-on user verification on `40x40x4` square tube job + Setup UX review.

---

## 1. Problems Observed (Root Causes)

### Problem A — Categorized Stock Inventory is buried as a secondary override
- In `src/TPNA_V2.Desktop/Views/SetupView.xaml` (Row 11), the primary **Stock rack** is still the legacy uncategorized length-only list (`6000 mm · Unlimited`), while **Categorized stock inventory** sits below it as a secondary override section.
- Real shop inventory is organized by **profile category, dimensions, material, length, and count** (e.g., `4 × 40x40x2 S235`, `1 × 40x40x3 S235`, `5 × 40x60x2 SS304`). The categorized rack should be the **default primary rack** in Setup, with uncategorized fallback demoted to an optional toggle.

### Problem B — Per-bar ordering ignores bar-start squareness, miter chaining, and square/round axial roll
Observed on `RectangularTube-40x40x4#1` (6000 mm bars, gap 3 mm, common cuts enabled):
- **Stock 1 (current):** `P2 [45°|45°]` → `P6 [Sq|Sq]` → `P3 [Sq|45°]` *(shared)* → `P7 [Sq|45°]` → `P1 [Sq|Sq]`
  - Starts with `P2`'s **45° miter** against a raw square mill bar end (wasting an angled trim cut + triangular scrap) despite 4 square-ended parts sitting on the same bar.
  - Places `P6 [Sq|Sq]` right after `P2`'s 45° end instead of chaining `P3`'s and `P7`'s 45° ends onto `P2`'s 45° ends.
  - Yields only **1 shared cut** instead of **4 shared cuts**.
- **Stock 2 (current):** `P4 [45°|45°]` → `P5 [Sq|Sq]`
  - Starts with `P4`'s 45° miter instead of starting with `P5 [Sq|Sq]`.

**Root causes in code:**
1. `src/TPNA_V2.Domain/Nesting/Nester.cs` (`RunJob`, lines 124–164) places parts onto bars in strict length-descending order (`1840 → 1760 → 1320 → 500 → 260`) and keeps that arrival order as the physical left-to-right cut order. `CommonCutMerger` only inspects whichever two parts happened to land adjacent.
2. `src/TPNA_V2.Domain/Nesting/CommonCutMerger.cs` only tests `IsReversed = false` and `IsReversed = true` (180° Z-flip). On a **square tube** (4-fold symmetric: 0°/90°/180°/270° roll around `+X`) or **round pipe** (continuous roll around `+X`), two 45° miters modelled in perpendicular CAD planes cannot mate until one part is rolled around `+X`.
3. `src/TPNA_V2.Geometry/Recognition/EndProfileBuilder.cs` samples `EndProfile` in `(u, v) = SolidMeasurement.SectionBasis(axis)` (world-dependent basis), whereas `StockFrameBuilder` aligns the section's thin direction (`thinDirectionAngleDeg`) to `+Z`. Unless `EndProfile` is canonicalized into the stock `(Y_wide, Z_thin)` basis before mating checks, two real CAD files drawn at different world orientations can fail the flatness check even when their 45° miters are geometrically identical.

---

## 2. Target Outcome on Observed Fixture

On the exact same 5 parts of Stock 1 (`P1, P2, P3, P6, P7`):
```text
[Raw square bar start]
  → P1 [Square | Square]
    ═ shared square cut ═
  → P6 [Square | Square]
    ═ shared square cut ═
  → P3 [Square | 45.000°]
    ═ shared 45° miter cut (nested overlap recovered) ═
  → P2 [45.000° | 45.000°] (with legal flip/roll as needed)
    ═ shared 45° miter cut (nested overlap recovered) ═
  → P7 [45.000° | Square] (flipped 180° + rolled if needed)
  → [Clean square cut / square remnant]
```
- **Bar start:** Square (no wasted miter trim cut at station 0).
- **Shared cuts on Stock 1:** `1` → `4` (2 square/square + 2 parallel 45°/45° miter cuts).
- **Bar end:** Square trailing face.
- **Stock 2:** `P5 [Square | Square]` → `P4 [45.000° | 45.000°]` (starts square).

---

## 3. Architectural & Testing Invariants (Must Not Violate)

1. `TPNA_V2.Domain` stays pure C# (no OCCT, JSON, or WPF references).
2. Native OCCT work stays inside `TPNA_V2.Geometry` / `TPNA_V2.Recognition.Worker`. **Always rebuild `TPNA_V2.Recognition.Worker` after editing `TPNA_V2.Geometry`.**
3. `NestPlanValidator` must never be weakened to make a plan pass; it independently re-derives every transformed `EndProfile` and rigid transform check (`det == +1`, orthonormal, exact station).
4. `TPNA_V2.Desktop` has zero `PackageReference`s and zero hex colour literals outside `src/TPNA_V2.Desktop/Themes/Palette.xaml` (`ThemePaletteTests` must stay 100% green).
5. Existing CLI flags (`--stock`, `--stock-batch`, `--common-cuts`), `SmokeRun`, and legacy `settings.json` / `.tpna` files remain backward-compatible.
6. TDD per phase: failing test → implement → green fast suites → atomic commit.

---

## 4. Phased Implementation Plan

### Phase 1 — Domain: Roll/Flip EndProfile Math & End-Cut-Aware `BarSequencer`
**Scope:** `src/TPNA_V2.Domain/`, `tests/TPNA_V2.Domain.Tests/`

1. **Legal Axial Orientations by Section Family (`EndProfileMath.cs`, `StockOrientation.cs`):**
   - Define `PartAxialOrientation(bool IsReversed, double RollDegrees)` with allowed orientation sets per `CrossSectionIdentity`:
     - **Square tube** (`RectangularTube` where `|W - H| <= 0.05 mm`): `IsReversed ∈ {false, true}` × `RollDegrees ∈ {0, 90, 180, 270}` (8 proper rigid orientations).
     - **Rectangular tube** (`W != H`): `IsReversed ∈ {false, true}` × `RollDegrees ∈ {0, 180}` (4 orientations; keeps wide face horizontal per PRD §4).
     - **Round pipe** (`RoundPipe`): `IsReversed ∈ {false, true}` × `RollDegrees` at 1°/sample resolution (360 discrete shifts, choosing the exact phase offset minimizing `max(d) - min(d)`!).
     - **Open C-Channel** (`Channel`): `IsReversed ∈ {false, true}`, `RollDegrees = 0` (keeps D1 web-up / open-face-down contract!).
     - **Open L-Angle** (`Angle`): `IsReversed = false`, `RollDegrees = 0` (chiral; never flipped or rolled).
   - Add `EndProfileMath.RollAxial(EndProfile profile, double rollDegrees)`: cyclic sample shift in the 360-sample stock `(Y, Z)` basis (constant → constant).
   - Add `EndProfileMath.Transform(EndProfile left, EndProfile right, bool isReversed, double rollDegrees)` returning effective `(EffectiveLeft, EffectiveRight)` profiles.
   - Extend `EndProfileMath.TryCheckMiterMating` to accept a list of legal `PartAxialOrientation`s for the right-hand part and return the orientation that yields the lowest flatness error `<= 0.5 mm` (preferring `IsReversed = false, RollDegrees = 0` on ties).

2. **Carry `RollDegrees` on `Placement` & `PlacementTransform` & `NestPlanValidator`:**
   - Add trailing optional `double RollDegrees = 0` to `Placement` (`src/TPNA_V2.Domain/Nesting.cs`) and `MergeSlot` (`CommonCutMerger.cs`).
   - Add `PlacementTransform.StockFrame(double startXMm, double lengthMm, bool isReversed, double rollDegrees)`:
     - Compose proper rigid rotation `R = R_flipZ(isReversed) * R_rollX(rollDegrees)` (`det = +1`, orthonormal), `Tx = isReversed ? startXMm + lengthMm : startXMm`.
   - Update `StockFrameBuilder.Build(..., bool reversed = false, double stationMaxMm = 0, double rollDegrees = 0)` (`src/TPNA_V2.Domain/StockFrame.cs`) to apply the exact same right-handed `rollDegrees` about the part axis before mapping to stock `+X` (keeping the existing overloads unchanged).
   - Update `NestPlanValidator.cs` to validate effective `(LeftProfile, RightProfile)` under `(placement.IsReversed, placement.RollDegrees)` and verify orthonormal `det = +1` transform with exact station translation.

3. **Create `src/TPNA_V2.Domain/Nesting/BarSequencer.cs`:**
   - Pure deterministic domain service taking the set of parts assigned to ONE bar (after bin-packing determines which parts belong on the bar) plus `CrossSectionIdentity`, `JobSettings`, and `AllowCommonCuts`.
   - Re-sequences the bar's parts and chooses each part's `(IsReversed, RollDegrees)` to optimize strictly lexicographically:
     1. **Bar start squareness:** `first.EffectiveLeft is SquareEndCut` (bonus = 1 vs 0).
     2. **Mated boundary count:** number of internal boundaries where adjacent parts share a valid cut (`Square↔Square` or parallel `SimpleEndCut↔SimpleEndCut` verified by `TryCheckMiterMating`).
     3. **Recovered miter overlap (mm):** sum of `-ProfileAdvanceMm` across mated miter boundaries (prefers nesting 45°/45° miters that shorten used bar span).
     4. **Bar end squareness:** `last.EffectiveRight is SquareEndCut` (leaves a clean square remnant/waste cut).
     5. **Minimal orientation changes:** fewer flips/rolls when scores tie, then deterministic tie-break by `Length desc`, `InstanceId ordinal`.
   - **Algorithm:**
     - For bars with `N <= 10` parts (nearly all real bars): exact Held-Karp dynamic programming / pruned branch-and-bound over `(usedMask, lastPartIndex, lastOrientationState)` — guaranteed globally optimal in `< 2 ms`.
     - For bars with `N > 10` parts: deterministic multi-start greedy chain builder (seed with each square-left part first, greedily pick best-mating next part, then run deterministic 2-opt local improvement).
   - **Station reflow & safety:** after sequencing, recompute linear stations from `StartGapMm` using `SeparationMm` (non-mated) or `ProfileAdvanceMm + AxialKerfMm` (mated when `AllowCommonCuts == true`), clamping against `StartGapMm` and verifying total end `<= RightClampStartFor(stockLengthMm)`. If sequencing ever fails a bound check (fail-closed), fall back to the original arrival order.
   - Wire `BarSequencer.Sequence(...)` into `Nester.RunJob` (`src/TPNA_V2.Domain/Nesting/Nester.cs`) right before `CommonCutMerger` (note: even when `AllowCommonCuts == false`, sequencing still starts square and groups matching cut angles so saw-head angle changes on the bandsaw are minimized!).

4. **Phase 1 Tests (`tests/TPNA_V2.Domain.Tests/BarSequencerTests.cs`):**
   - Exact replica of the user's screenshot Stock 1 (`P1, P2, P3, P6, P7`) → asserts first part has `Square` left end, `4` shared cuts (2 square + 2 miter), `P2` flanked by `P3` and flipped `P7`, last part has `Square` right end, and `NestPlanValidator` returns 0 violations.
   - Exact replica of Stock 2 (`P4 [45°|45°], P5 [Sq|Sq]`) → asserts `P5` is placed first and `P4` second.
   - Square tube with perpendicular 45° CAD miter planes → asserts `RollDegrees = 90` or `270` aligns and mates them.
   - Rectangular 60×40 tube → asserts `RollDegrees` is restricted to `{0, 180}` (never rolls 90° onto narrow face).
   - Round pipe with arbitrary-angle 45° miter → asserts roll aligns and mates them.
   - Chiral L-Angle → asserts `IsReversed == false` and `RollDegrees == 0`.
   - `N > 10` bar (e.g. 14 parts) → completes in `< 50 ms`, deterministic, 0 validator violations.

**Gate:** `dotnet test tests/TPNA_V2.Domain.Tests -c Release` all green → atomic commit.

---

### Phase 2 — Geometry, Worker, Isolation, Application & Results: Canonical `EndProfile` Basis & `RollDegrees` Export
**Scope:** `src/TPNA_V2.Geometry/`, `src/TPNA_V2.Recognition.Worker/`, `src/TPNA_V2.Recognition.Isolation/`, `src/TPNA_V2.Application/`, `src/TPNA_V2.Desktop/ViewModels/ResultsViewModel.cs`, `Views/ResultsView.xaml`

1. **Canonicalize `EndProfile` to Stock `(Y_wide, Z_thin)` Frame:**
   - Inspect `src/TPNA_V2.Recognition.Isolation/Mapping/DomainMapper.cs` and `src/TPNA_V2.Geometry/Recognition/EndProfileBuilder.cs`.
   - Shift measured 360-sample `LeftProfile` and `RightProfile` by the measured section orientation angle (`thinDirectionAngleDeg` / `SectionProfileAngle`) into the canonical stock `(Y, Z)` frame (`θ = 0°` along `+Y`, `θ = 90°` along `+Z`).
   - Result: two real STEP files exported from SolidWorks at arbitrary 3D assembly orientations now share the **exact same canonical `θ` basis**, so `BarSequencer` and `TryCheckMiterMating` work identically on real customer assemblies as on synthetic fixtures.
   - Guard: verify existing `ExtentIdentityTests`, `ContourSectionIntegrationTests`, and `EndProfileBuilderTests` stay 100% green.

2. **Propagate `RollDegrees` End-to-End for Export & Reports:**
   - `ExportItemDto` (`src/TPNA_V2.Recognition.Isolation/Export/ExportDtos.cs`): add trailing optional `double RollDegrees = 0`.
   - `ExportValidator.cs`: validate `RollDegrees` is finite.
   - `ExportPartInput` & `PartExporter.cs` (`src/TPNA_V2.Geometry/Export/PartExporter.cs`): pass `item.RollDegrees` into `StockFrameBuilder.Build(..., reversed: item.IsReversed, stationMaxMm: ..., rollDegrees: item.RollDegrees)`.
   - `ExportEntry.cs` (`src/TPNA_V2.Recognition.Worker/ExportEntry.cs`): forward `item.RollDegrees`. **Rebuild `TPNA_V2.Recognition.Worker`!**
   - `PlacedRow` (`PrototypeResult.cs`), `PrototypeRunner.cs`, `ReportWriter.cs`, `PlanDocument.cs`, `ExportService.cs`: carry optional `double RollDegrees = 0` (`"rollDegrees"` omitted from `plan.json` when `0`).
   - `ResultsViewModel.cs`, `HtmlReportWriter.cs`, `LabelsReportWriter.cs`, `CsvReportWriter.cs`: display orientation clearly when non-zero (e.g., `↻ Flipped`, `⟲ 90°`, `↻ Flipped · ⟲ 90°`).

3. **Phase 2 Tests:**
   - `tests/TPNA_V2.Geometry.ImportTests/MiterCommonCutExportTests.cs`: add real OCCT test exporting two 40×40×4 45°-mitered square tubes modelled on perpendicular planes (`XY` vs `XZ`), with `RollDegrees = 90` + `IsReversed = true` + `AllowedOverlapBeforeMm = 40`, asserting `solids[0].Common(solids[1])` volume `== 0.000000 mm³`.
   - `tests/TPNA_V2.Cli.Tests/PlanDocumentTests.cs`: `rollDegrees` round-trip through `plan.json` → `ExportService.BuildRequest`.
   - Real-fixture verification on `TestFiles/40x40x4SquareTubeWorkbenchChasisParts/naming/STEP` (`--common-cuts true`): assert Stock 1 starts with a Square left end, has ≥ 3 shared cuts including miter shared cuts, and exports with **zero pairwise solid intersection volume**.

**Gate:** Rebuild `TPNA_V2.Recognition.Worker`, run `Domain.Tests`, `Isolation.Tests`, `Cli.Tests`, `Desktop.Tests`, and `Geometry.ImportTests` → atomic commit.

---

### Phase 3 — Desktop & Application: Make Categorized Stock Inventory the Default Stock Rack
**Scope:** `src/TPNA_V2.Application/AppSettings.cs`, `JobFile.cs`, `PrototypeOptions.cs`, `PrototypeRunner.cs`, `src/TPNA_V2.Desktop/ViewModels/SetupViewModel.cs`, `Views/SetupView.xaml`, `Localization/Loc.cs`, `tests/TPNA_V2.Desktop.Tests/`, `tests/TPNA_V2.Cli.Tests/`

1. **Application Model — Strict vs. Fallback Rack Behavior:**
   - Add trailing optional `bool AllowUnlistedProfileFallback = true` on `AppSettings`, `JobDocument`, and `PrototypeOptions` (default `true` so all existing CLI / settings / job files keep working seamlessly).
   - In `PrototypeRunner.ResolveJobSettings`:
     - First match against `options.ProfileStockRacks` (now the primary categorized rack).
     - If no categorized rack entry matches the job's cross-section:
       - When `AllowUnlistedProfileFallback == true`: use the fallback bar length / default rack as today.
       - When `AllowUnlistedProfileFallback == false`: fail that job cleanly with an explicit unplaced/blocked reason: `"no stock in rack for profile '<CrossSection>' — add this profile to your stock rack or enable fallback bars"`.

2. **Desktop Setup UI Redesign (`SetupView.xaml`, `SetupViewModel.cs`, `Loc.cs`):**
   - **Promote Categorized Stock Inventory to Row 10 (the single primary "Stock rack" section):**
     - Column headers: `Category | Dimensions (mm) | Material | Length (mm) | Count | Unlimited | Remove`.
     - Starter state: when opening a fresh app with no saved racks, show a clean empty-or-starter categorized rack with prominent **"+ Add stock profile"** and **"Populate from imported parts"** buttons (and when the user confirms *Import parts…*, optionally auto-populate any newly discovered profile that isn't yet on the rack with a default 6000 mm row!).
     - Move the **"Saved remnants"** strip right under the primary Categorized Stock Rack; **"Pull into rack"** now matches each saved `RemnantStockItem.ProfileLabel` straight into the corresponding categorized profile row (instead of dumping remnants into an uncategorized length bucket!).
   - **Demote Legacy Uncategorized Fallback to a compact secondary block right underneath:**
     - `CheckBox`: `"Fallback bar for unlisted profiles"` (`IsChecked="{Binding AllowUnlistedProfileFallback}"`)
     - Compact single inline row (visible/enabled when checked): `[Length mm: 6000] [Unlimited / Count] [Default material: S235 / Mild Steel]`
     - Eliminates the confusing duplicate two-rack layout while keeping single-length quick runs and existing tests 100% functional.
   - **Update Validation (`SetupViewModel.ValidateRack`):**
     - Require at least one valid rack source (either `>= 1` categorized stock row OR `AllowUnlistedProfileFallback == true` with valid fallback length).
     - Keep per-row `StartGap + RightClamp < LengthMm`, finite positive length, count `>= 1`, and per-profile duplicate-length checks intact.
   - **Localization (`Loc.cs`):** Add/update EN + TR labels for the primary categorized rack and fallback toggle.
   - **Palette discipline:** Zero hex literals outside `Themes/Palette.xaml`; `ThemePaletteTests` must stay 100% green.

3. **Phase 3 Tests:**
   - `tests/TPNA_V2.Cli.Tests/PrototypeRunnerTests.cs`: verify `AllowUnlistedProfileFallback = false` blocks/unplaces an unlisted profile with a clear reason while nesting listed profiles cleanly.
   - `tests/TPNA_V2.Desktop.Tests/SetupViewModelTests.cs`: verify primary categorized rack validation, fallback toggle enable/disable, auto-populate from imported parts, and pulling saved remnants into categorized rows by profile.
   - `tests/TPNA_V2.Desktop.Tests/SetupViewRenderTests.cs`, `ThemePaletteTests.cs`, `LocalizationTests.cs`, and `--selftest`: all pass; visually inspect `selftest/setup.png`.

**Gate:** Run `Domain.Tests`, `Cli.Tests`, `Desktop.Tests`, and `--selftest` → visually inspect `selftest/setup.png` → atomic commit.

---

### Phase 4 — Final Acceptance Gate & Standalone Publish
1. Rebuild full solution + worker: `dotnet build TPNA_V2.sln -c Release`
2. Run all test suites:
   - `dotnet test tests/TPNA_V2.Domain.Tests -c Release`
   - `dotnet test tests/TPNA_V2.Recognition.Isolation.Tests -c Release`
   - `dotnet test tests/TPNA_V2.Cli.Tests -c Release`
   - `dotnet test tests/TPNA_V2.Desktop.Tests -c Release`
   - `dotnet test tests/TPNA_V2.Geometry.ImportTests -c Release`
   - `dotnet test tests/TPNA_V2.Geometry.IntegrationTests -c Release` (~1 min)
3. Run `dotnet run --project src/TPNA_V2.Desktop -c Release -- --selftest` and visually inspect `selftest/{setup,results,preview,export}.png`.
4. Run real-CAD `--smoke` on `40x40x4` (common cuts ON), `60x40x3.2` (miters), `32x2` (coped pipe), `U profile - 80x8`, and `L Profile`, and verify zero pairwise solid overlap (`BRepAlgoAPI_Common`) on exported miter-mated stocks.
5. Rebuild standalone `publish/` via `bash tools/publish-desktop.sh` and smoke-test from `%TEMP%` outside the repo.
6. Update `HANDBOOK.md` §11 work log and tag `v0.6`.
