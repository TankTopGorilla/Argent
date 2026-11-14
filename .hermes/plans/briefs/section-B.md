# Phase B brief — `SectionContour`: pure contour geometry (stitch + normalise + bridge)

**Read this brief in full, then write your own sub-plan before touching any product code.**

> **This brief was REGENERATED after Phase A's measured findings** (`docs/section-contour-spec.md`).
> It replaces an earlier version that wrongly assumed `CopyPolylines` returns finished closed loops.
> Read that spec — it is 318 lines of measured fact and it is the ground truth for this phase.

## Repo facts (do not re-derive)

- Root: `C:/Users/Berke/Desktop/TPNA_V2`, branch `feat/occtsharp`, HEAD `ad58273` (Phase A committed).
- Shell is **git-bash** (POSIX). Native tools need `C:/...` paths, not `/c/...`.
- Target project: `src/TPNA_V2.Geometry` (`net10.0-windows`, OcctSharp 8.0.1-preview.85).
- Test project for this phase: **`tests/TPNA_V2.Geometry.ImportTests`** (fast, no CAD — its baseline is
  exactly **9** passing tests before your work; verify with your own run).
- The existing 360-sample θ basis: `SolidMeasurement.SectionBasis(axis)` returns
  `((double X,Y,Z) U, (double X,Y,Z) V)`; `EndProfileBuilder.Samples == 360`.
- `SectionObservation.OuterWidths` stores **support WIDTH** `w(θ) = ρ(θ) + ρ(θ+180°)` — a Ø32 tube
  stores **32**, not 16. Your `SupportWidths` must match that convention exactly.

## Mandated first step

Write `.hermes/plans/briefs/section-B-subplan.md` with: exact type signatures, the pure-math test list,
the stitching algorithm, and the rollback point. **No file under `src/` may be edited before that
sub-plan exists.** Report its path.

## Why this phase is pure

The point of the refactor is that section reasoning must be testable **without the native kernel**.
So everything here takes **numbers**, never `Shape`. Phase C is what bridges CAD → numbers.

## Deliverable 1 — `src/TPNA_V2.Geometry/Recognition/SectionContour.cs`

Types (namespace `TPNA_V2.Geometry.Recognition`). Names/shapes are fixed; phase C compiles against them.

```csharp
/// <summary>One open polyline as returned by a section cut, in the section plane's 2D frame.</summary>
public sealed record ContourEdge(ImmutableArray<(double U, double V)> Points);

/// <summary>A closed 2D loop in the section plane, millimetres. Orientation is normalised.</summary>
public sealed record ContourLoop(ImmutableArray<(double U, double V)> Points, bool IsOuter);

/// <summary>Every loop of one cross-section plus how it was obtained.</summary>
public sealed record SectionContour(
    ImmutableArray<ContourLoop> Loops,
    string Source);   // "section-edges" for the contour cut

/// <summary>Contour geometry. Pure arithmetic — must compile with OcctSharp removed.</summary>
public static class SectionContourMath
{
    /// <summary>Tolerance (mm) for treating two edge endpoints as the same vertex. Absorbs float
    /// noise only — Phase A measured joint gaps <= 2.9E-09 mm after chaining at 1E-4.</summary>
    public const double StitchToleranceMm = 1e-4;

    /// <summary>
    /// Chains open edges into closed loops by endpoint identity. Throws ArgumentException naming
    /// the problem when an edge set cannot be closed (a real defect, never silently dropped).
    /// </summary>
    public static ImmutableArray<ContourLoop> Stitch(
        ImmutableArray<ContourEdge> edges, double toleranceMm = StitchToleranceMm);

    /// <summary>Signed area; positive = counter-clockwise (shoelace).</summary>
    public static double SignedArea(ContourLoop loop);

    /// <summary>Reverses winding to CCW; returns an already-CCW loop unchanged.</summary>
    public static ContourLoop NormalizeCcw(ContourLoop loop);

    /// <summary>
    /// Normalises a full loop set: the LARGEST-area loop becomes the outer loop and is made CCW;
    /// every other loop is classified by containment (point-in-polygon against the outer loop) and
    /// made CW. Winding from the cut is never trusted.
    /// </summary>
    public static ImmutableArray<ContourLoop> NormalizeOrientation(ImmutableArray<ContourLoop> loops);

    /// <summary>Axis-aligned extents: (MinU, MaxU, MinV, MaxV).</summary>
    public static (double MinU, double MaxU, double MinV, double MaxV) Extents(ContourLoop loop);

    /// <summary>
    /// Resamples a closed loop to exactly <paramref name="samples"/> points evenly spaced by ARC
    /// LENGTH, starting at the point closest to the +U direction from the loop centroid.
    /// </summary>
    public static ImmutableArray<(double U, double V)> Resample(ContourLoop loop, int samples);

    /// <summary>
    /// Radial support width per theta bin measured from the centroid: w(theta) = rho(theta) + rho(theta+180).
    /// SAME convention as SectionObservation.OuterWidths (a O32 tube yields 32.0 everywhere).
    /// </summary>
    public static double[] SupportWidths(ContourLoop loop, int samples);
}
```

