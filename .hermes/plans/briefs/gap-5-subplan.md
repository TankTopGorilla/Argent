# Sub-plan — Gap 5: input the tool has never seen

Branch `feat/occtsharp`, HEAD `d237556`. Shell: git-bash; native tools take `C:/...` paths.
Brief: `.hermes/plans/briefs/gap-5.md` (read in full).

**This gap is measurement-first.** The probe matrix below is the plan. Everything after
§3 is PROVISIONAL: the fix list is not decided until the probes report. Any fix that the
probe table does not justify is dropped, and a shape the probe proves is already handled
correctly keeps only a pinning test.

Rollback point: `d237556` (nothing is amended, rebased or pushed; one commit on top).

---

## 1. Probe matrix (runs FIRST, before any `src/` or `tests/` edit)

Throwaway program at `scratch/gap5/` (never under `TestFiles/`; not in `TPNA_V2.sln`),
referencing `OcctSharp 8.0.1-preview.85` + `src/TPNA_V2.Geometry`. Each case is built as a
synthetic solid with the OCCT sketch/extrude/boolean API, written to a STEP file in
`%TEMP%/gap5/`, and pushed through `CadImporter.TryImport` →
`ParametricSectionReader.TryRead` → `ContourSectionReader.TryRead/TryClassify` → the 360-ray
fallback, i.e. exactly the stage order `PartRecognizer.Observe` uses, plus
`PartRecognizer.RecognizeBatch` for the end-to-end verdict.

| # | Shape | Built as | What must be true for a SAFE verdict |
|---|-------|----------|--------------------------------------|
| 1 | Hexagon tube, 3 mm wall | 6 outer + 6 inner segments, extruded 200 mm | Either a correct hexagonal family (it cannot be represented today) or a NAMED refusal. A `RECTANGULAR 39.0x45.0` "verified" profile is the failure case. |
| 2 | Oval tube | ellipse outer (50x30) + ellipse inner (wall 2), extruded | Refused by name — the domain has no elliptical profile. A `RECT`/`ROUND` verified profile is the failure case. |
| 3 | Open section (C-channel) | closed C polygon, no hole, extruded | Refused by name ("no bore" / open). Not measured as a tube. |
| 4 | Multi-cavity extrusion | square outer + two circular bores | Refused by name (multi-interval). |
| 5 | Weld bevel / grooved end | 40x40x4 square tube, one end cut by a 30° wedge | The bevel must NOT be reported as a SQUARE end. |
| 6 | Bent tube (90° elbow) | circular annulus revolved 90° about an offset axis | Refused by name; must not become a `ROUND` pipe whose "length" is the tube OD. |
| 7 | Very thin wall 0.5 mm | Ø32 tube, wall 0.5 | Either a correct `ROUND 32/0.5` or a named refusal. Silent 0.0/31.5-style wall is the failure case. |
| 8 | Solid bar at the same OD | Ø32 cylinder | Refused by name ("solid bar is not a tube"). |
| 9 | Tube with a large side hole | Ø32x2 pipe, Ø12 hole through both walls at mid-span | Refused by name, or a correct section with the hole treated as a cut feature. Not a tube whose span is the hole. |

Recorded per shape: import result (`Observed`/`NotSingleSolid`/`LoadFailed`),
`CountSubShapes(Face)`, the stage that terminated it, family/D1/D2/wall1/wall2/span,
the verdict string, and wall clock. The table goes in the report verbatim.

