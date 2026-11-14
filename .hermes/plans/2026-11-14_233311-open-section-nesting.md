# Open-Section Nesting (UNP / ANGLE / IPE) — Program Skeleton

> **For Hermes:** this is a *program skeleton*, not a per-phase implementation plan. Phases 1+ are
> planned at implementation time by the subagent that executes them (see "Per-phase planning contract").

**Status:** planning only — no product code has been changed.
**Branch:** `feat/occtsharp` @ `56ab4ed` (clean tree)
**Goal:** nest open welding profiles — UNP (channel), ANGLE (L), IPE (I-beam) — with true measured
geometry, the same way round/square/rect tubes are nested today.

---

## 1. The one finding that shapes the whole program

**The existing section identity cannot describe an open profile, and naively extending it would
silently merge a channel with a solid bar.**

The project identifies a cross-section by its 360-sample *support-width* profile —
`w(θ) = extent of the shape in direction θ`. I measured what that loses (pure-python probe, no product
code):

| Comparison | Max width-profile difference | Meaning |
|---|---:|---|
| UNP 100 vs itself | 0.000 mm | same, as expected |
| **UNP 100 vs its bounding solid rectangle** | **0.000 mm** | **indistinguishable** |
| UNP 100 vs a mirrored UNP (opening left) | 0.000 mm | indistinguishable |
| UNP 100 vs IPE 100 | 45.000 mm | distinct |

This is not a bug in the measurement — a support-width profile is the **convex-hull width function**,
so it is blind to every concavity by construction. It worked for tubes only because the *bore* (the
inner profile) carried the concavity: a 40×40×4 tube has an inner loop that a 40×40 solid bar does not.

An open profile has **no bore**. Its only distinguishing information is the actual outline. Therefore:

> **Open sections must be identified by their resampled contour polyline, not by a width profile.**

The machinery for this already exists and is unused for identity:
`SectionContourMath.Resample` / `SignedArea` / `NormalizeCcw` / `Extents`
(`src/TPNA_V2.Geometry/Recognition/SectionContour.cs:213-360`), and `SectionContour` carries real
`ContourLoop(Points, IsOuter)` data (`SectionContour.cs:20-26`).

---

## 2. Verified current state (file:line, checked this session)

| Fact | Evidence |
|---|---|
| Open section refused with a named reason | `ContourSectionReader.cs:376-384` — `loopCount == 1` → `Refusal.NoBore`, `"1 loop and no bore: a tube needs an inner loop to measure a wall…"` |
| Wall is derived from the bore | `ContourSectionReader.cs:537` `wall = 0.5 * (d1 - innerWidths.Average())`; also `SolidMeasurement.cs:320,335` |
| Section families are a closed set of 3 | `Profile.cs:17-22` — `RectangularTube`, `SigmaProfile`, `RoundPipe`; 3 src files + 14 test files reference `SectionShape.*` |
| Dimension subtypes are closed | `Profile.cs:29,37,61` — `TubeProfileDimensions(W,H,Wall)`, `PipeProfileDimensions(OD,Wall)` |
| Shape→dimension pairing is enforced | `Profile.cs:76-85` `SectionShapeRules.Accepts` |
| **Identity requires a non-empty inner profile of equal length** | `ContourIdentity.cs:48-57` — throws if outer empty or lengths differ; all widths must be `> 0` |
| Equivalence compares outer **and** inner | `ContourEquivalence.cs:108-110` |
| Grouping needs `Profile.Verified` **and** a `Contour` identity | `CrossSection.cs:157-176` |
| Wire protocol requires exactly 360 samples in **both** arrays | `ResponseValidator.cs:196-204` |
| Wire protocol rejects any family outside `SQUARE｜RECT｜ROUND` | `ResponseValidator.cs:206-214` |
| Export has no open convention | `PartExporter.cs:480-484` — `Square→SQUARE`, `RectangularTube→RECT`, else refused |
| Stock orientation defined for rectangular only | `StockOrientation.cs:26,36-45` — "other families are left undefined here on purpose" |
| **The nesting kernel does not use wall or shape at all** | `grep Wall\|Dimensions\|Shape` over `Nesting/Nester.cs` → empty. Kernel is length + separation only. |
| No open-profile fixture exists anywhere | `find -iname "*unp*" -o -iname "*ipe*" -o -iname "*angle*"` → only unrelated `pipe` paths |
| `SigmaProfile` is an enum member with no producer | `Profile.cs:20` — precedent that the enum is meant to grow |

