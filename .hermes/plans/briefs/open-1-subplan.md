# Sub-plan — Open-section identity (open-section program, Phase 1)

**Brief:** `.hermes/plans/briefs/open-1.md` · **Parent plan:** `.hermes/plans/2026-11-14_233311-open-section-nesting.md` §1, §4 Phase 1, §8 (D1, D2, D3 locked).
**Branch:** `feat/occtsharp` @ `0550d0c` · **Baseline measured this session:** `dotnet test tests/TPNA_V2.Domain.Tests -c Release --nologo` → `Passed! - Failed: 0, Passed: 188, Skipped: 0, Total: 188` (`out/open1-baseline-domain.log`).
**Scope:** create `src/TPNA_V2.Domain/OpenContourIdentity.cs` and `tests/TPNA_V2.Domain.Tests/OpenContourIdentityTests.cs`. Nothing else. No commit.

---

## 0. Measured facts this plan rests on (with the command that produced each)

Both probes are pure python, no product code. Copies live in
`.hermes/plans/baselines/open-profiles/phase1-probe/`; logs in `out/`.

```
python3 C:/Users/Berke/AppData/Local/hermes/profiles/self-rewarding/cache/scratch/width_probe2.py > out/open1-probe-widths.log 2>&1
python3 C:/Users/Berke/AppData/Local/hermes/profiles/self-rewarding/cache/scratch/outline_model.py  > out/open1-probe-outline.log  2>&1
```

