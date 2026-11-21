# Open-Section Nesting (UNP / ANGLE) — Program Skeleton

> **Decisions locked 2026-11-14** (see §8 — do not reopen):
> **D1** UNP sits as a real "U": the open face points DOWN (web up). **D2** mirror = different part,
> no silent merges. **D3** IPE is OUT of scope. **D4** export strategy deferred — user is considering
> porting TubesT's export side to emit CAM-native files alongside STEP/IGES. **D5** real UNP + ANGLE
> STEP files to be supplied by the user; Phase 0 waits on them.

> **For Hermes:** this is a *program skeleton*, not a per-phase implementation plan. Phases 1+ are
> planned at implementation time by the subagent that executes them (see "Per-phase planning contract").

**Status:** planning only — no product code has been changed.
**Branch:** `feat/occtsharp` @ `56ab4ed` (clean tree)
**Goal:** nest open welding profiles — UNP (channel) and ANGLE (L) — with true measured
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
| UNP (channel) | P1, P2, P3, P4, P5 | **First target** — most common, convex-hull-hazardous (proves the identity fix) |
| ANGLE (L) | P2, P3, P4, P5 | Same machinery; simplest outline; also hull-hazardous |
| Nesting a mixed UNP+ANGLE job | P5 | Grouping must keep UNP ≠ ANGLE ≠ solid bar |
| Cut angles on open profiles | P5 | `EndCut`/`EndProfile` are already shape-agnostic; verification only |
| Export to STEP | P4 | New family convention + the D1 facing rule |
| **IPE (I-beam)** | **OUT OF SCOPE (D3)** | Not planned. Revisit only if the user asks. |

---

## 4. Phases

Ordered. Each phase ends with a gate the controller verifies independently. **Do not start a phase
before its predecessor's gate passes.**

### Phase 0 — Fixture and falsification (blocking; no product code)

**Scope:** obtain one real UNP and one real ANGLE STEP file (**supplied by the user — D5; this phase
waits on them**); run each through the *current* build; record exactly what happens today.

**Files:** `TestFiles/OpenProfileFixtures/naming/STEP/*.step` (new fixture folder), plus a recording
under `.hermes/plans/baselines/open-profiles/`.

**Approach:** use the user's real STEP files. Do **not** substitute synthetic solids for Phase 0 — this
phase exists precisely to find out what real vendor CAD does, and the project's history says a fixture
surprises you (gap 5 found three silent mis-measurements with synthetic shapes). If a synthetic probe
is needed to *explain* a refusal, keep it clearly separate and labelled.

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

**Tests (RED first):** UNP and ANGLE classified with correct H/W/thickness; solid bar still refused;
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

**Approach:** open profiles have no "thin direction" in the tube sense — they have a **facing**.
**D1 (locked):** a UNP sits as a real "U" — the **open face points DOWN**, web up. ANGLE uses the same
spirit: long leg horizontal, open corner facing up (confirm against the user's real part in Phase 4;
if the shop says otherwise, change it there and record it, do not infer it per-part).

**Tests (RED first):** exported stock re-imports with the right solid count; the profile faces the
documented direction; disjoint at 0 mm³; a tube export is byte-identical to before the change.

**Gate:** the existing tube acceptance matrix is unchanged (SQ hash, PIPE 5 solids / 0 mm³), plus the
new open-profile export proof.

---

### Phase 5 — Report, cut schedule, and mixed jobs

**Scope:** the cut schedule already works off `EndCut` and is shape-agnostic; verify rather than build.
Grouping must keep UNP ≠ ANGLE ≠ solid bar in one job.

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

1. A **real** UNP part nests from a real cutting list and exports a STEP (real file from D5).
2. A **real** ANGLE part does the same, and the two never group together in one job.
3. The existing tube matrix is **unchanged**: SQ `plan.json` hash, PIPE 5 solids / 0 mm³, RECT and SQ45
   counts, and every existing suite green.
4. A solid bar is still refused, and a solid bar and a channel of the same bounding box are **never**
   treated as the same section.
5. A **mirrored** channel and its counterpart are never silently merged (D2).
6. Every refusal names what it refused, in words a machinist can act on.
7. **Not** part of done: IPE (D3), CAM-native output (D4).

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

## 8. Decisions — LOCKED 2026-11-14 (do not reopen)