**The good news:** because the kernel is length/separation only, this is a **recognition + domain
identity + export** program. The nesting algorithm does not change.

---

## 3. Coverage table

| Requested | Phase that delivers it | Notes |
|---|---|---|
| UNP (channel) | P1, P2, P3, P4, P5 | **Recommended first target** — most common, convex-hull-hazardous (proves the identity fix) |
| ANGLE (L) | P2, P3, P4, P5 | Same machinery; simplest outline; also hull-hazardous |
| IPE (I-beam) | P2, P3, P4, P5 | Outline works, but see open decision D3 — may be out of product scope |
| Nesting a mixed job | P5 | Grouping by contour identity must keep UNP ≠ ANGLE ≠ IPE |
| Cut angles on open profiles | P5 | `EndCut`/`EndProfile` are already shape-agnostic; needs verification only |
| Export to STEP | P4 | New family convention + orientation rule |

---

## 4. Phases

Ordered. Each phase ends with a gate the controller verifies independently. **Do not start a phase
before its predecessor's gate passes.**

### Phase 0 — Fixture and falsification (blocking; no product code)

**Scope:** obtain one real UNP, one ANGLE and one IPE STEP file; run each through the *current* build;
record exactly what happens today.

**Files:** `TestFiles/OpenProfileFixtures/naming/STEP/*.step` (new fixture folder), plus a recording
under `.hermes/plans/baselines/open-profiles/`.

**Approach:** if the user supplies customer STEP files, use them. Otherwise generate the solids with
OcctSharp in a throwaway probe under `scratch/` and export STEP — but mark them explicitly as synthetic
and keep the real-file requirement for the final acceptance.

**Tests:** none (no code change).

**Gate:**
- three STEP files exist and import;
- a recorded table: file → face count → stage that ends it → exact refusal text → wall clock;
- the recorded refusal matches the `NoBore` prediction above (if it does **not**, this phase's finding
  overrides §1 and the plan is revised before Phase 1).

**Why blocking:** everything downstream is guesswork without a real solid, and the entire history of
this project says a fixture surprises you. Gap 5 found three silent mis-measurements this way.

---

### Phase 1 — Open-section contour identity (the crux)

**Scope:** a new identity type that compares **resampled contour polylines**, not width profiles.

