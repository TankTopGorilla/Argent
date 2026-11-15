# Brief — 3D preview of the nest result (F)

**Status:** requested by the user 2026-11-15. Not started. Not yet dispatched.

**Goal.** A 3D view in the desktop that shows a nested stock bar with the real part geometry on it, so
an operator can see that the product's "true to the geometry" claim is real without opening CAD.

## Why this is not a small feature, and why it is still cheap

There is **no 3D code anywhere** in `src/TPNA_V2.Desktop/`. A grep for
`Viewport3D|Model3D|MeshGeometry3D|PerspectiveCamera|HelixToolkit` returns nothing. `ResultsView.xaml`
is a 2D `ItemsControl` of coloured rectangles on a bar line. So this is new, not a switch to flip.

It is cheap because of two facts:

1. **WPF already ships the renderer.** `System.Windows.Media.Media3D` (`Viewport3D`, `MeshGeometry3D`,
   `PerspectiveCamera`, `AxisAngleRotation3D`, `DirectionalLight`) is in `PresentationCore` /
   `WindowsBase`, already referenced by every WPF app. Zero new packages.
2. **The worker already reads the solids.** `PartExporter` writes STEP from a live OCCT shape per
   placement. Tessellating the same shape into a triangle list is a few lines of `BRepMesh_IncrementalMesh`
   + `Poly_Triangulation`, in the process that already owns the geometry.

## The two constraints that decide the architecture

- **No new NuGet in `TPNA_V2.Desktop`.** It currently has zero `PackageReference` and that stays true.
  No HelixToolkit, no SharpDX, no Veldrid.
- **The desktop must not reference OCCT / `TPNA_V2.Geometry`.** The worker carries its own
  `Geometry.dll` on purpose — that isolation is why a malformed STEP kills the worker and not the UI.
  A 3D view must not create the first UI→OCCT edge. **The UI must never open a STEP file.**

So the split is forced: **the worker tessellates, the desktop only draws floats.**

## Payload contract (the part to get right first)

Emitted next to the STEP files by the export step, one file for the whole run:

```jsonc
{
  "schema": 1,
  "stocks": [
    {
      "file": "RectangularTube-40x40x4_1_001.step",
      "lengthMm": 6000.0,
      "bodies": [
        {
          "partId": "P3-40x40x4",
          "instance": 12,
          "colourKey": 3,          // index into the same palette ResultsView uses
          "startMm": 1200.0,
          "lengthMm": 455.0,
          "vertices": [/* x,y,z floats, part-local or stock-local: pick one and say so */],
          "indices":  [/* 0,1,2, 0,2,3, ... */]
        }
      ]
    }
  ]
}
```

Rules that matter:

- **Stock-local coordinates**, so the view needs no per-body transform and the stock box is trivially
  `(0..L, -y..y, -z..z)`. State the axis convention in the file itself (`"axis": "x"`).
- **One palette, two screens.** `colourKey` resolves through the same table the Results bars use, so a
  part is the same colour in 2D and 3D. Do not invent a second palette.
- **Feature-flagged.** A checkbox in Setup (persisted in `AppSettings`) turns mesh emission on. Bench
  runs must pay nothing; a 40-stock job should not carry megabytes it never displays.
- **Size guard.** Measure before shipping. A coped 40×40×4 with ~2 k triangles is fine; 19 parts ≈
  40 k triangles. If a full rack exceeds ~500 k triangles or a few MB, decimate per body or emit one
  stock at a time and load lazily. **Report the measured number, do not guess it.**

## View scope for v1

- One stock at a time: a stock selector, orbit (drag), zoom (wheel), reset.
- Translucent stock outline box, so the remnant at the right end is obvious.
- Shared cuts marked in the same red `#C62828` the 2D bars use.
- Parts in palette order; a legend naming part id → colour.
- Empty/failed state must be honest: `3D preview unavailable for this export` — never a blank viewport.

**Not in v1:** CSG animation of the saw cut, per-face picking, section planes, nesting-order animation,
shaders, GPU tessellation, shadows, measurement tools.

## Testability (this is the part that gets skipped — do not skip it)

- `--selftest` must render the 3D screen from a **synthetic** mesh built in code (a box + a couple of
  tubes). No CAD, no worker, no file. This keeps the existing smoke contract honest and means CI
  exercises the viewport.
- The mesh payload needs a serialisation round-trip test with a hand-built body (assert vertex count,
  index count, and that indices are in range).
- A malformed/absent payload test: the view reports the honest message, does not throw.
- **Mutation-check the wiring.** The HD-1 lesson from 2026-11-15: the pure function was tested, the
  call to it was not, and emptying the call left 299 tests green while the feature was dead. Whatever
  seam loads the payload into the view must have a test that fails when the seam is removed.

## File ownership (set at dispatch time)

- New: `src/TPNA_V2.Application/PreviewMesh.cs` (+ DTOs), `src/TPNA_V2.Desktop/Views/PreviewView.xaml(.cs)`,
  `src/TPNA_V2.Desktop/ViewModels/PreviewViewModel.cs`, `tests/TPNA_V2.Desktop.Tests/Preview*.cs`.
- Touched: `PartExporter` (mesh emission behind the flag), `SmokeRun` (new screen), `SetupViewModel`
  (one checkbox), `AppSettings` (one bool).
- The child must write `.hermes/plans/briefs/preview-3d-subplan.md` before any edit, per the standing rule.

## Definition of done

A published-copy run on the 19-part SQ fixture shows four stock bars in 3D with 19 real solids, the
remnant visible on each, and a measured load time; `--selftest` renders the screen with a synthetic
mesh; suites green; no new `PackageReference`; `grep -r Viewport3D src/TPNA_V2.Desktop` finds only the
new view.