### Requirements the tests must pin

1. **`Stitch`** — four edges forming a square close into **one** loop; two arcs + two lines (a pipe)
   close into **one**; duplicated/coincident endpoints within 1e-4 stitch; an edge chain with a
   **deliberate 1 mm gap** throws `ArgumentException` naming the gap (never returns a partial loop).
   Edges handed over **out of order and with mixed directions** must still stitch.
2. **`SignedArea`** — CCW unit square = `+1`; the same reversed = `-1`.
3. **`NormalizeCcw`** — reverses a CW loop; leaves a CCW loop point-identical.
4. **`NormalizeOrientation`** — given an outer loop **already CW** (as SQ45 actually arrives) plus an
   inner loop, returns outer CCW `IsOuter=true` and inner CW `IsOuter=false`. Also handles the PIPE
   case where **both** arrive CCW and the "inner" must become CW purely by the containment/size rule.
5. **`Extents`** — a `45 x 41` rectangle reports those extents; a radius-16 circle reports `+-16`.
6. **`Resample`** — exactly `samples` points; consecutive spacing constant within 1e-6 on a circle;
   first point nearest `+U`.
7. **`SupportWidths`** — **circle R16 -> every bin `32.0` (+-1e-6)**; **square 45x45 -> bin at theta=0 is
   `45.0`, bin at 45 degrees is `45*sqrt(2) ~= 63.64`** (+-0.05). These two anchors prove the bridge
   matches `OuterWidths`; if they are wrong the whole refactor silently mis-measures.
8. **Degenerate** — fewer than 3 points, or zero area, throws `ArgumentException` naming the problem.

### Where it may NOT go

- No `Shape`, `GpPoint`, or any `OcctSharp` type in this file — it must compile if the package were
  removed.
- Do **not** wire into `PartRecognizer` (phase D) and do **not** call `CreateSection` (phase C).
- Do **not** change any existing tolerance constant (`FlatFitResidualMm`, `ConstantToleranceMm`,
  `MaxSectionFaces` all stay).

## Tests — `tests/TPNA_V2.Geometry.ImportTests/SectionContourMathTests.cs`

TDD: write each test, run it, see RED, implement, see GREEN. Report the actual RED and GREEN
`Passed!/Failed!` lines. Synthetic loops only — plain tuples, no fixtures, no files.

Minimum **8 `[Fact]`s** (one per numbered requirement).

## Verification you must run

```bash
dotnet test tests/TPNA_V2.Geometry.ImportTests -c Release --nologo
```
Expected: `Passed! - Failed: 0, Passed: 9+<yours>, ...`. Report the exact line.

Do **not** run `TPNA_V2.Geometry.IntegrationTests` — tens of minutes, controller's gate.

## Ground rules

- No tolerance changes, no `TestFiles/` edits, no `dotnet format`.
- Do not `git add -A`; stage exactly your two new files.
- If a requirement is mathematically impossible as written, **report it** instead of quietly changing
  it. An explained deviation is fine; a silent one is a defect.

## Commit contract

```
src/TPNA_V2.Geometry/Recognition/SectionContour.cs
tests/TPNA_V2.Geometry.ImportTests/SectionContourMathTests.cs
```
Message: `feat(geometry): stitch, orient and resample section contours (phase B)`

## Final report format

```
SUB-PLAN: .hermes/plans/briefs/section-B-subplan.md
COMMIT: <sha> <subject>
RED:    <the failing line you actually saw>
GREEN:  <the passing line you actually saw>
CASES:  <tests added, and the new project total>
STITCH: <how many edges -> loops on your synthetic cases; confirm out-of-order + mixed direction works>
DEVIATIONS: <numbered list with reasons, or "none">
UNVERIFIED: <or "none">
```
