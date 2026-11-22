# Phase 5 sub-plan — open-profile rot180 grouping + report polish

Written BEFORE any edit to `src/` or `tests/`, per the brief's STEP 0.
Repo `C:/Users/Berke/Desktop/TPNA_V2`, branch `feat/occtsharp`, HEAD `94a33a6`, tree clean.

---

## 0. BASELINES measured at dispatch (before any edit)

| what | command | measured |
|---|---|---|
| Build | `dotnet build TPNA_V2.sln -c Release` | **exit 0**, 0 errors, 32 warnings → `out/p5/build0.log` |
| Domain tests | `dotnet test tests/TPNA_V2.Domain.Tests -c Release --no-build` | **`Passed! - Failed: 0, Passed: 242, Skipped: 0, Total: 242`**, 581 ms → `out/p5/domain-base.log` |
| **U channel nest** | `nest --parts "TestFiles/U profile - 80x8/STEP" --cutting-list "TestFiles/U profile - 80x8/PartTable.csv" --stock 12000 --gap 3 --kerf 0` | exit 0, `stocks=2 unplaced=0 blocked=0 review=0`, **jobs = 2**, 3823 ms wall → `out/p5/base-U.log`, `out/p5/base-U/report.md` |
| **L angle nest** | same shape on `TestFiles/L Profile` | exit 0, `stocks=2 … review=0`, **jobs = 2**, 1843 ms wall → `out/p5/base-L.log`, `out/p5/base-L/report.md` |
| **SQ closed-tube gate** | `nest --parts …/40x40x4SquareTubeWorkbenchChasisParts/naming/STEP --cutting-list "…/PartTable 40x40x4.csv" --stock 6000 --gap 3 --kerf 0 --common-cuts true` | exit 0, `stocks=4`, `plan.json` sha256 **`f342c1a058d10e70f2bf1e8fc3d1a4eeb5a19da8774dc3b1d181227813ed7c81`** → `out/p5/sq-base.log`, `out/p5/sq-base/plan.json` |

Both open fixtures split into two jobs with the SAME label — confirms the brief's A1 symptom on this HEAD.

---

## 1. BRIEF CORRECTION (measured, before writing code)

**The brief's prescribed measure does not meet the brief's own gate.** The brief (§A3) says: replace
the pointwise window with a *symmetric set-to-set Hausdorff over the whole sampled outline*, min over
`direct` and `rot180`, tolerance unchanged at 0.1 mm. I implemented exactly that and measured it on the
basis the comparator actually sees (`OpenContourIdentity.OutlineMm`, 360 equal-arc samples anchored at
the extremal +X vertex, area centroid at origin):

```
out/p5/probe-U.log   (probe scratch/p5-probe/, real STEP fixtures)
U channel  P1 vs P2   OUTLINE Hausdorff direct = 23.121408   rot180 = 0.239028   => Different
L angle    (probe2)   point-set                rot180 = 0.444444               => Different
```

`0.239028` is **exactly the number the brief itself calls "resampling, not geometry"** (§A2 cause 2).
The set-to-set measure does not remove it: both outlines are sampled from the same curve, but a
*point set* compares nearest SAMPLES, and two different anchor points put the samples at different
phase. The floor is the sampling phase, not the shape. Widening `CoincidenceToleranceMm` is forbidden
and would be a lie, so the basis has to change, not the number.

**Root cause, precisely stated.** `OutlineMm` is the wrong basis for a correspondence-free measure:
`Resample` produces 360 points at equal ARC LENGTH. On the real U fixture the raw loop has **260
vertices**; the 360 resample inserts points along its edges and does not land on every corner, so the
corner is *cut* — and the two poses cut it differently.

**The fix I chose, and its measurement.** Compare the identity's own **`MeasuredLoopMm` vertices**
(the same ring the outline is derived from — no resample, no corner loss), area-centroid centred and
CCW, with a symmetric **point-to-POLYLINE** Chebyshev Hausdorff, `min(direct, rot180)`.

`out/p5/probe6-U.log` — probe `scratch/p5-probe6/`, the algorithm copied verbatim into it:

