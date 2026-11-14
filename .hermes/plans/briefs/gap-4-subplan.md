# Gap 4 sub-plan — export a square/rectangular job from the parametric section

Repo `C:/Users/Berke/Desktop/TPNA_V2`, branch `feat/occtsharp`, HEAD **192737c** (the brief names
`53b41a9`; the root-cause lines below are unchanged between them — verified by reading the files).
Shell: git-bash. Native tools take `C:/...` paths.

## 1. Root cause at the current HEAD (re-verified, not remembered)

| where | what |
|---|---|
| `src/TPNA_V2.Geometry/Export/PartExporter.cs:295` | `SectionObservation? parametric = ParametricRoundSection(shape, station);` |
| `src/TPNA_V2.Geometry/Export/PartExporter.cs:329-334` | the helper returns `null` unless `p.Family == "RoundPipe"` |
| `src/TPNA_V2.Geometry/Export/PartExporter.cs:301-313` | the `else` branch runs `SolidMeasurement.ScanSection` (360 rays) + `ClassifySection` |
| `src/TPNA_V2.Geometry/Recognition/SolidMeasurement.cs:337-338` | the angle rule: `profileAngle = i1 * 2*PI/Rays * 180/PI; if (> 90) -= 180;` |

Measured cost of one ray scan (probe, this machine): **9.5 s** for a 260 mm square part,
**15.6 s** for a 3460 mm rect part. The 40×40×4 job has 19 placements over 7 files and 4 stocks —
hence the 300 s kill. The parametric read of the same parts is **0–15 ms**.

## 2. Measured facts the design rests on (probe, `out/gap4-probe`)

All numbers are printed by the probe; the raw logs are `out/gap4-probe-*.log`.

- `ParametricSectionReader.TryRead` **succeeds on all 7 square parts and on the rect parts**:
  family `Square` / `RectangularTube`, D = 40.0000×40.0000 / 40.0000×60.0000, wall 4.0 / 3.2,
  360-sample `OuterWidthsMm`, 0–15 ms each.
- The parametric profile is byte-comparable with the ray profile: **max |parametric − ray| =
  0.000000 mm** over all 360 samples (square P1 and rect P1) — the synthesized profile really is in
  the same `SectionBasis` and the same support-WIDTH convention (`r(θ)+r(θ+180)`), so the angle rule
  transfers.
- `p.Axis` vs `SolidMeasurement.DetectAxis` agreement: **dot = 1.000000000000000**, |cos|−1 = 0.0E+000
  on every part probed, so the profile's basis equals the export frame's basis.
- Rect (unique minimum): parametric angle **90.000000000** vs ray **90.000000000**, delta
  **0.0000E+000**; D1 40 / D2 60 on both paths (thin direction = D1 on both).
- **Square is 4-fold degenerate**: the width profile has four equal minima
  (`ties=0,90,180,270` within 1e-6). The ray path picks the index by floating-point noise
  (P1 → 90), the analytic profile picks its own first exact minimum (P1 → 0, P5 → 90). Both are
  valid minimum directions of *the same* profile. This is intrinsic to a square section, not a
  defect of the derived angle — and it is why the square agreement is asserted modulo 90° plus a
  sample-by-sample profile agreement, while the exact 0.01° agreement is asserted on the rect
  (where the minimum is unique). See §8 risk R1.

## 3. Types and members (exact)

### NEW `src/TPNA_V2.Domain/SectionProfileAngle.cs` — the ONE shared rule (pure, no OCCT)

```csharp
public static class SectionProfileAngle
{
    public const int Samples = 360;                                        // ~line 30
    public static double FromMinimumIndex(int minimumIndex, int samples);   // ~line 44  <- THE rule
    public static bool TryFromSupportWidths(                                // ~line 60
        ReadOnlySpan<double> supportWidthsMm, out double angleDeg, out int minimumIndex);
}
```