**M1 — the convex-hull width function is blind (corroborates the parent plan's table).**
`w(θ) = extent of the shape in direction θ`, 360 rays, `max|Δw|`:

| pair | `max abs dw` |
|---|---:|
| C80×8 vs itself | 0.0000 mm |
| **C80×8 vs its bounding solid rectangle 80×35** | **0.0000 mm** |
| **C80×8 vs mirrored C80×8** | **0.0000 mm** |
| C80×8 vs C120×8 | 40.0000 mm |
| L110×110×9 vs L120×120×9 | 14.1421 mm |

**M2 — the product's *other* width convention does not merely mis-classify a channel, it is
not finite on one.** `SectionContourMath.SupportWidths` (used at `ContourSectionReader.cs:491-492`)
casts from the loop's **area centroid**. The C80×8 area centroid is at (11.052239, 40.000000),
which lies **inside the open notch**; rays leaving it through the open face hit nothing, so the
profile contains `∞`/`NaN` and `ContourIdentity`'s own guard (`ContourIdentity.cs:55-56`, "must be
finite, strictly positive widths") rejects it. Measured: `C80x8 centroid-ray vs its own hull
profile max|dw| = inf mm`; `C80x8 w(90°) centroid-ray = 64.0` vs hull `80.0`.

**M3 — for BOTH shapes in scope, the mirror is reachable by a proper rotation.** Centroid-centred
point sets, compared exactly:

```
centred(rot180(C80x8))       == centred(mirror(C80x8))        : True     (180 deg.)
centred(rot90(L110x110x9))   == centred(mirror(L110x110x9))   : True     (90 deg.)
centred(rot180(C80x8))       == centred(C80x8)                : False    (not centrosymmetric)
centred(rot180(L110x110x9))  == centred(L110x110x9)           : False
```

**M4 — the planned comparison, measured on the real fixtures** (model of the algorithm in §7,
literal numbers quoted in the tests):

| pair | verdict | max point deviation |
|---|---|---:|
| C80×8 vs itself, translated 1000/−500, vertex list rotated, winding reversed | Equivalent | 0.000000 mm |
| **C80×8 vs bounding rectangle 80×35** | Different | **33.669983 mm** |
| **C80×8 vs mirrored C80×8** | Different | **43.317745 mm** |
| C80×8 vs C120×8 | Different | 20.000000 mm |
| L110×110×9 vs L120×120×9 | Different | **7.940290 mm** |
| L110×110×9 vs L110×110×9 rotated 180° | Different | 57.345972 mm |
| L110×110×9 vs mirrored L110×110×9 | Different | 101.000000 mm |

Perimeter 284.000 mm (C80×8), 440.000 mm (L110×110×9); sample step 0.788889 mm and 1.222222 mm
at 360 samples.

**M5 — a width-profile mutation taken on the *resampled* outline does NOT bite, and must not be
used.** Measured while mutation-checking: comparing hull extents of the 360-sample outlines reported
a nonzero difference for the channel-vs-rectangle pair, because arc-length resampling **cuts corners**
(a sample lands on a corner only by luck; the chord across a 90° corner is up to 0.789 mm shorter than
the path). That artefact is ~0.3 mm — above the 0.1 mm tolerance — so it makes a width comparison look
shape-aware when it is not. The faithful mutation measures the **measured** loop (§11), which is what
the product's own identity is fed and what the parent plan's 0.0000 mm refers to.


---

## 1. New type, not an extension of `ContourIdentity`

**Decision: new sealed type `OpenContourIdentity` (+ `OpenContourEquivalence`), same file.**

Reasons, in order of weight:

1. **The existing type cannot hold an open section without fabricating evidence.** Its constructor
   (`ContourIdentity.cs:48-57`) requires an inner profile of *equal, non-zero length* with every
   width strictly positive and finite. An open section has no bore. Any "extension" would have to
   either invent an inner profile (fabricated evidence — the one thing this project's identity type
   exists to prevent) or make `InnerWidthsMm` optional, which weakens the closed-tube invariant that
   `ContourEquivalence.Compare` (`ContourEquivalence.cs:108-110`) and `CrossSection` grouping rely on.
2. **Even the measurement is undefined, not merely wrong** (M2): the centroid-ray support-width
   function returns `∞` on a channel. There is no finite width profile to store.
3. **The discriminator is the type, which is the strongest possible one.** `ContourEquivalence.Compare`
   takes `ContourIdentity`; an `OpenContourIdentity` is not one, so *no* code path can compare an open
   section as a tube, and no runtime flag can be forgotten or set wrong. A boolean
   `IsOpen` on `ContourIdentity` would leave every existing call site compiling and silently
   comparing an open identity's width profile as if it were a tube's — exactly the failure this phase
   must make impossible.
4. **Closed-tube behaviour stays byte-identical by construction:** `ContourIdentity.cs`,
   `ContourEquivalence.cs`, `Profile.cs`, `CrossSection.cs` are not touched; the new type lives in a
   new file and is referenced by nothing else yet (Phase 3 wires it in).
5. **Trust boundary preserved.** The constructor is `internal`, like `ContourIdentity`'s; the
   `TPNA_V2.Domain.csproj` grants to `TPNA_V2.Recognition.Isolation` (the production minter) and
   `TPNA_V2.Domain.Tests` already exist, so no csproj edit is needed. The public, *validating* entry
   point `TryCreate(loops, out identity, out refusal)` is public so a caller (later the UI) can render
   its refusal; it can only succeed on a single closed loop.

## 2. Normalisation: translation removed, rotation NOT removed

**Decision: subtract the polygon's AREA CENTROID (shoelace centroid), then force CCW winding and a
deterministic anchor. No rotation alignment.**

Reasons:

- **Translation must go**: the same channel at a different world origin is the same part, and the
  section frame's origin is not a property of the part. Area centroid (not vertex mean) is chosen
  because it is a function of the *shape*, independent of how many vertices the CAD model puts on a
  fillet or where the loop starts; a vertex mean would drift with tessellation.
- **Rotation must not go, and this is forced, not preferred (M3).** For both shapes in scope the
  mirrored copy is congruent to the original under a **proper** rotation: 180° for the C channel,
  90° for the equal-leg angle. Therefore *any* comparison invariant to rotation+translation
  necessarily calls a channel equivalent to its mirror. D2 (locked) forbids that. There is no third
  option: rotation-invariance ⇒ mirror merges. So the identity is a **section-frame** identity: two
  observations are equivalent only when they agree in the frame they were measured in, which is the
  frame D1 will place parts in (`open face DOWN, web up`).
- **Consequence, stated plainly:** a copy of the same part modelled in another pose is reported
  `Different` (a split, never a merge). Cost of a false split: one duplicated group in the plan, two
  setups — visible, recoverable, no scrap. Cost of a false merge: a left-opening channel cut for a
  right-opening position, or a channel cut from solid bar stock — the wrong part on the saw. Fail
  closed. Phase 2's adapter must emit the D1 frame, which removes this cost in practice.

## 3. Symmetries that are physically the same part — and the one that is not

**Decision: only the identity is accepted. Mirror → `Different`. 180° in-plane rotation → `Different`.
No `MirrorOnly` verdict is issued for open sections.**

Reasons:

- **Mirror (D2, locked):** a left-opening and right-opening channel are different parts. Since a
  mirror match is a rotation match for these profiles (M3), the only way to honour D2 is to refuse
  the rotation quotient (§2), which automatically makes mirror → `Different`. The brief's test 3 is
  therefore satisfied by construction, not by a special case.
- **180° about the axis:** *explicitly refused*, with the reason measured. The brief suggests a
  symmetric channel is unchanged by 180°; it is not. `centred(rot180(C80x8))` equals
  `centred(mirror(C80x8))` exactly (M3) — i.e. rotating a channel 180° in its section plane produces
  the mirror image, because the channel is centrosymmetric. Encoding "180° rotation is the same part"
  would therefore merge mirrors and contradict D2 for the exact profile this phase exists to protect.
- **`ContourRelation.MirrorOnly` is deliberately not produced.** For an achiral profile a
  reflection-only match is indistinguishable from a rotation match (M3), so a `MirrorOnly` verdict
  would be a false statement about the relation; and implementing a reflection *detector* (full phase
  search of the reflected outline) also detects rotations, which is precisely the merge D2 forbids.
  "Never silently merge a mirror" is satisfied by never matching one. If the owner later wants a
  *review flag* for mirrored parts, that is Phase 2/3 work from the model's own orientation, not from
  the outline — and this plan says so rather than faking it here.

## 4. Resampling: arc-length uniform, 360 samples, anchored; no structural gate

**Decision: resample the closed outline to exactly 360 points at equal **arc length**, anchored at the
vertex of maximum +X projection (ties within 1e-6 mm broken by maximum +Y). Comparison is pointwise
with a ±2-sample phase window. No vertex-count or interior-angle gate.**

Reasons:

- **Arc length, not angle**: the outline is a polygon with corners; angular sampling would put zero
  samples on long straight legs and thousands near a corner. Arc length puts every sample on the
  material boundary, which is what is being compared.
- **360 samples** matches the codebase's one sampling convention (`SectionProfileAngle.Samples`,
  the 360-ray protocol) and resolves the thinnest feature we nest: step = perimeter/360 =
  **0.788889 mm** on C80×8 (8 mm flange ⇒ ~10 samples) and **1.222222 mm** on L110×110×9 (9 mm leg ⇒
  ~7 samples). A feature below ~0.8 mm is not resolvable — no tube or open profile in the product is
  that thin, and the 0.1 mm tolerance (§5) already cannot certify features near the step size.
- **Anchor, not lexicographic min**: an anchor on the extremal material point is meaningful and
  stable; a lexicographic minimum is a tie magnet at any symmetric shape. Only the *start index* is
  freed by the anchor — the frame is not.
- **The anchor's tie band is the comparison tolerance**, not an epsilon. A C 80×8's two flange tips
  are exactly equidistant in +X, so a 0.02 mm measurement wobble decides which is extremal; with an
  epsilon band the anchor flips by ~half the perimeter and one part becomes two identities. A vertex
  within 0.1 mm of the extreme is not a different shape, so it must not move the anchor. Pinned by
  test 12 (which fails with a 1e-6 band — measured).
- **±2-sample window** (0.0056 of the perimeter, ≤1.6 mm) exists only to absorb anchor jitter from
  measurement noise near an exact tie, so that two measurements of one part do not split. It cannot
  express a rotation of a non-circular outline (a phase shift of 1.6 mm is not a rigid rotation of a
  284 mm perimeter with 8 corners), so it does not weaken §2.
- **No vertex-count / angle gate**, for two reasons: (a) real vendor outlines carry root radii and
  chamfers, so vertex count is a property of the CAD export, not of the part — a hard gate would split
  the same profile modelled twice; (b) a structural gate would **mask the mutation check**: the
  channel outline has 8 vertices and the bounding rectangle 4, so a vertex-count gate would keep test
  2 green even after the comparison fell back to width profiles, and the test would no longer measure
  what it claims. The verdict must rest on the polyline alone.

## 5. Tolerance: reuse the existing contour tolerance, which is **0.1 mm**, not 0.05 mm

**Decision: `CoincidenceToleranceMm = ContourEquivalence.CoincidenceToleranceMm` (by reference, not a
new literal) = 0.1 mm.**

The brief says "reuse the existing contour tolerance (0.05 mm)". That premise is wrong in this tree,
and the code says so itself:

- `Profile.cs:11-14` — 0.05 mm is `ProfileDimensionTolerance`, and its doc states it applies **only**
  to screening specified section dimensions and "must never be reused as" a geometric comparison.
- `ContourEquivalence.cs:44-49` — the contour-comparison threshold is
  `CoincidenceToleranceMm = 0.1`, "calibrated against the approved fixtures (same-nominal-profile parts
  differ in their modelled contour by ~7e-3..4.3e-2 mm; genuinely different shapes differ by
  millimetres)", and its doc insists the two are separate rules with separate evidence.
  `SolidMeasurement.cs:939-945` records the same-part spread independently at 0.036 mm.

So the number in force for comparing shape is 0.1 mm, and reusing the *dimension* rule here would
import a rule its own documentation forbids. The measured margin is enormous either way: the
smallest "different" pair measured (L110 vs L120) is **7.940290 mm**, 79× the tolerance; the largest
same-part residual is 0.

**Flagged for the reviewer:** 0.1 mm is looser than the 0.05 mm dimension rule, and on today's
fixtures (≤0.043 mm same-part spread) 0.05 mm would also pass. Changing it is a one-line change at
that const reference; this plan does not invent a third number.

## 6. Determinism and dictionary-key usability

**Decision:** the normalised outline is a pure function of (point set, frame); `Value` is
`"open1:"` + the outline quantised to 0.0001 mm and serialised as fixed-format integers;
`Equals`/`GetHashCode` are ordinal over `Value`. `Compare` remains the tolerance-based *pairwise*
rule, exactly as `ContourIdentity`'s doc separates equality from equivalence.

Reasons:

- Same input twice ⇒ same `Value` (measured: normalisation self-consistency deviation 0.0), because
  every step is deterministic: winding is decided by the sign of the signed area, the centroid is a
  closed formula, the anchor is decided by a tolerance-banded max with a total order, and the
  resample is a fixed number of fixed-arithmetic steps.
- Quantum 0.0001 mm is the same serialisation quantum `ContourIdentity` already uses
  (`ContourIdentity.cs:30`), 1000× finer than the comparison tolerance, so it groups identity without
  competing with the tolerance rule.
- `GetHashCode` over `Value` with `StringComparison.Ordinal`, so a `Dictionary<OpenContourIdentity,…>`
  (the nester's grouping key) is correct: equal values ⇒ equal hashes. Test 8 pins it.
- The prefix is distinct (`open1:` vs `cray1:`) so an open identity's serialised form can never be
  mistaken for a tube's in a persisted plan or a log.

## 7. The algorithm, precisely

```
Normalise(loop):
  validate: >= 3 points, all finite, |signed area| > 0, perimeter > 0
  if signed area < 0: reverse the point order            # force CCW
  c = shoelace area centroid;  p_i -= c                  # translation removed
  anchor = argmax p.x, ties (within CoincidenceToleranceMm = 0.1 mm) by max p.y
  resample 360 points at s = s0 + k*perimeter/360, k = 0..359, s0 = arclength(anchor)
Compare(a, b):
  best = min over k in [-2,2] of max_i chebyshev(a.Outline[i], b.Outline[(i+k) mod 360])
  Equivalent iff best <= 0.1 mm else Different
```

## 8. API (new file only)

```csharp
public sealed class OpenContourIdentity : IEquatable<OpenContourIdentity>
{
    public const int SampleCount = 360;
    public const double CoincidenceToleranceMm = ContourEquivalence.CoincidenceToleranceMm;
    internal const string ValuePrefix = "open1:";
    public string Value { get; }
    public ImmutableArray<(double X, double Y)> MeasuredLoopMm { get; }   // evidence, as issued
    public ImmutableArray<(double X, double Y)> OutlineMm { get; }        // normalised, 360 samples
    public double PerimeterMm { get; }
    public double SignedAreaMm2 { get; }
    internal OpenContourIdentity(ImmutableArray<(double X, double Y)> loopMm);  // validates + normalises
    public static bool TryCreate(ImmutableArray<ImmutableArray<(double X, double Y)>> loopsMm,
                                 [NotNullWhen(true)] out OpenContourIdentity? identity,
                                 out string? refusal);
}
public static class OpenContourEquivalence
{
    public static ContourRelation Compare(OpenContourIdentity a, OpenContourIdentity b);
}
```

## 9. Refusals (literal text, pinned by a test)

| case | text |
|---|---|
| no loops | `open section: the section has no contour loop, so there is nothing to identify.` |
| a bore (≥2 loops) | `open section: 2 contour loops - a bore means a closed tube, not an open profile, and an open identity must never be issued for one.` |
| < 3 points | `open section: the outline has 2 points; an open profile needs at least 3.` |
| non-finite | `open section: the outline has a non-finite coordinate at point 3.` |
| zero area | `open section: the outline encloses 0.000 mm2; a degenerate outline is not a section.` |

A *closed tube* presents as two loops (outer + bore) and is refused by the second row — that is the
brief's test 7. A solid bar presents as one convex loop and is **accepted by this type on purpose**:
whether a single loop is an open profile or a solid bar is Phase 2's classification
(`ContourSectionReader`), and duplicating it here would both break the mutation check (§4) and put a
second classifier in the tree. Stated as a limitation, not hidden.

## 10. Tests, in the order they will be written (RED first, literal fixtures)

Fixture builders are analytic polylines in mm (no reader, no fixture files, nothing under `TestFiles/`):
`C80x8` = 80 tall × 35 flange × 8 thick, `C120x8`, `Rect80x35`, `L110x110x9`, `L120x120x9`,
plus `Mirror`, `Rotate180`, `Translate`, winding/vertex-order variants.

| # | test | asserts |
|---|---|---|
| 1 | `Channel_equals_itself` | `Compare` → `Equivalent`; two identities from the same loop are `Equal` and share `Value` |
| 2 | **`Channel_is_not_equivalent_to_its_bounding_solid_rectangle`** | `Different`; **the test the width profile fails (M4: 33.669983 mm)** |
| 3 | `Channel_is_not_equivalent_to_its_mirror` | `Different` (D2), 43.317745 mm |
| 4 | `Channel_80x8_is_not_equivalent_to_channel_120x8` | `Different`, 20.000000 mm |
| 5 | `Angle_110x110x9_is_not_equivalent_to_angle_120x120x9` | `Different`, 7.940290 mm |
| 6 | `Angle_110x110x9_rotated_180_about_its_axis_is_a_different_observation` | `Different` — encodes §3 |
| 7 | `Channel_rotated_180_about_its_axis_is_exactly_its_mirror` | centroid-centred `rot180(C80x8)` point set == `mirror(C80x8)` (pins M3; this is why §2 refuses rotation) |
| 8 | `Identity_is_translation_invariant_and_independent_of_loop_start_and_winding` | translate / rotate the vertex list / reverse the winding ⇒ same `Value` and `Equivalent` |
| 9 | `Same_loop_twice_gives_byte_identical_value_and_equal_dictionary_keys` | `Value` ordinal-equal twice; equal hashes; `Dictionary` lookup hits |
| 10 | `Outline_is_360_samples_anchored_and_centred` | `SampleCount`=360; `outline[0]` ≈ (23.94776119402985, 40); perimeter 284.0; area 1072.0 |
| 11 | `A_closed_tube_loop_set_is_refused_not_silently_accepted` | `TryCreate` false + the literal refusal of §9 row 2 |
| 12 | `Measurement_noise_below_the_tolerance_does_not_split_a_part` | a 0.02 mm wobble on the two flange tips (which flips which tip is extremal in +X) stays `Equivalent`; fails with an epsilon anchor band — added after the RED run proved it was needed |

**Cumulative totals:** Domain 188 → **200** passing (188 + 12), 0 failed.

## 10a. Execution record (what actually happened, in order)

| step | command | literal result |
|---|---|---|
| baseline (before any edit) | `dotnet test tests/TPNA_V2.Domain.Tests -c Release --nologo > out/open1-baseline-domain.log` | `Passed! - Failed: 0, Passed: 188, Skipped: 0, Total: 188` |
| RED 1 (tests, no type) | `> out/open1-red-1-compile.log` | `error CS0246: The type or namespace name 'OpenContourIdentity' could not be found` |
| RED 2 (type present, bounding-box placeholder comparison) | `> out/open1-red-2-shapeblind.log` | `Failed! - Failed: 3, Passed: 196, Skipped: 0, Total: 199` — `Channel_is_not_equivalent_to_its_bounding_solid_rectangle`, `…_to_its_mirror`, `Angle_…_rotated_180…` |
| RED 3 (anchor band 1e-6) | `> out/open1-red-3-anchor-noise.log` | `Failed! - Failed: 1, Passed: 199, Skipped: 0, Total: 200` — the noise test |
| GREEN | `> out/open1-green-domain.log` | `Passed! - Failed: 0, Passed: 200, Skipped: 0, Total: 200` |
| mutation (§11) | `> out/open1-mutation-widthprofile.log` | `Failed! - Failed: 3, Passed: 197, Skipped: 0, Total: 200`; test 2 `Expected: Different / Actual: Equivalent` |

## 11. Mutation check (the controller re-runs it)

Single-statement mutation in `OpenContourIdentity.cs`: in `OpenContourEquivalence.Compare`, replace
`OutlineDeviation(a.OutlineMm, b.OutlineMm)` with `WidthProfileDeviation(a, b)`, which compares the
convex-hull support-width profile the parent plan §1 names (`w(θ) = extent in direction θ`, 360 rays,
`max|Δw|`) of the **measured** loops (`MeasuredLoopMm`), everything else untouched.

**It must use `MeasuredLoopMm`, not `OutlineMm`** — see M5: on the resampled outline the mutation
silently passes, because corner cutting adds ~0.3 mm of false shape information. First attempt this
session used `OutlineMm` and produced `Passed! - Failed: 0, Passed: 199`, i.e. no proof; that is a trap
for whoever repeats this.

Result on the final code (sha256 `e4eda484b64716254d17a62a94a4a421b45387312ec72e5179d3bcc96087ffb7`),
`> out/open1-mutation-widthprofile.log`:

```
Failed!  - Failed:     3, Passed:   197, Skipped:     0, Total:   200
  Channel_is_not_equivalent_to_its_bounding_solid_rectangle   Expected: Different  Actual: Equivalent
  Channel_is_not_equivalent_to_its_mirror
  Angle_110x110x9_rotated_180_about_its_axis_is_a_different_observation
```

Reverted, re-run: `Passed! - Failed: 0, Passed: 200, Skipped: 0, Total: 200`.

## 12. Verification

- `dotnet test tests/TPNA_V2.Domain.Tests -c Release --nologo > out/open1-domain.log 2>&1` → `Failed: 0, Passed: 200`.
- `dotnet build TPNA_V2.sln -c Release > out/open1-build.log 2>&1` → 0 errors; warning count reported, no warnings "fixed" in files I do not own.
- `git status --short` → only the two new files (plus this plan and the probe copies) appear as untracked; no tracked file modified.
- Closed-tube behaviour: nothing under `src/` or `tests/` that existed before is edited, so the 188 baseline tests are the proof.

## 13. Rollback

Delete the two new files and the probe copies. No existing file is modified, so there is nothing else
to revert.

## 14. What a reviewer should argue with

1. **The fixed section frame** (§2/§3). It is the only D2-consistent choice given M3, but it costs a
   split when the same profile arrives in a different pose. Argue if Phase 2 cannot deliver the D1
   frame — then this phase needs a *signed* pose normaliser, not a looser comparison.
2. **Tolerance 0.1 vs the brief's 0.05** (§5). One line at the const reference.
3. **No `MirrorOnly` verdict** (§3). Correct for achiral profiles; if the owner wants mirror cases
   flagged for review rather than merely refused, that flag must come from the model's orientation in
   Phase 2, not from the outline.
4. **A convex single loop is accepted** (§9). Deliberate deferral to Phase 2; if Phase 1 is expected to
   refuse solid bars too, this type needs the concavity test that the mutation check forbids.