```
synthetic (the exact literals OpenContourIdentityTests uses)
  C80x8 vs rot180 about bbox centre      direct 12.895522  rot180  0.000000  => Equivalent  OK
  C80x8 vs its mirror                    direct 12.895522  rot180  0.000000  => Equivalent  OK
  C80x8 vs C120x8                        direct 20.000000  rot180 20.000000  => Different   OK
  C80x8 vs its bounding rectangle 35x80   direct  8.000000  rot180  8.000000  => Different   OK
  C80x8 vs noisy C80x8 (0.02 mm tips)    direct  0.019999  rot180 12.915521  => Equivalent  OK
  C80x8 vs starting at vertex 3          direct  0.000000  rot180 12.895522  => Equivalent  OK
  L110x110x9 vs rot180 about (55,55)     direct 52.654028  rot180  0.000000  => Equivalent  OK
  L110x110x9 vs L120x120x9               direct  7.495845  rot180 55.841817  => Different   OK
  L110x110x9 vs its mirror               direct 52.654028  rot180 52.654028  => Different   OK

real STEP fixtures (260-vertex measured loops)
  every P-vs-P pair of the U channel => Equivalent
  NEGATIVE CONTROL channel vs its own bounding rectangle: 14.110123 mm => REFUSED (good)
```

This is a **strictly stronger** measure than the brief's in the direction that matters: it is
correspondence-free (so the 216/176-sample shift is irrelevant), it has **no sampling-phase floor**,
and it still refuses the bounding rectangle — at **14.110123 mm**, not the 31.065102 mm the brief
quotes. Both numbers refuse; mine is measured on the comparison basis, the brief's on a different one
(its 31.065102 comes from a 360-sample bounding rectangle compared point-set, `scratch/negprobe`).
I report this as a correction, not a contradiction: the CONTROL still holds, the number moved because
the basis moved.

**Honest limit of point-to-polyline** (stated in the shipped code comment): it is phase/correspondence
invariant, and it measures a point's distance to the *line*, so a densely sampled outline and a
sparsely sampled one describe the same curve to it. It cannot distinguish "same curve, vertices in a
different order/winding" from "same curve, same order". It cannot become a hull: it consumes the loop's
own vertices and edges.

**Also measured (and reported, not fixed):** the IGES twins of the U fixture are **refused by
recognition** (`2 reflex run(s) in the outline … 2-mouth silhouette`), so the STEP/IGES twin check for
U cannot be run at the comparator level. That is a pre-existing recognition-state fact, out of scope,
marked UNVERIFIED in the final report for the twin-equivalence claim.

### 1b. SECOND CORRECTION found during execution (Part B scope)

My first Part B attempt also rewrote the **mirror-risk warning** text, which travels inside
`plan.json.warnings`. That broke the SQ closed-tube gate: `plan.json` sha256 moved from
`f342c1a0…` to `aba80823…`, with `cmp` reporting the first difference at **byte 16819, line 548** —
the two mirror-warning strings for P3 and P7, and nothing else (stocks 4, commonCuts 5, remnantMm
4474, all 19 placements identical).