**Files:**
- Create `src/TPNA_V2.Domain/OpenContourIdentity.cs` (or extend `ContourIdentity` with an explicit
  open/closed discriminator — Phase 1's own plan chooses and justifies)
- Test `tests/TPNA_V2.Domain.Tests/OpenContourIdentityTests.cs`

**Approach:** two open sections are equivalent when their normalized, resampled outlines agree within
the existing contour tolerance (0.05 mm), under the symmetries that are physically the same part
(rotation by 180° yes; mirror **no** — see D2).

**Tests (RED first):**
1. UNP vs itself → equivalent.
2. **UNP vs its bounding solid rectangle → NOT equivalent** (this is the test that proves the fix bites;
   it is exactly what the width profile fails).
3. UNP vs mirrored UNP → NOT equivalent (or equivalent, per decision D2 — the test encodes the decision).
4. UNP 100 vs UNP 120 → NOT equivalent.
5. ANGLE 50×50×5 vs ANGLE 60×60×5 → NOT equivalent.
6. Determinism: the same part measured twice → byte-identical identity value.

**Gate:** the controller re-runs the six cases, and specifically verifies by mutation that test 2 fails
if the implementation falls back to width-profile comparison.

---

### Phase 2 — Recognition of open profiles

**Scope:** `ContourSectionReader` accepts a single-loop section as an open profile and measures what an
open profile has instead of a wall: overall height, width, and material thickness at each leg.

**Files:** `src/TPNA_V2.Geometry/Recognition/ContourSectionReader.cs`,
`src/TPNA_V2.Geometry/PartRecognizer.cs`, tests in `tests/TPNA_V2.Geometry.ImportTests/`.

**Approach:** a single loop is currently `NoBore` (refusal). Distinguish three cases that all present as
one loop today:
- **solid bar** — one loop, no concavity → keep refusing (`not a tube, not an open profile`);
- **open profile** — one loop with concave vertices → accept, classify by the outline;
- **anything else** → refuse by name.

Classification uses the real polyline (vertex count, concavity, symmetry), not width peaks — the gap-5
peak-count screen cannot see a channel.

**Tests (RED first):** UNP/ANGLE/IPE classified with correct H/W/thickness; solid bar still refused;
sigma still refused `MultiInterval`; a closed tube still classified exactly as today.

**Gate:** all four fixtures unchanged in output; the new shapes classified; refusal text a machinist can
act on; wall clock per part recorded.

---

### Phase 3 — Domain model and wire protocol

**Scope:** make the domain able to *hold* an open section end to end, without weakening the closed-tube
guarantees.

**Files:** `Profile.cs` (new `SectionShape`, new dimensions subtype, `SectionShapeRules`),
`CrossSection.cs`, `ContourIdentity.cs`/new identity, `DomainMapper.cs`, `ResponseValidator.cs`,
`WireDtos.cs`.

**Approach:** add an `OpenProfile` shape with `OpenProfileDimensions(HeightMm, WidthMm,
WebThicknessMm, FlangeThicknessMm)`. The protocol needs a family literal (e.g. `OPEN`) and must stop
requiring 360 inner samples for it — this is the one place a "closed-only" invariant has to loosen, so
it must loosen *explicitly*, keyed on family, never by allowing empty arrays generally.

**Tests (RED first):** a round-trip through the real worker (not in-process); a closed tube payload with
empty inner widths is still **rejected**; an open payload is accepted; unknown family still rejected.

**Gate:** worker round-trip green; the "empty inner is only legal for OPEN" rule proven by a negative test.

---

### Phase 4 — Export and stock orientation

**Scope:** export an open profile to STEP with the machine's expected orientation.

**Files:** `Export/PartExporter.cs` (`ExportFamily` + `SectionFromParametric`),
`src/TPNA_V2.Domain/StockFrame.cs`, `StockOrientation.cs`.

**Approach:** open profiles have no "thin direction" in the tube sense — they have a **facing**
(which way the channel opens). That is a product decision (D1) and must be written down, not inferred.

**Tests (RED first):** exported stock re-imports with the right solid count; the profile faces the
documented direction; disjoint at 0 mm³; a tube export is byte-identical to before the change.

**Gate:** the existing tube acceptance matrix is unchanged (SQ hash, PIPE 5 solids / 0 mm³), plus the
new open-profile export proof.

---

### Phase 5 — Report, cut schedule, and mixed jobs

**Scope:** the cut schedule already works off `EndCut` and is shape-agnostic; verify rather than build.
Grouping must keep UNP ≠ ANGLE ≠ IPE ≠ solid bar in one job.

**Files:** `ReportWriter.cs` / `HtmlReportWriter.cs` (labels only), grouping tests.

**Tests:** cut angles for an open profile match its cutting list; a mixed job groups correctly; the
report names the profile family honestly.

**Gate:** a human reads the report and can cut from it.

---

### Phase 6 — Acceptance on a real job

**Scope:** publish, then run a real open-profile job from the published artifact.

**Gate:** published `--selftest` PASS; the job nests and exports; exported stock disjoint at 0 mm³;
a real customer CAM opens the STEP (otherwise record it as unverified — see D4).

---

## 5. Dependency and parallelization map

```
P0 fixture ──► P1 identity ──► P2 recognition ──► P3 domain+protocol ──► P4 export ──► P5 report ──► P6 accept
                    │                                      │
                    └──────── can be planned together ─────┘   (but P2 cannot merge before P1)
```

- **Strictly sequential** P0 → P1 → P2. The identity decision determines what recognition may emit.
- P3 depends on P2's measured shape but touches different files.
- P4 depends on P3's family vocabulary.
- **Nothing here parallelizes safely across two agents**: P1–P4 all touch the same family vocabulary,
  and the project's own rule is that a wrong literal silently reclassifies one module away.

---

## 6. Definition of done

1. A real UNP part nests from a real cutting list and exports a STEP that a third party can open.
2. An ANGLE part does the same, and the two never group together in one job.
3. The existing tube matrix is **unchanged**: SQ `plan.json` hash, PIPE 5 solids / 0 mm³, RECT and SQ45
   counts, and every existing suite green.
4. A solid bar is still refused, and a solid bar and a channel of the same bounding box are **never**
   treated as the same section.
5. Every refusal names what it refused, in words a machinist can act on.

---

## 7. Per-phase planning contract

Each phase is executed by **one subagent** which, before touching code, writes
`.hermes/plans/briefs/opensection-P<N>-subplan.md` containing:

- exact files and line ranges it will change, verified against the tree at dispatch time;
- complete before/after code for every risky edit;
- RED test names in the order it will write them, with the literal expected values;
- **cumulative** suite totals (baseline at dispatch + the cases it adds);
- the rollback point;
- verification of every OcctSharp API it calls against the installed assembly — not from docs;
- its own probe for anything novel.

The controller reviews the sub-plan at the gate and rejects one that merely restates this skeleton.
A sub-plan that finds this skeleton wrong must say so explicitly rather than working around it.

Baseline suite totals at `56ab4ed`: Domain **170**, Import **76**, Cli **89**, Isolation **68**,
Desktop **37**, Geometry.Integration **115** (114 pass + the known `ProseJunkStep…` failure).

---

## 8. Open decisions — need the user's answer before Phase 1

**D1 — Which face is "up" for an open profile?**
A channel has a facing; an angle has an orientation; neither has a "thin direction". The stock frame
must pick one, and it is a shop convention, not a geometry fact.
*Recommendation:* UNP web vertical (opening horizontal), ANGLE long leg horizontal — but this must be
your call, because it decides how the part sits on the machine.

**D2 — Is a mirrored profile the same part?**
A channel that opens left and one that opens right have identical measurements but are physically
different parts. Today the width profile cannot tell them apart.
*Recommendation:* treat mirror as **different** (safer: forces a review instead of a silent merge).

**D3 — Is IPE actually in scope?**
An I-beam is normally cut on a beam saw or band saw, not a tube laser, and its open flanges make the
end-cut model quite different. It costs one more classifier arm.
*Recommendation:* UNP and ANGLE first; decide IPE after Phase 2 with real geometry in hand.

**D4 — Which CAM must open the export?**
For tubes this was never verified either (TODO item D). If your machine's software is scriptable or
you can send me one exported STEP's verdict, that closes it for both tubes and open profiles.

**D5 — Do you have real UNP/ANGLE/IPE STEP files?**
Phase 0 is blocked without them. Synthetic solids are acceptable for Phases 1–4; the final acceptance
needs real customer CAD.

---

## 9. Risks

| Risk | Why it matters | Mitigation |
|---|---|---|
| Width profile silently used for identity | Merges UNP with a solid bar — a wrong plan with no error | Phase 1 test 2 + mutation check; this is the plan's central hazard |
| Mirror blindness | Left- and right-opening channels merge | D2, encoded as a test |
| Protocol loosening opens a hole | Empty inner widths accepted for tubes | Family-keyed rule + negative test in P3 |
| Real UNP differs from my model | e.g. tapered flanges, root radii | Phase 0 measures first; live-RE fixture is the gate |
| Scope creep into a beam-saw product | IPE drags in a different machine model | D3 |
| Wall/`(outer−inner)/2` reused for open | Meaningless number reported as a wall | Phase 2 measures thickness from the outline explicitly |

---

## 10. What this plan deliberately does NOT do

- It does not change the nesting kernel — it needs no change (verified).
- It does not attempt bent/tubular arcs, closed non-tube shapes, or multi-cavity sections.
- It does not promise IPE or sigma.
- It does not touch the existing tube path's numbers; any change there is a defect, not progress.
