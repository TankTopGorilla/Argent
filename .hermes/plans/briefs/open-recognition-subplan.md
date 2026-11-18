# Sub-plan — Phase 2: recognise and MEASURE a supported open profile (channel, equal-leg angle)

**Parent:** `.hermes/plans/2026-11-14_233311-open-section-nesting.md` §4 Phase 2 + §8 (D1–D5, not reopened).
**Brief:** `.hermes/plans/briefs/open-recognition.md`.
**Rollback point:** `f21922f` (branch `feat/occtsharp`, clean tree at dispatch). `git reset --hard f21922f` undoes
everything in this phase; nothing here touches `TestFiles/`, `src/TPNA_V2.Domain/`, or
`ContourSectionIntegrationTests`.

---

## 0. THE BRIEF IS WRONG ON THE CHANNEL'S DIMENSIONS — measured, not argued

The brief asserts *"the channel is `80x8` (so 8 thick, 35 clear inside 45)"*. **Two of those three numbers do not
exist in the geometry.** Measured on `TestFiles/U profile - 80x8/STEP/P1-C channel 80 X 8 x 860.step`
(probe `scratch/p2-open-probe`, output `out/p2-design.txt`, `out/p2-segments.txt`, `out/p2-ground.txt`):

| quantity | brief says | **measured** | how measured |
|---|---:|---:|---|
| outer height (mouth width, web length) | 80 | **80.000** | min-area-rect long extent; bbox 80.000 × 45.000 ✔ agrees |
| outer width (flange projection) | 45 | **45.000** | min-area-rect short extent ✔ agrees |
| **web thickness** | 8 | **5.500** | B-rep: the two axis ⟂ planar faces at section `v = +22.5` and `v = +17.0`; 22.5 − 17.0 = 5.500 |
| **clear inner span (across the mouth)** | 35 | **76.354** | the mouth side is bare except two 1.823 mm toes: 80 − 2·1.823 |
| flange thickness | 8 | **tapered: 8.823 (root) → 1.823 (toe)**, 7.789 at mid-length | inner flange faces are 6.0° planes (28.754 mm long, 3.022 mm deep) |

Where `35` and `8` came from: `80 − 45 = 35` is the difference of the two bbox sides and has **no geometric
meaning** for this profile; and `45 − 8 = 37`, not 35, so the brief's own arithmetic is internally inconsistent.
The CSV's `8` is consistent with the **flange** thickness at the root of its inner face (8.823, i.e. nominal `tf`
dimensioned to the start of the R8 root fillet), **not** the web. This is a real vendor channel with **drafted
(tapered) flange inner faces** — that is why no single "thickness" exists and why §3 below reports a min/typ/max
instead of inventing one.

Corroboration that these are the real walls and not a measurement artefact — every axis-perpendicular planar face
of the B-rep, in the section `(u,v)` frame (`out/p2-ground.txt`), for P1:

```
face 3  n=(0,1)   v=+22.500  extent 80.000    <- outer web face
face 9  n=(0,-1)  v=+17.000  extent 46.442    <- inner web face   => web = 5.500
face 1  n=(0,-1)  v=-22.500  extent  1.823    <- toe
face 5  n=(0,-1)  v=-22.500  extent  1.823    <- toe              => mouth = 76.354
face 2  n=(1,0)   u=+40.000  extent 45.000    <- outer flange
face 4  n=(-1,0)  u=-40.000  extent 45.000    <- outer flange
face 7  n=(0.9945,-0.1045)  28.754 x 3.022    <- inner flange face, 6.000 deg draft
face 11 n=(-0.9945,-0.1045) 28.754 x 3.022    <- inner flange face, 6.000 deg draft
```

The angle's CSV number **is** corroborated: `L110X110X9` measures legs **110.000** and thickness **9.000 / 9.000**.
The channel's is corroborated only as "80 wide, 8 nominal flange" — which is what the tests pin.

---

## 1. Classification rule (no dimension is consulted at any point)

The rule never asks how big anything is. It asks **which of the four sides of the outline's own minimum-area
rectangle the outline actually lies on**, then reads the topology of that answer.

**Step 1 — convexity.** `SectionContourMath.IsConvex(loop)` false, else → not an open profile (a solid bar keeps
its `606c509` path). Reuses Phase 1's predicate and `ConvexityDepthToleranceMm = 1e-4`; **no second epsilon.**