The brief scopes Part B to the **cut-schedule cells** ("the cut-schedule cells repeat
`(normal-vs-axis)` on every row"). A warning bullet has no schedule header above it, so it must keep
the unit. Resolution: `EndCutDto.Describe()` (the CELL vocabulary) drops the suffix;
`EndCutDto.DescribeWithUnit()` (the BULLET vocabulary) keeps it; `EndCutMirrorWarnings` uses the
latter. With that split the SQ `plan.json` is byte-identical again.


---

## 2. Files touched

| file | edit |
|---|---|
| `src/TPNA_V2.Domain/OpenContourIdentity.cs` | `OpenContourEquivalence`: delete `PhaseWindowSamples` + `OutlineDeviation`; add the symmetric point-to-polyline Hausdorff with `min(direct, rot180)`; keep `CoincidenceToleranceMm` **at 0.1**; rewrite the class doc to state the rule, the trade, and the hull prohibition. Add `OverlayMm` (the centred CCW meaured loop) as the comparison basis. |
| `tests/TPNA_V2.Domain.Tests/OpenContourIdentityTests.cs` | add the rot180 group tests, the explicit Hausdorff negative control, and the ordering/winding invariance cases; UPDATE the two tests that assert a 180° rotation is `Different` (they encode the decision the user has now overruled). |
| `src/TPNA_V2.Application/EndCutDto.cs` | remove the repeated `" (normal-vs-axis)"` suffix from `SimpleKind` cells; keep the word in no per-row position. |
| `src/TPNA_V2.Application/ReportWriter.cs` | §3 header sentence already defines the convention — KEEP it; no per-row change needed once `Describe` drops the suffix. |
| `src/TPNA_V2.Application/HtmlReportWriter.cs` | same: the `.convention` paragraph stays, cells lose the suffix via `Describe`. |
| `src/TPNA_V2.Recognition.Isolation/Recognition/ContourEvidence.cs` | the evidence TEXT says "compared pointwise" — stale after this change; update the wording (no behaviour change). |
| `src/TPNA_V2.Recognition.Isolation/Mapping/PartRecords.cs` | doc comment says "compares it pointwise" — update wording only. |
| `src/TPNA_V2.Domain/ContourProof.cs` | doc comment says "pointwise" — update wording only. |
| `tests/TPNA_V2.Cli.Tests/EndCutDtoTests.cs` | the two `Describe()` literals carry the suffix; update to the new cell text. |
| `tests/TPNA_V2.Cli.Tests/ReportWriterTests.cs` | update the one exact-row literal; add the "degrees present, convention token not repeated per row" assertion. |
| `tests/TPNA_V2.Cli.Tests/HtmlReportWriterTests.cs` | assert the degrees value is present and the token appears once (the header), not per row. |
| `tests/TPNA_V2.Cli.Tests/EndCutMirrorWarningsTests.cs` | the warning text embeds `Describe()`; update the literal. |

Not touched: `ContourEquivalence` (closed tube), `ContourIdentity`, `TestFiles/`, any tolerance constant
other than keeping 0.1.

---

## 3. The comparison algorithm, with its measured cost

```
OverlayMm   = measured loop, reversed to CCW if needed, minus its area centroid   (no resample)
distance(a,b,pose) = max( max_i min_j cheb(a_i, edge_j(b)) , max_j min_i cheb(b_j, edge_i(a)) )
Equivalent(a,b)    = covers(a,b,identity) || covers(a,b,rot180)      each in both directions
```

- `cheb` = Chebyshev (L∞) distance, point-to-**segment**, closed form via candidate `t` values
  (endpoints + per-axis projections + the two equal-deviation solutions). Exact, not approximated.
- `rot180` maps `(x,y) → (−x,−y)`, which about the area centroid **is** the 180° in-plane rotation.
- **Two early exits, both sound:** (i) the loop's edges are ordered by their minimum X and a point skips
  every edge whose X span cannot reach the tolerance window; (ii) `Compare` is *threshold-shaped* — it
  stops at the first point with no edge within 0.1 mm, so a pair that must NOT match costs a handful of
  segment tests. `Distance` (the reporting/assertion API) computes the exact value with no early break,
  because a break there would make it a lower bound rather than a distance.

**Measured cost of the SHIPPED code** (`out/p5/perf3-U.log`, `out/p5/perf3-L.log`, probes
`scratch/p5-perf/` and `scratch/p5-perf2/`; 5000 reps, JIT-warmed):

| case | U channel (260 vertices) | L angle (195 vertices) |
|---|---|---|
| `Compare` ACCEPT, rot180-equivalent pair | **0.4409 ms** | **0.2804 ms** |
| `Compare` ACCEPT, same-pose pair | **0.3977 ms** | **0.2288 ms** |
| `Compare` REJECT (channel vs its rectangle) | **0.0002 ms** | **0.0003 ms** |
| `Distance`, exact, both poses | 0.99 ms | — |

Whole-job arithmetic at the reject rate (the case a real job is made of): 3 sections = 3 pairs =
**0.001 ms**, 7 sections = 21 pairs = **0.01 ms**, 20 sections = 190 pairs = **0.05 ms**,
50 sections = 1225 pairs = **0.30 ms**. The job is recognition-bound, not comparison-bound.

For reference, the naive unaccelerated point-to-segment loop measured **1.751 ms/pair** in probe 5,
and the brief's *prescribed* point-SET version over 360-point outlines measured **0.72 ms/pair** —
slower than the shipped measure AND wrong on its basis.

**End-to-end wall time (cold `dotnet run --project`, worker spawn + STEP import dominates):**

| job | before | after |
|---|---|---|
| U channel | 3823 ms | **2055 ms** (warm repeats 1374–1986 ms) |
| L angle | 1843 ms | **1881 ms** (warm repeats ~1360 ms) |
| SQ closed tube | — | **2021 ms** |

No regression; the U job is faster because it now forms ONE job instead of two.

---

## 4. RED test list (written and observed failing BEFORE the production edit)

In `tests/TPNA_V2.Domain.Tests/OpenContourIdentityTests.cs`:

1. `Channel_rotated_180_in_its_own_plane_is_the_SAME_part` — the user's locked rule on the channel
   fixture. **Currently red** (`Different`, because the old measure is pointwise-±2). This is the
   one-group test at the rule level.
2. `Angle_rotated_180_about_its_axis_is_the_SAME_part` — same for the L fixture. **Currently red**;
   this test already exists asserting `Different` and must be inverted.
3. `ANGLES_or_CHANNELS_180_rotated_form_ONE_group_in_the_GROUPING_LOOP` — the WIRING test: two
   definitions of *this* fixture, one of them rot180, through `CrossSectionGrouper.Group`, expecting
   **one** group and no reviews. **Currently red** (two groups). Without this, removing the rot180
   branch would leave the pure-function test green while the feature vanished — the failure mode the
   brief warns about.

In `tests/TPNA_V2.Cli.Tests/` (Part B):

4. `The_cut_schedule_states_the_angle_convention_once_and_never_per_row` (markdown) — asserts the
   degrees values are present AND `(normal-vs-axis)` occurs **exactly once** in the whole report (the
   §3 header). **Currently red**: measured 13 occurrences on `out/p5/base-U/report.md`.
5. `The_html_cut_schedule_states_the_angle_convention_once_and_never_per_row` — same for HTML.
   **Currently red** (3 occurrences measured in the existing test's own fixture: header + 2 cells).

## 5. The negative control that must keep REFUSING

6. `Hausdorff_the_channel_and_its_bounding_rectangle_are_14_mm_apart` — a DIRECT test of the measure,
   not routed through the classifier: build the channel fixture and its bounding rectangle from the
   channel's own point extremes, assert the returned distance is `> 0.1` and pin the measured value
   (`14.110123` on the real fixture basis; the synthetic 35×80 fixture measures `8.000000`). Pinned
   directly so a future widening of the measure fails HERE, named, not only inside a classifier test.
7. `Channel_is_not_equivalent_to_its_bounding_solid_rectangle` (existing) must stay green.
8. `Channel_is_not_equivalent_to_its_mirror` (existing) must stay green — and DOES with the new
   measure, because a C channel's mirror is congruent to it under rot180, so the two merge. **This
   existing test contradicts the user's locked rule and must be re-read carefully**: see §6.

## 6. The contradiction I must report, not paper over

`C80x8` is **centrosymmetric**: rotating it 180° in its plane gives exactly its mirror (the existing
test `Channel_rotated_180_about_its_axis_is_exactly_its_mirror` proves this and stays green). So for a
channel, "rot180 is the same part" and "a mirror is a different part" **cannot both hold** — they are
the same geometry. The user's ruling settles it in favour of rot180. Consequence, measured on the
synthetic fixture (`out/p5/probe6-U.log`):

```
C80x8 vs its mirror : rot180 distance = 0.000000 => Equivalent
```

So `Channel_is_not_equivalent_to_its_mirror` **will go red under the user's rule**. That is not a
regression; it is the rule's cost, and the brief's §A5/D2 tension is real. I will:
- keep the geometry test (`Channel_rotated_180_about_its_axis_is_exactly_its_mirror`) green, because
  it is the *proof* of the tension;
- replace `Channel_is_not_equivalent_to_its_mirror` with a test that states the measured fact —
  a channel's mirror IS its rot180, so it groups, and that is the user's locked decision;
- keep a genuine **chiral** mirror negative control on the ANGLE, whose mirror does NOT coincide with
  its rot180 (measured: L110 mirror = 52.654028 vs rot180 = 0.000000), so the "no silent merge"
  property is still pinned by a shape where it is meaningful.

This is the one place the brief's §A5 ("a mirror is Different") and the user's locked rule collide. I
follow the user's rule and report the collision with the measurement.

## 7. Mutations (both directions)

**Direction (a) — make the rot180 branch unreachable:**
- **M1**: in `OpenContourEquivalence`, delete the rot180 pose from the `||` (only `direct`).
  Expected red: tests **1, 2, 3**.
- **M2 (WIRING)**: keep the pure function correct but make `CrossSectionGrouper.Group` compare with
  `direct` only — i.e. call a direct-only variant at `CrossSection.cs:295`. Simpler and equally
  decisive: make `CrossSectionMatcher.CompareContours`'s open arm return
  `ContourRelation.Different` for the rot180 case. Expected red: test **3** only. If M2 leaves
  everything green, the wiring is dead and the feature is not shipped.

**Direction (b) — widen the measure so it always matches:**
- **M3**: raise the comparison tolerance in the measure to `1000.0` (or return 0 unconditionally).
  Expected red: test **6** (the explicit Hausdorff negative control) and **7** (the existing
  bounding-rectangle classifier test). If only 7 goes red, test 6 is not pinning the measure.
- **M4**: replace the sampled-vertex distance with a CONVEX HULL distance. Expected red: test **6**
  (channel vs its own bounding rectangle has the SAME hull, so the distance collapses to 0) — this is
  the brief's §A5 hull warning, made a test rather than a comment.

## 9. RESULTS (measured after the work)

| gate | required | measured |
|---|---|---|
| U channel jobs | **1** (was 2) | **1** — `out/p5/z-U/report.md`, `stocks=1 review=0`, 11 parts on one bar |
| L angle jobs | **1** (was 2) | **1** — `out/p5/z-L/report.md`, `stocks=2 review=0`, 11 parts |
| SQ closed tube `plan.json` | sha256 `f342c1a058d10e70…`, byte-identical | **`f342c1a058d10e70f2bf1e8fc3d1a4eeb5a19da8774dc3b1d181227813ed7c81`**, `cmp` clean |
| review | 0 | **0** on both open fixtures |
| Domain tests | green | **`Passed! - Failed: 0, Passed: 250`** |
| Cli tests | green | **`Passed! - Failed: 0, Passed: 123`** |
| Isolation tests | green | **`Passed! - Failed: 0, Passed: 90`** |
| ImportTests | green | **`Passed! - Failed: 0, Passed: 118`** |
| IntegrationTests | only the known pre-existing red | **`Failed: 1, Passed: 114`** — `ProseJunkStepIsHandledInsideTheChildProcessOnly`, `Expected: WorkerCrashed / Actual: LoadFailed`, reproduced identically on a PRISTINE `94a33a6` worktree |
| Desktop tests | green | **`Passed! - Failed: 0, Passed: 78`** |
| Part B token count | header only | real U report: **11 cut cells carried it before → 0 now**; md token count **13 → 2** (header + one mirror-warning bullet), html **25 → 3** (paragraph + the same bullet's two ends) |
| report.md / report.html / plan.json agreement | same job list + angles | **verified** for U, L and SQ: one job id each, plan angle set `{28.072, 30, 45, 61.928}` present in both renderings |

### Mutations actually executed

| # | mutation | red tests | verdict |
|---|---|---|---|
| **M1** | `Distance` returns the as-drawn value only — the rot180 pose is unreachable | **5**: both rot180 rule tests, both GROUPING_LOOP wiring tests, the mirror-tie test | caught |
| **M2** | **WIRING ONLY**: `CrossSectionMatcher.CompareContours`'s open arm compares `Identity.Value` instead of calling `OpenContourEquivalence` — pure function still correct | **exactly 2**: `The_GROUPING_LOOP_groups_a_channel_with_its_180_degree_rotation_into_ONE_group`, `…_an_angle_…`. All 5 rule-level tests **stayed green** | caught, and this is the proof the wiring is real |
| **M3** | `Distance` returns `0.0` — the measure always matches | **8**, including `Hausdorff_keeps_a_channel_and_its_own_bounding_rectangle_8_mm_apart`, `Hausdorff_does_not_collapse_a_hollow_profile…`, and the classifier control | caught |
| **M4** | Replace the sampled outline with its **convex hull** (poses unchanged — the confound-free version) | **2**: both direct Hausdorff controls. Measured under the mutation: H-profile vs its bounding rectangle = **0.000000 mm** (would merge a hollow profile with a solid bar) | caught by behaviour, not by a value coincidence |

An earlier, confounded M4 (hull *and* dropping rot180) went red for the wrong reason at 6.45 mm — still
refused — so it proved nothing. It was discarded and replaced by the isolated mutation above. This is
recorded because a mutation that "goes red" for the wrong reason is not evidence.

---

## 8. Definition of done

1. Sub-plan on disk before any `src/`/`tests/` edit. ✔ (this file)
2. RED observed with the exact `Failed! - Failed: N, Passed: M` line, redirected to a file.
3. GREEN with the exact `Passed!` line for **Domain**, **Cli**, **Isolation**, **ImportTests**.
4. `U channel → jobs = 1`, `L angle → jobs = 1` (measured 2 before), `review = 0` on both.
5. SQ `plan.json` sha256 **`f342c1a058d10e70f2bf1e8fc3d1a4eeb5a19da8774dc3b1d181227813ed7c81`**, unchanged.
6. All four mutations executed and each caught by the named test.
7. Per-pair cost measured and reported; U/L job wall time before → after.
8. `report.md` / `report.html` / `plan.json` agree on the job list and cut angles after Part A.
9. `(normal-vs-axis)` appears **exactly once** in each report (the §3 header / `.convention`).
10. Nothing committed; explicit paths staged.
11. Known pre-existing red `IsolatedWorkerRealTests.ProseJunkStepIsHandledInsideTheChildProcessOnly`
    untouched.