`FromMinimumIndex` is byte-for-byte the arithmetic `ClassifySection` uses today
(`i * 2*PI/samples * 180/PI`, then `- 180` when `> 90`), so extracting it cannot move the scan
path's numbers. `TryFromSupportWidths` finds the **first** minimum sample (same "first occurrence"
semantics as `Array.IndexOf(wOut, minW)`) and applies the rule; it returns `false` — never an
invented angle — when the span is empty or carries a non-finite sample.

### CHANGE `src/TPNA_V2.Geometry/Recognition/SolidMeasurement.cs:337-338`

The two inline lines become `profileAngle = SectionProfileAngle.FromMinimumIndex(i1, Rays);`.
`i1` keeps being computed by the existing `Array.IndexOf(wOut, minW)` at line 324 because the same
`minW` feeds the round gate at line 311-312 and `d1`/`d2` at 334-335; nothing else in the method
changes, so the scan path's numbers cannot move (guarded by the characterisation tests in §4).

### CHANGE `src/TPNA_V2.Geometry/Export/PartExporter.cs`

| lines today | becomes |
|---|---|
| `325-348` `ParametricRoundSection` | **deleted**, replaced by `ParametricExportSection` (reader → result) and `SectionFromParametric` (pure `ParametricSection` → result) |
| `290-314` the branch in `Measure` | `ParametricSectionResult parametric = ParametricExportSection(shape, station, axis);` → `if (parametric.Failure is not null) { dispose; return MeasuredPart(..., Failure) }` → `section = parametric.Section ?? RaySection(shape, axis, station);` |
| `301-313` the ray branch | extracted verbatim into `private static SectionObservation RaySection(Shape shape, (double,double,double) axis, double station)` — the genuine fallback, not deleted |
| new | `internal readonly record struct ParametricSectionResult(SectionObservation? Section, string? Failure)` with `FromSection` / `RayFallback()` / `Refused(reason)` |
| new | `internal static ParametricSectionResult SectionFromParametric(ParametricSection p, (double,double,double) axis, double stationMm)` — **pure**, no CAD: the whole decision is testable without OCCT |
| new | `PartExporter.SectionTally` / `ResetSectionTally()` + `public readonly record struct ExportSectionTally(long Parametric, long RayScan, long UnusableProfile, long ReaderRefused)` |

Decision table inside `SectionFromParametric` (this is the safety contract):

| input | outcome |
|---|---|
| family `RoundPipe` | `Section("ROUND", …, ProfileAngleDeg: 0)` — unchanged, rotation-invariant, profile not required |
| family `Square` / `RectangularTube`, `OuterWidthsMm.Length >= 360`, all samples finite, `dot(p.Axis, axis) >= AxisAgreementCos` | `Section("SQUARE"/"RECT", D1, D2, W1, W2, angle = SectionProfileAngle.TryFromSupportWidths(OuterWidthsMm))` |
| family `Square`/`RectangularTube`, profile empty / short / non-finite | **`Refused("parametric section has no usable support profile (family=…, samples=…, reason)")`** — fails the placement, never the ray sweep |
| family `Square`/`RectangularTube`, `p.Axis` not the measured axis (`dot < AxisAgreementCos`) | **`Refused("parametric section axis … disagrees with the measured axis …")`** — the profile's basis is not the frame's basis, so an angle would be a guess |
| any other family string | **`Refused("parametric section family '…' has no export convention")`** |
| `TryRead` returns false (reader refuses the shape) | `RayFallback()` — the documented fallback for a part the parametric reader cannot describe |
| `TryRead` throws (reader bug, not an environment failure) | `RayFallback()`, counted as `ReaderRefused` so it is not silent |

`AxisAgreementCos = 1 - 1e-9` (≈ 0.0026° of axis skew ⇒ ≪ 0.01° of angle error). Measured
agreement on every fixture is exactly 1.0, so this rejects only a genuinely different axis.

### CHANGE `src/TPNA_V2.Geometry/TPNA_V2.Geometry.csproj`

`<InternalsVisibleTo Include="TPNA_V2.Geometry.ImportTests" />` so the pure decision function and
the tally are testable from the fast suite (the same grant `TPNA_V2.Domain` already gives its tests).

## 4. Tests, in write order (RED first)

