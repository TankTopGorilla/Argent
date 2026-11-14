# Plan — Section-by-contour recognition (retire the ray fallback)

**Date:** 2026-11-14 · **Branch:** `feat/occtsharp` · **Start HEAD:** `45efad7`
**Source of truth:** this file. Phase briefs under `.hermes/plans/briefs/section-*.md` are DERIVED —
if this plan changes, regenerate the affected brief.

---

## Goal

Recognise a tube/profile cross-section from its **2D contour** (the way TubesT does) instead of from a
per-face surface-type census, so STEP and IGES behave identically, unsupported shapes fail fast, and
the full Geometry gate stops taking 45+ minutes.

## Current context (measured, not assumed)

| Fact | Value | Evidence |
|---|---|---|
| Full gate symptom | IGES square/rect → ray fallback | `docs/occtsharp-migration-status.md` |
| Ray scan cost | up to **450 ms/ray**, 360 rays | measured this session |
| `centre-offset` alone on IGES SQ | **28 s and 95 s** | `out/gate2.log` |
| STEP pipe faces | 6 (`Cylinder` ×4, `Plane` ×2) | probe |
| IGES pipe faces | 6 (`SurfaceOfRevolution` ×4, `BSplineSurface` ×2) | probe |
| IGES square faces | 18 (revolution + BSpline only) | probe |
| Sigma faces | **257** (151 cylinders) | probe |
| Test discovery at start | **110** tests in `TPNA_V2.Geometry.IntegrationTests` | `--list-tests` |
| Cope fix (do not regress) | extent `790.5694` = span; exported stock 5 solids, common vol 0.000000 mm³ | commit `0398949` |

**Root cause.** `ParametricSectionReader.TryRead` classifies each face by `SurfaceGeometryType`. That
enum is **not portable**: the same Ø32 pipe is `Cylinder`+`Plane` as STEP and
`SurfaceOfRevolution`+`BSplineSurface` as IGES. Every IGES part therefore fails the parametric gate
and falls into the ray scan.

**The reference design (already extracted, no new RE).**
`TubesT_Extraction/RECOGNITION.md` §5.1: TubesT extracts the section as a **2D contour polyline**
(`TRawContour`, `PolylineListToTRawContour`, `FContour2DIsCCW`, `TPolyInterProfile`), normalises
orientation, and never asks what surface a face is. `RECOMMENDATIONS.md` ranked this **A7 "YES
(candidate #1)"** — never adopted.

## Approach (3 sentences)

Cut the solid with a plane perpendicular to its axis, take the resulting loops as 2D polylines,
normalise to CCW. Classify the section from those loops (outer + inner) by geometry alone: ROUND /
SQUARE / RECT / multi-interval. Keep the existing face census as a **fast path** for STEP, never as
the gate — a contour verdict that disagrees with the census wins, because the contour is what both
formats share.

### Phase A corrected four of this plan's assumptions (measured, `docs/section-contour-spec.md`)

1. **`CreateSection` returns bare EDGES** — 0 faces, 0 wires. `GetSubShapes(ShapeKind.Wire)` finds
   nothing.
2. **`CopyPolylines` returns one OPEN polyline per edge**, never a loop; count always equals the edge
   count (4→2 loops, 16→2, 255→6) and `Closed` was `false` on every polyline ever observed. **Edge
   stitching is therefore a required, accuracy-critical step**, not an optimisation.
3. **Winding is unreliable** (PIPE loops CCW, SQ45/RECT CW, sigma mixed), so orientation must be
   normalised from geometry: largest loop → CCW, contained loops → holes (CW), by containment test.
4. **Holes are real** — tube = 2 loops, sigma = 6. Multi-interval is a **loop-count** verdict
   (`loops > 2`), not a face-census special case.

Production settings from the spike: **`approximate: true`, `samplesPerCurve: 64`** → max Δ **0.0099 mm**
on all six fixtures (10× margin); `128` gives 0.0024 mm at double the points. Section cost 2–6 ms STEP,
55–215 ms IGES, so the < 1 s budget holds. STEP and IGES twins measured **identical**.

---

## Phases

Each phase is one subagent. **Every subagent writes its own sub-plan first**
(`.hermes/plans/briefs/section-<phase>-subplan.md`) and changes no product code before that file
exists. The controller reviews each sub-plan against this plan before that phase's code is accepted.

| Phase | Deliverable | Gate |
|---|---|---|
| **A** | **Spike + spec doc.** Prove `CreateSection` + `CopyPolylines` reproduce real dimensions on IGES and STEP; write `docs/section-contour-spec.md` | Spike prints measured vs expected, ≤ 0.1 mm; spec doc committed |
| **B** | `SectionContour` — pure contour extraction + CCW normalisation + θ resampling into 360 samples | Unit tests on synthetic loops (no CAD); `Loop` math proven |
| **C** | `ContourSectionReader` — classify ROUND/SQUARE/RECT/multi-interval from loops | Real fixtures: STEP **and** IGES twins agree; sigma → multi-interval |
| **D** | Wire it into `PartRecognizer` as the gate; demote face census to fast path | IGES SQ/rect < 1 s; sigma < 1 s; SQ hash unchanged |
| **E** | Retire dead paths, full gate green, docs + handbook | **Full 110+ test gate completes** |

**A is a hard prerequisite.** It is the only phase that can invalidate the approach; if
`CreateSection` cannot reproduce 45.000/41.000 to 0.1 mm, phases B–D are void and we stop there.

## Constraints every phase inherits

- Never gate logic on `SurfaceGeometryType` — it is format-dependent. Geometry only.
- `TPNA_V2.Domain` stays pure: no OCCT types, no `Shape`.
- `SectionContour` (phase B) must be **pure arithmetic** — it takes points, not `Shape`, so it is
  testable without the native kernel.
- **No tolerance changes.** `FlatFitResidualMm = 0.05`, `ConstantToleranceMm = 0.05`,
  `MaxSectionFaces = 64` stay as they are unless a phase explicitly argues for a change.
- Do not touch `TestFiles/`.
- Do not run the whole gate piped (`| grep`) — redirect to a file; piping buffers until exit.
- The cope fix (`0398949`) and `ExtentIdentityTests` must stay green.
- SQ `plan.json` must stay byte-identical: `6ee485e39b33d666cee8c263a883ae7045b1535e29b7cfd63cd6b1bdb21f26f2`.

## Risks

| Risk | Mitigation |
|---|---|
| `CreateSection(approximate: true)` gives a coarse polygon | Phase A tests `approximate: false` and denser `samplesPerCurve`; reported as the phase's key measurement |
| Section plane misses a coped/mitered end | Phase D keeps the station-span/profile path untouched — this change is about the **section**, not the ends |
| Contour verdict disagrees with census on STEP | Contour wins; the divergence is recorded as evidence, not silently resolved |
| Ray fallback removal breaks a dependent test | Phase D runs `ExtentIdentityTests` + `ParametricPipeTests` explicitly |
| σ (sigma) newly accepted by contour logic | Multi-interval is an explicit contour verdict → still refused |

## Rollback

Per-phase commits. `master` stays at `a6f8511`; `feat/occtsharp` can be reset to `45efad7` at any
point without touching master.