Synthetic solids are legitimate for this question ("does the classifier make a SAFE
decision"), and are NOT customer CAD — the report says so explicitly.

## 2. Phase C — batch

50 parts: the 9 probe shapes plus repeats of the 5 supported fixtures, written to one
directory with a generated `PartTable` CSV, run through `tpna nest --parts … --stock 6000`.
Baseline reference: 19 real fixture parts in ~2 s. Report the number; if it degrades
superlinearly, name where the time goes (stage timings from the probe) instead of
optimising.

## 3. PROVISIONAL fix list (only what the probes can justify)

| Where | Provisional change | Justified only if |
|-------|--------------------|-------------------|
| `src/TPNA_V2.Geometry/Recognition/ContourSectionReader.cs:478-516` | The `Math.Abs(d1-d2) <= 0.05` branch collapses to `FamilyRect` for any shape with unequal extents (hexagon: 0.866·D vs D; ellipse: 2a vs 2b). Add a named refusal for a section whose support-width profile is not a rectangle: a rectangle's support width along θ is `min(w1/|cosθ|, w2/|sinθ|)` with a single interior maximum at the diagonal; a hexagon/ellipse has a different shape. | Probe 1 or 2 shows a verified `RECT`/`ROUND` profile for a hexagon/ellipse and the added screen costs < ~5 ms. |
| `src/TPNA_V2.Geometry/Recognition/ParametricSection.cs:677-780` (`TryPlaneBody`) | Same question on the census side: 3 normal directions on a hexagon can form a perpendicular pair when the hexagon is oriented 30°. | Probe 1's stage trace reaches the census. |
| `src/TPNA_V2.Geometry/PartRecognizer.cs:199-208` (`MaxSectionFaces`) | NOT relaxed unless the probe shows the contour path measures the shape correctly and cheaply. A hexagon is 12 faces, already under 64, so the guard is not expected to be the blocker. | Only with a measured widened-path cost. |
| `src/TPNA_V2.Geometry/PartRecognizer.cs:302/389` (`AnalyzeEnds`) | A bevel end must not classify as SQUARE. Either the existing MITER path already catches it (probe 5, then pin it) or the end classifier needs a named REVIEW_REQUIRED. | Probe 5 shows `SQUARE`. |
| `src/TPNA_V2.Geometry/Recognition/SolidMeasurement.cs` (`DetectAxis`/`BodyCoverage`) | A bent tube must not reach a verified section. | Probe 6 reaches `Observed`. |

Explicit non-goals: no sigma shapes, no `TestFiles/` edits, no kernel/tolerance changes,
`TPNA_V2.Domain` untouched, no `dotnet format`, no `MaxSectionFaces` relaxation without a
correctness AND cost measurement.

## 4. RED tests (in `tests/TPNA_V2.Geometry.ImportTests/Gap5ShapeTests.cs`), in order

Each builds its own synthetic solid in the test (no fixture files, no `TestFiles/`), writes
STEP to a temp dir, and asserts the exact verdict — family + dimensions, or a refusal
reason substring. Literals are pinned from the shape's own construction (e.g. `45.0`,
`3.0`), never copied from a constant that produced them.