**D1 — Facing of an open profile.** *Answered:* "it does not matter that much. Imagine it like real U
and make the up face the bottom one." → **UNP nests with the open face DOWN, web up.** ANGLE takes the
same spirit (long leg horizontal, open corner up); Phase 4 confirms against the real part. This is a
fixed convention in the stock frame, never inferred per part.

**D2 — Mirror is a different part.** *Answered:* "Treat mirror as a different part. No silent merges."
→ A left-opening and a right-opening channel are **not** equivalent. The identity must distinguish them,
and a mirrored-only match must go to **review**, never a silent merge. (This is exactly what the width
profile cannot do — see §1 — so it is both a product rule and the proof that the new identity works.)

**D3 — IPE is out of scope.** *Answered:* "Lets not include IPE in the plan." → Removed from every
phase. Do not add classifier arms for I-beams. Revisit only if asked.

**D4 — Export strategy is deferred.** *Answered:* "We will talk about this later. Im thinking about
extracting the export side of TubesT directly to implement to our project so we can export cam ready
files beside Step and Iges files."
→ **This plan keeps Phase 4 minimal:** STEP out, correct orientation, proven geometry. It does **not**
design a CAM-native exporter, and it must not be blocked on one. If TubesT's export side is ported
later, that is a **separate program** and it will need its own extraction + measurement first — the
same discipline as the recognition work. Note for that future program: `TubesT_Extraction/DATAFORMATS.md`
already records the vendor's batch-import templates (`BatchImport1033.xlsx`,
`BatchBevelImport_EN/CN.xlsx` with `JsPath | JsName | … | KerfWidth`) as starting evidence.

**D5 — Fixtures come from the user, and Phase 0 waits.** *Answered:* "I can arrange UNP and Angle. You
have to wait for me."
→ **Phase 0 is BLOCKED until the user supplies real UNP and ANGLE STEP files.** Do not start Phase 1 on
synthetic solids; the identity work is only meaningful against real vendor geometry. When the files
arrive, Phase 0 runs unchanged as written.

**D6 (new, implied by D4) — Which CAM is the target?** Still open, and now tied to D4: if the CAM-native
export comes from porting TubesT, the target format is whatever that export produces. Until then, STEP
remains the only output and is verified only by our own reader (TODO item D).

---

## 9. Risks

| Risk | Why it matters | Mitigation |
|---|---|---|
| Width profile silently used for identity | Merges UNP with a solid bar — a wrong plan with no error | Phase 1 test 2 + mutation check; this is the plan's central hazard |
| Mirror blindness | Left- and right-opening channels merge — **explicitly forbidden by D2** | D2 encoded as a required test; mirrored-only match → review |
| Protocol loosening opens a hole | Empty inner widths accepted for tubes | Family-keyed rule + negative test in P3 |
| Real UNP differs from any model | tapered flanges, root radii, non-square corners | Phase 0 measures the real files first; D5 supplies them |
| Scope creep into a beam-saw product | IPE drags in a different machine model | **D3: out of scope** |
| Wall/`(outer−inner)/2` reused for open | Meaningless number reported as a wall | Phase 2 measures thickness from the outline explicitly |
| CAM-native export scope creep | D4's TubesT port is a program of its own | Phase 4 stays STEP-only; the port is explicitly a separate program |
| Waiting on fixtures stalls progress | P0 is blocked on D5 | Nothing starts before P0; do not substitute synthetic solids |

---

## 10. What this plan deliberately does NOT do

- It does not change the nesting kernel — it needs no change (verified).
- It does not attempt bent/tubular arcs, closed non-tube shapes, or multi-cavity sections.
- **It does not promise IPE (D3) or sigma.**
- **It does not design a CAM-native exporter (D4)** — that is a separate program.
- It does not touch the existing tube path's numbers; any change there is a defect, not progress.

---

## 11. Status

**Phases 0 and 1 are DONE. Phase 2 is next. The program is no longer blocked.**

- **Phase 0 — DONE 2026-11-15.** Real fixtures arrived from the user in `TestFiles/` (`U profile - 80x8`,
  `L Profile`, `I Profile`, each with STEP + IGES + a real `PartTable.csv`). Baseline measured with a
  stage probe, which found the program's real first problem: an open section was refused correctly but
  took 313 s (one C channel part) to say so, because the contour reader answered in 116 ms and the
  ray scan then re-derived the same refusal. Recorded in `TODO.md` §B2.