**Step 2 — mouth count.** Count maximal cyclic runs of reflex vertices (same predicate, same gate). An open profile
has exactly **one** mouth. `≠ 1` → refuse. This is what rejects the real I-beam (measured `out/p2-proto.txt`:
**2 runs, 128 + 128 vertices**) and every T/Z/star/keyway silhouette.

**Step 3 — frame.** Rotating calipers over the contour's convex hull → minimum-area enclosing rectangle:
centre `c`, orthonormal axes `A` (long) and `B` (short), half-extents `halfA ≥ halfB`. Every later measurement is
taken in this frame, so the section's u/v pose and any rigid rotation of it are **not visible** to the classifier.
(The hull is 4 points for the channel, 67 for the angle; the calipers loop is O(h) per candidate edge.)

**Step 4 — side occupancy.** For each of the four rect sides, the arc length of the outline that lies **on** that
side (both endpoints within `0.05 mm` of the side line — the product's existing dimension quantum), divided by the
side's own length. `full` = ≥ 0.98, `bare` = ≤ 0.10. Measured:

| fixture | side `b=+halfB` | `b=-halfB` | `a=+halfA` | `a=-halfA` |
|---|---:|---:|---:|---:|
| C80×8 (P1 and P2) | **1.0000** | **0.0595** | **1.0000** | **1.0000** |
| L110×110×9 | 0.0341 | **1.0000** | 0.0341 | **1.0000** |
| I HE100A | 0.0 | 1.0 | 0.0 | 1.0 (but step 2 already refused it) |

**Step 5 — the verdicts.**

- **CHANNEL** ⟺ exactly **3 sides full**, the two `A`-normal sides both full, and exactly one of the `B`-normal
  sides bare. *Which side is the web is settled here, with no dimension:* **the web is the full `B`-normal side —
  the side opposite the bare one.** The bare side is the mouth; the two full `A`-normal sides are the flange outer
  faces. This is the whole resolution of trap §1: an `80 × 45` bbox cannot say which side is the web, but *the
  outline's own occupancy can*, because the mouth is a whole bare side and the web is the whole full side facing it.
  Swapping u/v or rotating the part moves `fullAp`/`fullAm` around the ring and changes nothing else.
- **ANGLE** ⟺ exactly **2 sides full and adjacent**, the opposite two bare. The free corner is the corner between
  the two bare sides; the solid corner is between the two full ones.
- **Anything else → refuse.** 1 full side (a notched bar), 2 *opposite* full sides (a slot / hollow box seen
  edge-on), 4 full (convex, already refused), 0 full (a cross/slot), or a channel-shaped occupancy with **two**
  bare sides (a T-profile: two mouths).

**Handedness.** The classifier makes **no** handedness claim, because the geometry cannot: Phase 1 measured
`rot90(L110x110x9) == mirror(L110x110x9)`. Verified here (`out/p2-proto.txt`): a channel and an angle both classify
**identically under rot90, rot180, rot270 and mirror**, with byte-identical numbers. D2 is untouched — mirror is
still a different part, and that is decided by `OpenContourIdentity` (Phase 1), never by this classifier. **A rotated
copy classifies as the same family and the same numbers; this is deliberate and is pinned by a test.**

---

## 2. Measurement — and an honest limit statement

Everything below is measured in the frame from step 3, from the loop alone.

| reported | derivation | C80×8 | L110×110×9 |
|---|---|---:|---:|
| `HeightMm` | long extent of the min-area rect | **80.000** | **110.000** |
| `WidthMm` | short extent | **45.000** | **110.000** |
| `WebThicknessMm` | *channel:* material extent **perpendicular to the web**, at the section's mid-depth | **5.500** | n/a (NaN) |
| `FlangeThicknessMm` | perpendicular extent of the leg, measured from its own **outer** face at the section's **mid-depth** | **7.789** | **9.000** |
| `TaperDeg` | draft of the leg's inner face, from a least-slope fit over the leg's inner 50 % of stations | **6.000** | **0.000** |
| `ClearSpanMm` | the mouth side's **largest bare gap** — the widest clear opening | **76.354** | **101.000** |
| `ClearSpanAtMidDepthMm` | the clear span *between* the legs at mid-depth | **64.422** | **101.000** |

**Revision after prototyping** (probe `out/p2-final.txt`): an earlier draft of this table also carried
`FlangeThicknessMinMm/MaxMm`. Both were **wrong to report**, and the reason is the honest limit below: a
min/max over *all* stations measures the root fillet (14.376 mm) and the toe chamfer (1.823 mm), which are
fillet geometry, not leg thickness. Replacing them with the single `TaperDeg` states the same fact — the leg
is not constant-thickness — without dressing fillet sweeps up as plate thickness. `TaperDeg` is measured
(6.000), not assumed from a nominal.


### The limit, stated rather than papered over

1. **A drafted leg has no single thickness.** For any outline whose leg's inner and outer faces are not parallel,
   thickness is a function of position; the min/typ/max triple is the whole truth the outline can give. The
   classifier never averages them into one number and never rounds to the nominal.
2. **`WebThicknessMm` is NaN for an angle — by construction, not by failure.** An equal-leg angle has no web; the
   two legs are the section. NaN is used deliberately so a consumer cannot mistake `0` for "measured zero".
3. **The equal-leg angle's "long leg" is genuinely not recoverable.** The outline measures two legs of 110.000 and
   two thicknesses of 9.000. Which leg is "the long one" is not defined, because there is no long one — the
   equality is a *measurement*, not an assumption, and the classifier reports both leg thicknesses
   (`legA = 9.000`, `legB = 9.000`) rather than asserting "equal-leg" from the family name. An unequal-leg angle
   would therefore classify as `Angle` **with two different leg thicknesses**, which is the truthful answer and is
   what the family name would otherwise hide.
4. **Thickness is only recoverable where the leg has two distinguishable faces.** If a leg's inner face is absent
   (a degenerate outline), the measurement is refused, not defaulted: `TryClassifyOpen` returns false with a reason
   naming the unmeasurable quantity.
5. **Not measured, and not claimed:** flange flatness/straightness, the corner radii as radii (only their effect on
   the toe/root extremes shows up), any dimension along the stock axis.

---

## 3. Where the measurement lives — `ParametricSection` is **not** touched

`ParametricSection.D1Mm/D2Mm/Wall1Mm/Wall2Mm` describe **a bore**: two walls around a void. An open profile has no
bore. Filling those four fields with `80/45/5.5/7.789` would be exactly the loosening the brief forbids — anything
downstream that reads `Wall1Mm` would take a flange for a wall — and it is also a live hazard, because
`DomainMapper.ToOutcome` maps **every** non-`ROUND` family to `SectionShape.RectangularTube`. A channel emitted
through that record becomes a *closed rectangular tube* in the domain: a fabricated part on the saw.

**Decision: a separate observation type, dispatched by the caller. `ParametricSection` is unchanged.**

```csharp
// src/TPNA_V2.Geometry/Recognition/OpenSectionMeasurement.cs  (new)
public sealed record OpenSectionMeasurement(
    string Family,                  // ContourSectionReader.FamilyChannel | FamilyAngle
    double HeightMm, double WidthMm,
    double WebThicknessMm,          // NaN for an angle: an angle has no web
    double FlangeThicknessMm,
    double FlangeThicknessMinMm, double FlangeThicknessMaxMm, double TaperDeg,
    double ClearSpanMm, double ClearSpanAtMidDepthMm,
    string WebSide,                 // "opposite the mouth" | "n/a (angle)"  — the shape decision, in words
    string Evidence);               // the four occupancies + the sweeps that produced the numbers
```

New entry point, pure (no CAD type, same file limits as today):

```csharp
public static bool TryClassifyOpen(
    SectionContour contour, out OpenSectionMeasurement? open, out string? reason)
```

`TryClassify` keeps its signature and its tube-only contract **byte-identical**: a concave single loop still returns
`false` + `ContourRefusal.OpenSection`, only now with the measured numbers quoted in the message when the profile is
a supported one. So every existing caller and every existing test sees the same boolean, the same token, and a
strictly more informative reason. **The closed-tube invariant is preserved literally: for a tube, `OpenProfile`
does not exist as a field, because the record it would live on was not modified.**

---

## 4. Routing around `UnsupportedProfileReason` — traced, not asserted

`UnsupportedProfileReason` (`PartRecognizer.cs:885`) is called at **`:352`**, *after* `DetectAxis`, `Stations`,
`InspectProperties`, `HasMultipleMaterialIntervals`, two 360-ray `ScanSection` calls and `ClassifySection`. It
requires every ray to see exactly 2 transitions with `OuterWidths < 59` and `InnerWidths ∈ (0, 59)`. A channel's
rays see 1 or 2 intervals depending on where they cut, so it would refuse it — and it would cost the scan first.

**Where the measurement is routed:** `TryContourSection` (`PartRecognizer.cs:550`) returns
`ContourAttempt.Verdict` from inside the `loopCount == 1` block, **before** the code at `:223` (`rayFallback`), at
`:232` (face-count screen), `:312`/`:316` (`ScanSection`), and therefore before `:352`.
Concretely the new arm runs where `aec743a`'s `OpenSection` verdict already returns (`:686-696`): after the mid-span
cut and the 40 %/60 % re-cuts, and **instead of** falling through. A supported open profile enters the block at
`:686`, satisfies the new `TryClassifyOpen` arm, records the measurement in `evidence`, and returns
`ContourAttempt.Verdict` — the same return the block already makes, so no new control-flow risk.

**Why a closed tube can never take that route.** Three independent guards, in order:
1. `TryContourSection:581` — `if (mid.Classified && mid.Section is not null)` returns
   `ContourAttempt.Classified` at `:616` **before** the single-loop block is even reached. Every tube in the
   fixture set classifies at mid-span (the SQ job's 7 definitions all report `sectionSource=contour` today), so a
   tube never executes a line of the new arm.
2. The arm is inside `if (mid.Refusal is NoBore or OpenSection)`, and `TryClassify` issues those two tokens **only**
   when `loopCount == 1`. A tube's contour has 2 loops (`MultiInterval` if > 2), so it can never satisfy the
   predicate even if guard 1 were removed.
3. `TryClassifyOpen` itself opens with `IsConvex` and a mouth count; a 2-loop contour is rejected by
   `loopCount == 1` before any geometry runs.

---

## 5. Tests — RED first, with literal expectations

New file `tests/TPNA_V2.Geometry.ImportTests/OpenProfileRecognitionTests.cs`,
`[Collection(RealFixtureCollection.Name)]` (the real STEP reads need the serialised collection).

| # | test | literal assertion | RED state before the implementation |
|---|---|---|---|
| 1 | `Channel_classifies_as_a_supported_open_profile` | `accepted`; `HeightMm == 80.000 ± 0.01`; `WidthMm == 45.000 ± 0.01`; `WebThicknessMm == 5.500 ± 0.01`; `ClearSpanMm == 76.354 ± 0.01`; `FlangeThicknessMm == 7.789 ± 0.01` | **compile failure** (`TryClassifyOpen` does not exist) — stated as such, per the brief |
| 2 | `Angle_classifies_as_a_supported_open_profile` | `accepted`; `HeightMm == 110.000 ± 0.01`; `WidthMm == 110.000 ± 0.01`; `FlangeThicknessMm == 9.000 ± 0.01`; `ClearSpanMm == 101.000 ± 0.01`; `WebThicknessMm` is NaN | same compile failure |
| 3 | `Both_channel_fixtures_measure_the_same_profile` | P1 (860) and P2 (890) give equal `HeightMm`, `WidthMm`, `WebThicknessMm`, `FlangeThicknessMm`, `ClearSpanMm` to 0.01, and both report `WebSide` naming the side opposite the mouth | compile failure |
| 4 | `A_transposed_channel_outline_is_the_same_profile` | swap U/V (the 45 × 80 pose): still `Channel`, numbers unchanged to 0.01 — the trap §1 pin | compile failure |
| 5 | `A_rotated_angle_outline_is_the_same_profile` | rot90 / rot180 / rot270 / mirror of the real L outline: all `Angle`, leg `9.000`, height `110.000` — the trap §2 pin, and the "no handedness" pin | compile failure |
| 6 | `An_i_beam_section_is_refused_by_name` | the real `I Profile/STEP/P1-Hea HE100A(1)[1].step`: `accepted == false`, reason contains `2 reflex` and `not a channel or angle` | compile failure |
| 7 | `A_t_notched_and_slotted_outline_are_refused` | three synthetic single concave loops (T-profile, Z-profile, rectangle-with-a-keyway): all `accepted == false` | compile failure |
| 8 | `A_solid_bar_is_still_refused_fast_with_its_606c509_reason` | reuses the existing `SolidBarVerdictTests` truth table — **not duplicated** | already green |
| 9 | `Sigma_is_still_refused_by_the_face_count_screen` | reuses `ContourSectionIntegrationTests` (5/5) — **not duplicated** | already green |
| 10 | `A_closed_tube_is_untouched` | real `40x40x4` STEP through `RecognizeBatch`: `Observed`, `RectangularTube`, `D1Mm == D2Mm == 40.000 ± 0.05`, wall `4.000 ± 0.05` | green today (guard, not RED) |
| 11 | `Classification_is_deterministic` | the same loop classified twice → every field bit-identical | compile failure |
| 12 | `The_recogniser_reports_the_measured_channel_and_never_runs_the_scan` | **the wiring test**: `ObserveBatch` on the real C80×8 → `MeasurementFailed`, reason contains `80.000`, `45.000`, `5.500` and `open profile`; **no** evidence line contains `scan progress`; wall clock < 5 s | green-but-shallow today (the reason says "not supported yet"), so it is written to assert the *numbers*: RED at the `Contains("5.500")` |

Cases 1–5, 6, 7, 11 are compile failures, which the brief explicitly accepts for a phase that introduces new
members. Case 12 is a **real assertion failure** and is the one that survives as the wiring proof — it is written to
fail today against the live build (`dotnet test --filter`, real `Failed!` line pasted as evidence) by being written
first and run against a stub that returns `false`, then kept.

---

## 6. Mutations (both required, both prove a different thing)

- **(a) classifier always answers "not an open profile"** → `TryClassifyOpen` returns false unconditionally.
  Expected red: tests 1, 2, 3, 4, 5, 12 — the classifier is genuinely on the path, and the recogniser's measured
  verdict disappears. This is the "pure function tested, call site dead" lesson.
- **(b) classifier accepts ANY concave single loop** → the whole of step 5 replaced by `return true` with the
  measured numbers. Expected red: tests 6 (the real I-beam) and 7 (T, Z, keyway). This is the `aec743a` guard —
  without it a channel-with-a-hole or an I-beam would sail through as a nestable channel.

---

## 7. Baselines measured at dispatch (before any edit)

| suite | command | measured |
|---|---|---|
| `TPNA_V2.Geometry.ImportTests` | `dotnet test tests/TPNA_V2.Geometry.ImportTests/...csproj -c Release` | **`Passed! - Failed: 0, Passed: 95, Skipped: 0, Total: 95`**, 31 s → `out/p2/import-baseline.log` |
| `ContourSectionIntegrationTests` | `--filter "FullyQualifiedName~ContourSectionIntegrationTests"` | **`Passed! - Failed: 0, Passed: 5, Total: 5`**, 3 s → `out/p2/contourint-baseline.log` |
| SQ job (closed-tube gate) | `nest --parts …/naming/STEP --cutting-list …/PartTable 40x40x4.csv --stock 6000 --gap 3 --kerf 0 --common-cuts true` | **exit 0**, `stocks=4 unplaced=0 blocked=0`, 19 placed, `commonCuts=5`, `remnants=1`, `remnantMm=4474`, `plan.json sha256 = f342c1a058d10e70f2bf1e8fc3d1a4eeb5a19da8774dc3b1d181227813ed7c81` → `out/p2/sq-baseline.log`, `out/p2/sq-baseline/report.md` |

Cumulative totals expected after this phase: Import **95 + 12 = 107** (12 new tests, no deletions);
`ContourSectionIntegrationTests` **5** unchanged.

---

## 8. Files, and what each edit is

| file | edit |
|---|---|
| `src/TPNA_V2.Geometry/Recognition/OpenSectionMeasurement.cs` | **new.** The record from §3. No CAD type. |
| `src/TPNA_V2.Geometry/Recognition/ContourSectionReader.cs` | add `FamilyChannel`/`FamilyAngle` constants; add `TryClassifyOpen` + its pure helpers (hull, min-area rect, side occupancy, sweeps, mouth count); extend the `OpenSection` reason to quote the measured numbers when the profile is supported. **No existing branch is deleted or reordered.** |
| `src/TPNA_V2.Geometry/PartRecognizer.cs` | one new arm inside the existing `loopCount == 1` block at `:686`, before the `OpenSection` verdict: `TryClassifyOpen` → evidence lines + `ContourAttempt.Verdict` with the measured numbers in the reason. Everything else byte-identical. |
| `tests/TPNA_V2.Geometry.ImportTests/OpenProfileRecognitionTests.cs` | **new.** The 12 cases of §5. |
| **not touched** | `src/TPNA_V2.Domain/` (Phase 3), `TestFiles/`, `ContourSectionIntegrationTests`, `ParametricSection.cs`, `SectionContour.cs`. |

`SectionContour.cs` is not modified: `IsConvex`, `ConvexityDepthToleranceMm`, `Extents`, `SignedArea` are reused
as-is. No new tolerance is introduced — the only two numbers this phase adds are `0.98`/`0.10` (occupancy
full/bare fractions of a *side*, dimensionless) and `0.05 mm` (the existing product dimension quantum) for "on the
side line".
