# TODO — next session

**Branch:** `feat/occtsharp` @ `8458130` · **master** untouched @ `a6f8511`
**Status doc:** `docs/occtsharp-migration-status.md` · **Handbook:** `HANDBOOK.md` §11/§12

---

## P0 — Section-by-contour recognition (the one thing that ends the ray fallback)

**Why.** The full CAD gate still takes 45+ min because **IGES square/rect fixtures** (18 faces,
flat sides stored as `BSplineSurface`, corners as revolution bands) are rejected by the parametric
reader and fall into the 360-ray scan: measured **28 s and 95 s in `centre-offset` alone**, then a
full sweep at up to 450 ms/ray.

**The insight (already proven by our own RE, no new RE needed).**
`TubesT_Extraction/RECOGNITION.md` §5.1: TubesT extracts the cross-section as a **2D contour
polyline** (`TRawContour`, `PolylineListToTRawContour`, `FContour2DIsCCW`, `TPolyInterProfile`) and
never asks "is this face a cylinder?". `RECOMMENDATIONS.md` already ranked this **A7 "YES
(candidate #1)"** and we never adopted it. Our face-type census is the design defect: it is
format-dependent, so STEP passes and IGES does not.

**Spike first (≈15 min, do this before writing production code).**
`OcctSharp.TechnicalDrawing` already exposes:

```csharp
static Shape CreateSection(Shape shape, GpPlane plane, Boolean approximate = true)
static IReadOnlyList<DrawingPolyline> CopyPolylines(Shape shape, Int32 samplesPerCurve = 24)
// DrawingPolyline(IReadOnlyList<GpPoint> Points, Boolean Closed)
```

Spike target: cut `P1-45x45x2.igs` (SQ45) perpendicular to its axis, `CopyPolylines`, and check the
polygon reproduces **45.000 / 41.000 mm** walls to **≤ 0.1 mm**, and the Ø32 pipe reproduces
**32 / 28**. Try `approximate: false` and a larger `samplesPerCurve` if the coarse polygon misses.

**If the spike passes**, replace the gate:

1. `SectionContour` — cut with `CreateSection`, `CopyPolylines` → loops, **normalise CCW**, resample
   into the existing 360-sample θ basis.
2. Classify from the **contour** (outer + inner loop): ROUND / SQUARE / RECT / multi-interval.
   Multi-interval (sigma) then becomes a natural verdict, not a face-count special case.
3. Keep the face census as a **fast path only**, never the gate.
4. Delete or demote `MaxSectionFaces` — it becomes redundant once classification is contour-based.

**Acceptance**
- IGES SQ45 + IGES Ø32 pipe: `Observed`, correct family, walls within 0.1 mm, **< 1 s each**.
- IGES and STEP twins agree on section and length (existing test `Step_and_iges_twins_agree_on_every_measurement`).
- SQ `plan.json` **still** `6ee485e3…` (byte-identical).
- `ExtentIdentityTests` 5/5, `ParametricPipeTests` 6/6 stay green.
- **Full Geometry gate completes** — that is the real proof.

**Then:** finish P8 (publish + temp-copy `--selftest`/`--smoke`, four fixtures through the
published app, PIPE stock re-reads as 5 solids with 0 common volume), update `§11`, tag, merge.

---

## P1 — smaller, known items

| Item | Note |
|---|---|
| Miter/cope **shared cuts** | needs `EndCut` handedness; square/square already works |
| `EndCut` handedness | part whose ends differ must export correctly or be refused by name |
| Publish layout re-verify | script now copies `worker/occt/` + `worker/licenses/`; not yet run on this branch |
| Real shop jobs | first non-fixture customer files; the actual product proof |

---

## Not to redo (settled this session)

- **Sigma is out of scope** — cannot be laser cut. Refused in ~1 s by the topology screen.
- **Cope ends** are measured from patch surfaces (`ProfileKind=BOUNDARY`), never a fitted plane.
  Verified: extent `790.5694` = span exactly; exported PIPE stock = 5 solids, common volume `0.000000 mm³`.
- **Surface-type enums are not portable** (STEP `Cylinder`/`Plane` vs IGES
  `SurfaceOfRevolution`/`BSplineSurface` for identical geometry). Never gate logic on the enum.
- **Do not run the full gate with piped output** — `| grep`/`| tail` buffers until exit and hides
  progress. Redirect to a file (`> out/gate.log 2>&1`) and tail it.
- `InspectRadius()` casts to `Geom_Circle` and throws on revolution surfaces — measure radius
  geometrically (distance from point to axis line).