- **Phase 1 — DONE (`c84e1cc`).** `OpenContourIdentity` compares resampled contour polylines. Two
  measured corrections to this plan: (a) for every in-scope profile a mirror is reachable by a
  *proper* rotation (`rot180(C80x8) == mirror(C80x8)`, `rot90(L110x110x9) == mirror(L)`), so any
  rotation-invariant identity merges mirrors and violates D2 — translation-only normalisation is the
  only implementable form of D2; (b) the tolerance is `ContourEquivalence.CoincidenceToleranceMm = 0.1`,
  not the 0.05 the plan quoted.
- **Two unplanned short-circuits also landed**, because Phase 0 showed they were the actual blocker
  before nesting could even be attempted: open sections now refuse in ~1 s (was 7–10 min, `aec743a`)
  and a solid bar refuses in 54 ms (was 54 s, `606c509`).
- **Phase 2 — DONE (`991302e`).** A single concave loop is now recognised and MEASURED as a channel or
  an equal-leg angle, keyed on side occupancy of the outline's own minimum-area frame — never on a
  dimension. Real fixtures: `Channel 80.000 × 45.000, web 5.500, flange 7.789 at mid-depth, taper
  6.070°, clear mouth 76.355` and `Angle 110.000 × 110.000, legs 9.000, inner flat 101.000`, both in
  ~1.3 s. **They now stop at the Domain** ("a supported open section and its geometry was measured"),
  which is Phase 3's gap, not a recognition failure. Closed tubes proven untouched: SQ `plan.json`
  byte-identical to the `606c509` baseline.
  - **The fixture is not what its label says.** The CSV reads `80x8`, but the flange is drafted (V ramps
    `-22.499, -22.496, -22.490`) with a toe chamfer (U `40.000 → 38.177`), so there is a 5.5 mm web and
    no single flange thickness. Measurement reports mid-depth and states the measured draft rather than
    dressing a fillet sweep up as plate thickness.
  - **The mouth must be BARE, not merely "not full".** The first rule accepted 0.75 occupancy and let a
    V-notch classify as a channel. `OccupancyBareFraction` (an existing constant) closes it.
  - Phase 3 next: `SectionShape` still has no open-profile member, so nothing can nest yet.

- **Phase 3 — DONE, in two commits (`27d13ad` + `bbc1018`).** The domain can hold an open section, the
  wire carries one, and the recogniser now emits it. Measured through the CLI on the real fixtures:
  `CHANNEL 80.000 x 45.000 mm, thickness 7.789, taper 6.070°, clear span 76.355` in **1.6 s**, and
  `ANGLE 110.000 x 110.000 mm, thickness 9.000, taper 0.000°, clear span 101.000` in **1.4 s**.
  - **3a (`27d13ad`)** — `SectionShape.Channel`/`Angle` as separate members (unlike shapes never group);
    `OpenProfileDimensions` with **no wall and no inner width**, and a test that asserts the property does
    not exist so a later edit cannot quietly add one; `OpenSectionWireDto`; and both catch-alls closed —
    `SectionFamily`'s `_ => "RECT"` now throws, `DomainMapper`'s `else` no longer maps an open profile to a
    rectangular tube.
  - **3b (`bbc1018`)** — the recogniser emits an `Observed` observation carrying `OpenSection`.
  - **An open profile has NO support-width profile, and that is geometry rather than a gap.** The profile
    casts rays from the outline's *area centroid*, which for a channel or angle lands in the notch
    **outside the steel** — measured: `a support ray from the centroid (-24.7028, 24.7028) in direction
    (1, 0) found no boundary`. `SupportWidths` was deliberately NOT changed (it is correct for a closed
    tube); the open path treats the profile as optional evidence. The wire contract is therefore "outer
    EMPTY **or** exactly 360", with a partial array still a violation.
  - **Still NOT placeable.** The kernel groups by closed-tube invariants, so a measured channel or angle
    is refused *with its numbers* rather than placed. That is the remaining work.
  - Three defects were caught by running the real product **after** the unit tests were green: the
    swallowed `SupportWidths` throw (23 s per part, silently degraded to the 360-ray scan), the validator
    demanding 360 outer samples the recogniser cannot produce, and `DomainMapper` checking `Section is
    null` before the open arm.
- **Next: export + orientation** (open face DOWN, mirror = different part → review, STEP only), then the
  kernel change that actually places an open section.