**Characterisation tests written and passing BEFORE the refactor** (they must keep passing — they
are the proof the scan path's numbers did not move):

- C1 `tests/TPNA_V2.Geometry.ImportTests/SectionProfileAngleTests.cs`
  `ClassifySection_derives_the_angle_from_the_first_minimum_width_sample` — hand-built
  `SectionScan` (360 samples, minimum at index 200) ⇒ `ClassifySection` angle = 20.0 exactly.
  Pins the `-180` normalisation on the ray path before anything is extracted.
- C2 same file `ClassifySection_of_a_round_scan_reports_angle_zero` — flat profile ⇒ 0.

**RED (must fail before the fix)**

- R1 `tests/TPNA_V2.Geometry.ImportTests/ExportSectionTests.cs`
  `Loading_and_framing_a_square_part_never_runs_the_ray_scan` — captions `Console.Error`, calls
  `PartExporter.LoadAndFrame` on `40x40x4 P1`, asserts no `"scan progress"` line appeared and that
  the outcome has no failure. Compiles today, fails today (the scan prints 6 progress lines,
  ~10 s). *This is the load-bearing RED line.*
- R2 `PartExporter_never_scans_rays_for_the_whole_square_job` — 4 × `WriteStock` over the real 7
  files / 19 placements, asserts `Status == Written` for every stock and `SectionTally.RayScan == 0`.
- R3 `A_square_section_without_a_usable_profile_fails_by_name` — `SectionFromParametric` with
  `OuterWidthsMm = Array.Empty<double>()` ⇒ `Failure` contains
  `"parametric section has no usable support profile"`, `Section is null`.
- R4 `A_short_profile_fails_by_name` — 100 samples ⇒ same named failure.
- R5 `A_profile_with_a_non_finite_sample_fails_by_name`.
- R6 `An_axis_that_differs_from_the_measured_axis_fails_by_name` — `p.Axis` = +Y, measured +X.
- R7 `The_parametric_angle_of_a_square_matches_the_ray_classifier` — real scan of
  `40x40x4 P1`: both profiles 360 samples, `max|parametric-ray| <= 1e-3 mm`, parametric angle is a
  minimum direction of the ray profile, and `|Δ| mod 90 <= 0.01°` (see risk R1).
- R8 `The_parametric_angle_of_a_rect_matches_the_ray_classifier_to_0_01_degrees` — real scan of
  `60x40x3.2 P1`: `|Δ| <= 0.01°`, D1 = 40 (thin), D2 = 60, and the placed solid's **Z** extent is 40
  and **Y** extent 60 (not swapped ⇒ not exported rotated 90°).
- R9 (Domain, `tests/TPNA_V2.Domain.Tests/SectionProfileAngleTests.cs`)
  `The_rule_is_the_same_arithmetic_the_scan_path_uses` — for every i in 0..359,
  `FromMinimumIndex(i, 360)` equals the literal `i*2*PI/360*180/PI` normalised, bit-for-bit.
  `A_minimum_past_index_180_is_normalised_to_a_negative_angle` — index 200 ⇒ 20.0;
  index 300 ⇒ −60.0. `An_empty_profile_yields_no_angle` ⇒ `false`.

R3–R6 and R9 reference types that do not exist yet, so their first RED state is a **compile
failure** (`error CS0246`); that is recorded verbatim as RED evidence and stated as such in the
report rather than dressed up as a `Failed!` line. R1 is the behavioural RED with a real
`Failed!` line.

## 5. Expected cumulative suite totals

| suite | HEAD | expected after |
|---|---|---|
| Domain | 153 | 153 + 3 = **156** |
| Geometry.Import | 50 | 50 + 2 char + 7 = **59** |
| Cli | 65 | **65** (untouched) |

Geometry.Integration is **not run** (controller's gate, 115 total = 114 pass + 1 known failure).

## 6. Rollback point

Everything is uncommitted on `feat/occtsharp` at `192737c`. Rollback = `git checkout -- src/ tests/`
plus deleting the two new test files and the one new domain file
(`git status` lists them as untracked). No committed state, no `TestFiles/` change, no `out/` change
(the probe and logs live under the gitignored `out/`).

## 7. The angle-agreement probe (what proves it)

Two independent proofs, both recorded with **both numbers and the delta**:

1. **Probe binary** `out/gap4-probe` (already run, §2): imports a fixture, reads the parametric
   section, and runs the *production* ray recipe (COM line at the mid station + `CentreOffset`,
   exactly `PartExporter.Measure`'s lines) on the same solid; prints parametric angle, ray
   `ClassifySection` angle, their delta, and the per-sample profile difference. Raw logs
   `out/gap4-probe-*.log`.
2. **Test R7/R8** — the same comparison frozen as a regression test in the fast suite.

## 8. Risks

- **R1 — square sections are 4-fold degenerate.** `w(θ)` has four equal minima, so the angle is only
  defined modulo 90°. Measured: parametric 0 vs ray 90 on P1 with the profiles identical to
  `0.000000 mm`. Mitigation: assert sample-by-sample profile equality plus "mod 90" angle equality
  on squares, and the exact 0.01° equality on the rect, whose minimum is unique. Consequence for the
  product: a square part may be exported rotated by 0/90/180/270 about its own axis; for a square
  section that maps the solid onto itself (the stock envelope is identical either way). This is
  reported as a deviation from the brief's literal "within 0.01° on a square", with the numbers.
  Note the parametric path is *more* consistent than the ray path, whose tie-break is per-part
  floating-point noise.
- **R2 — a widened helper that still returns null moves the hang.** Mitigated by
  `ParametricSectionResult`: `TryRead` succeeding can never produce "no section, no failure". The
  decision is a pure function, so R3–R6 pin every refusal by name.
- **R3 — the parametric reader could throw on an exotic shape** and drop a part back to the ray
  sweep. Counted as `ReaderRefused`; the reachability contract ("a valid parametric section never
  reaches the ray path") still holds.
- **R4 — axis basis transfer.** The profile is built in `SectionBasis(p.Axis)`; the frame uses
  `SectionBasis(meas.Axis)`. Guarded by the `AxisAgreementCos` refusal (R6) instead of assuming.
- **R5 — rect exported 90° wrong** would be silent and expensive. Guarded by R8's Y/Z extent
  assertion (Z = thin = 40, Y = wide = 60).
- **R6 — test runtime.** One real ray scan costs 9.5–15.6 s; R7/R8 therefore use ONE part each
  (P1 of each group), not the whole job. The full-job test (R2) stays parametric and fast.
- **R7 — OCCT global state.** The new in-process fixture tests join `RealFixtureCollection`
  (`DisableParallelization = true`) for the reason documented in that file.

## 9. Non-goals

No change to tolerances, the nesting kernel, `ScanSection`/`ClassifySection` maths, `TestFiles/`,
the domain purity rule (the new file is pure math), or the recognition worker's own
`ProfileAngleDeg: 0` (out of scope: recognition is not the export path).

## 10. Outcome (measured after implementation)

- Every prediction held. The square job: **4 stocks / 19 solids written in 1.63 s** of CLI wall
  clock (was: killed at 300 s), `SectionTally.RayScan == 0`, no `[phase] scan progress` line in the
  export log.
- Angle agreement: rect **0.000000000°** (parametric 90.000000000 = ray 90.000000000), square
  **90.000000000° raw / 0.000000000° modulo 90** (the predicted 4-fold degeneracy, risk R1), with the
  two 360-sample profiles agreeing to **1.836E-007 mm**.
- Suite totals: Domain **159** (153 + 6), Geometry.Import **64** (50 + 14), Cli **65** (unchanged).
- PIPE unchanged: 5 solids, total volume 553481.590 mm³ = the sum of the five source part volumes to
  the last printed digit.
- Extra findings: all 7 **IGES** square parts also read parametrically (4–21 ms); every
  `45x45SigmaProfileFrame` part is still REFUSED by the reader (13 distinct radii / 18 plane normal
  directions) and therefore still takes the documented ray fallback — unchanged, and correctly not
  mistaken for a rectangle.
