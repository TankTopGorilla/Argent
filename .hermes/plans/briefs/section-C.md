# Phase C brief — `ContourSectionReader`: CAD section → `ParametricSection`

**Read this brief in full, then write your own sub-plan before touching any product code.**

> Regenerated for Phase C. Ground truth for the numbers: `docs/section-contour-spec.md` (Phase A,
> measured). Available pure math: `src/TPNA_V2.Geometry/Recognition/SectionContour.cs` (Phase B).

## Repo facts (do not re-derive)

- Root: `C:/Users/Berke/Desktop/TPNA_V2`, branch `feat/occtsharp`, HEAD `aa95ef2`.
- Shell is **git-bash** (POSIX); native tools need `C:/...` paths.
- `TPNA_V2.Geometry` (`net10.0-windows`) references OcctSharp 8.0.1-preview.85.
- Fast suites: `ImportTests` = **24** passing, `Domain` = 151, `Cli` = 52, `Isolation` = 68,
  `Desktop` = 37. Verify with your own run before you start.
- Integration suite has **110** tests at start; do **NOT** run it (tens of minutes, controller's gate).

## Mandated first step

Write `.hermes/plans/briefs/section-C-subplan.md` with: exact method signatures, which existing types
you reuse vs add, the RED tests and their expected values, and the rollback point. **No `src/` edit
before it exists.** Report its path.

## What you are building

`src/TPNA_V2.Geometry/Recognition/ContourSectionReader.cs` — the CAD→numbers bridge:

```csharp
public static class ContourSectionReader
{
    /// <summary>Production sampling from Phase A's measurements (delta <= 0.0099 mm, 10x margin).</summary>
    public const bool Approximate = true;
    public const int SamplesPerCurve = 64;

    /// <summary>
    /// Cuts <paramref name="shape"/> with a plane perpendicular to <paramref name="axis"/> at
    /// <paramref name="stationMm"/> and returns the normalised contour. Returns false with a
    /// named reason (never throws for a geometry verdict; DO let NativeEnvironmentException out).
    /// </summary>
    public static bool TryRead(
        Shape shape,
        (double X, double Y, double Z) axis,
        double stationMm,
        out SectionContour? contour,
        out string? reason);

    /// <summary>
    /// Classifies a normalised contour into the existing ParametricSection contract.
    /// Pure: no CAD types. Returns false with a named reason when the loops cannot be classified.
    /// </summary>
    public static bool TryClassify(
        SectionContour contour,
        (double X, double Y, double Z) axis,
        int bodyFaceCount,
        double axisExtentMm,
        out ParametricSection? section,
        out string? reason);
}
```

### Requirements

1. **`TryRead` must stitch.** `CreateSection` gives bare edges and `CopyPolylines` gives one OPEN
   polyline per edge — never assume a loop arrives. Convert each polyline's 3D points into the
   section plane's `(u, v)` frame using `SolidMeasurement.SectionBasis(axis)`, then call
   `SectionContourMath.Stitch`, then `NormalizeOrientation`.
2. **Plane origin.** Only `(axis, station)` matters, but the origin must be a point the plane passes
   through. Derive it from the axis and station — **do not** use the world origin, the part's COM, or
   a bounding-box centre. Phase A measured that a COM anchor is wrong for mitered prisms (a
   "largest polyline centroid" anchor drifted 58 mm). A two-pass cut (first cut → extent centre →
   refit) reached residual 0.0–1.4e-14 mm; use that or document an equally exact alternative.
3. **`Section` must be exactly planar.** Phase A measured ≤ 3.3e-14 mm off-plane, so projecting to
   `(u, v)` is lossless. Assert this in a probe/test rather than assuming it silently.
4. **Classify by geometry, in this order:**
   - `ROUND` — outer loop is a circle within tolerance: the support-width profile of the outer loop
     is constant (max−min ≤ 0.05 mm across all 360 samples). `D1 = D2 = the constant width`.
   - `SQUARE` — outer extents equal within 0.05 mm **and** the corners are (nearly) square: the
     support-width maximum equals `extent · √2` within 2 %.
   - `RECT` — extents differ by more than 0.05 mm, no multi-interval evidence.
   - **multi-interval** (`loops > 2`) — refuse with a reason naming the loop count. This replaces the
     `MaxSectionFaces` special case as the *semantic* verdict; do not delete that constant yet
     (phase E does).
   - anything else → refuse with a specific reason.
5. **Walls.** `Wall1Mm` / `Wall2Mm` come from the inner loop: `(D1 − innerD1) / 2` and
   `(D2 − innerD2) / 2`. A single-loop section has no inner loop → refuse (a tube needs a bore) unless
   the loop count is 1 and you can justify it in the sub-plan.
6. **`OuterWidthsMm` / `InnerWidthsMm`** must be filled from
   `SectionContourMath.SupportWidths(loop, 360)` — same convention as `ScanSection` (a Ø32 tube
   yields 32.0 everywhere). Do **not** derive them from `Extents`; the existing consumers compare
   these arrays sample-by-sample against ray-scanned profiles.
7. **`BodyFaceCount` / `AxisExtentMm`** are passed in by the caller (phase D measures them); do not
   compute them here.
8. **Fail closed.** Every refusal is a `false` + a reason string starting with `contour:`. Never
   return a fabricated section, never a zero-size one, never NaN.

## Tests — `tests/TPNA_V2.Geometry.ImportTests/ContourSectionReaderTests.cs`

`TryClassify` is **pure**, so test it here with hand-built `SectionContour` loops (no CAD):

| Case | Expected |
|---|---|
| circle R16 outer + R14 inner, 1 hole | `ROUND`, D1=D2=32.0 (±0.01), walls 2.0 (±0.01) |
| square 45 outer + 41 inner | `SQUARE`, D1=D2=45.0, walls 2.0 |
| rect 60×40 outer + 53.6×33.6 inner | `RECT`, D1/D2 = 60/40 (either order), walls 3.2 |
| **6 loops** (sigma shape) | `false`, reason mentions the loop count |
| single loop, no bore | `false`, named reason |
| zero-area / 2-point loop | `false` or `ArgumentException` — assert whichever your sub-plan chooses |

Minimum **6 `[Fact]`s**. TDD: RED first, report the real lines.

**Real-CAD `TryRead` tests are NOT yours** — they belong in the integration suite and phase D runs
them. Keep this phase's suite fast and CAD-free.

## Verification you must run

```bash
dotnet test tests/TPNA_V2.Geometry.ImportTests -c Release --nologo   # expect 24 + yours
dotnet build TPNA_V2.sln -c Release                                  # 0 errors
```

## Ground rules

- No tolerance-constant changes. No `TestFiles/` edits. No `dotnet format`.
- Stage exactly your two files — **never `git add -A`** (the controller already made that mistake once
  this session and it swept 100+ untracked plan files).
- `SectionContourMath` is Phase B's; you may **call** it, not change it. If you believe it has a bug,
  report it — do not edit it.

## Commit contract

```
src/TPNA_V2.Geometry/Recognition/ContourSectionReader.cs
tests/TPNA_V2.Geometry.ImportTests/ContourSectionReaderTests.cs
```
Message: `feat(geometry): classify a cross-section from its contour (phase C)`

## Final report format

```
SUB-PLAN: .hermes/plans/briefs/section-C-subplan.md
COMMIT: <sha> <subject>
RED:    <failing line seen>
GREEN:  <passing line seen>
CASES:  <added / new ImportTests total / IntegrationTests unchanged at 110>
CLASSIFY: <one line per case: family + D1/D2 + walls>
DEVIATIONS: <numbered, or "none">
UNVERIFIED: <or "none">
```