1. `Hexagon_tube_is_refused_by_name` (or `..._is_measured_as_a_hexagon` if the probe proves a safe family exists)
2. `Oval_tube_is_refused_by_name`
3. `Open_channel_is_refused_as_a_non_tube`
4. `Two_bore_extrusion_is_refused_as_multi_interval`
5. `Bevelled_square_tube_end_is_not_reported_as_square`
6. `Bent_tube_is_refused_as_non_prismatic`
7. `Half_millimetre_wall_is_measured_or_refused_but_never_zero`
8. `Solid_bar_is_refused_as_a_bar_not_a_tube`
9. `Side_hole_tube_is_refused_or_measured_with_no_wrong_span`
10. Pinning tests for whichever of the five supported families the probe proves are already
    correct (the brief's "a measured already-correct is a result"), each proven non-vacuous
    by mutating the implementation once (flip `SectionFamily`'s `"RoundPipe"`/`"Square"`
    literal) and pasting both results.

RED first: each test is written and run against the unmodified implementation, and its
failure is pasted, before the corresponding fix.

## 5. Expected cumulative suite totals

Baseline at `d237556` (controller-run): Domain 170 · Geometry.Import 64 · Cli 89 ·
Recognition.Isolation 68 · Desktop 37 · Geometry.Integration 115 (114 pass + 1 known
pre-existing failure, `IsolatedWorkerRealTests.ProseJunkStepIsHandledInsideTheChildProcessOnly`
— NOT touched).

Expected after: Domain 170 · Geometry.Import 64 + N · Cli 89 · Recognition.Isolation 68 ·
Desktop 37, where N = the number of Gap-5 tests written (provisionally 9–12). No existing
test may change count or weaken. `Geometry.Integration` is NOT run (controller gate).

## 6. Risks

- **The synthetic solids may not export cleanly.** `SketchProfile2d.Extrude` + `Shape.Cut`
  are the only builder APIs used; if a shape fails to build, it is reported as
  "could not construct", never as a classifier verdict.
- **The probe may show everything is already refused**, in which case Phase B adds tests
  only — that is a legitimate result and the report says so.
- **A widened path may be slow.** `MaxSectionFaces` exists because a 257-face profile cost
  190–240 s. No guard is widened without a measured cost.
- **Family literals are shared vocabulary.** `SectionFamily()` maps parametric names to the
  domain's `ROUND`/`SQUARE`/`RECT`; a new family must either be refused by name or mapped
  to a domain shape that genuinely exists — never invented.
- **Refusal-by-name must stay a `MeasurementFailed`, not a new status**: the domain model is
  out of scope and the status set is a protocol contract.

---

## 7. PROBE RESULT — what the measurement actually found (written after §1–2 ran)

Nine synthetic solids, 40/50/60 % stations, three real IGES fixtures timed. The provisional list
in §3 was wrong in one place and right in another, which is the point of measuring first.

| Shape | Before | After | Class |
|---|---|---|---|
| Hexagon tube 45/3 | **Observed, RectangularTube 38.971x44.138 wall 2.770** | MeasurementFailed "not a rectangular tube … 3 maxima per half turn … hexagonal" | FIXED |
| Oval tube 50x30/2 | **Observed, RectangularTube 29.982x49.876 wall 2.000** | MeasurementFailed "… curved (elliptical/oval) outline" | FIXED |
| Bent tube 90° D32x2 | **Observed, RoundPipe 31.973 wall 1.998 length 164.049** | MeasurementFailed "cross-section is not the same along the part … bent or tapered" | FIXED |
| D32x2 + D12 cross-hole | MeasurementFailed "1 loop and no bore" (380 s) | Observed, RoundPipe 31.973 wall 1.998 length 300.000 (70 ms) | FIXED |
| Square tube + 30° bevel | Observed, Square 40x40x4, ends SQUARE + **MITER 30.000°**, profile min -23.094 | unchanged | ALREADY CORRECT (pinned) |
| D32 tube, 0.5 mm wall | Observed, RoundPipe 31.973 wall 0.500 | unchanged | ALREADY CORRECT (pinned) |
| Solid bar D32 | MeasurementFailed (ray path, 74 s) | unchanged | ALREADY CORRECT / slow (pinned at the cut) |
| Open C-channel | MeasurementFailed (ray path, 153 s) | unchanged | ALREADY CORRECT / slow (pinned at the cut) |
| Two-bore extrusion | MeasurementFailed "multiple material intervals" (6.5 s) | unchanged | ALREADY CORRECT (pinned at the cut) |

Design change forced by the evidence: the rectangle screen is a **support-width peak count**, not a
count of straight runs. The first implementation counted straight polyline runs and called the oval
a "63-sided polygon" — correct refusal, useless name. Width peaks per half turn are a property of
the SHAPE (1 = curved, 2 = rectangle, 3 = hexagon), independent of polyline density.

The prismatic gate also had to be terminal rather than a fall-through: a fall-through would hand the
hexagon/oval/bent part back to the ray width model, which is the code that mis-measured them.

Deliberately NOT changed: the ray fallback still runs for the bar / channel / multi-bore shapes
(74 s / 153 s / 6.5 s to a correct refusal). Making the contour verdict terminal for those would
change sigma's review reason, which
`ContourSectionIntegrationTests.Sigma_is_refused_by_the_contour_reader_in_seconds` pins to the
face-count screen ("cannot be laser cut"). Measured cost is reported; the fix is a separate decision.
