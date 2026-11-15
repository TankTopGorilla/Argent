# Sub-plan — terminate recognition on a measured OPEN-SECTION verdict

Phase brief: `.hermes/plans/briefs/open-verdict.md`. This document is written BEFORE any edit to
`src/` or `tests/`, per the brief's "First action".

Repo state at sub-plan time: branch `feat/occtsharp`, **HEAD `0536d55`** (the brief quotes `79c937b`;
`0536d55` is the later docs commit "withdraw a phantom defect I recorded from my own measurement
artifact" — same tree for `src/` and `tests/`). Working tree has untracked `.hermes/plans/*` only.

---

## 1. The measurement that changes the design

The brief's model is: *one concave loop at mid-span ⇒ open section ⇒ terminal verdict.*
I measured the counter-example before designing anything, and it is decisive:

```
## pipe32-hole12 (synthetic D32x2, D12 cross-hole through both walls at mid-span)
  40 %: loops=2 [63pts/convex,63pts/convex] ACCEPTED RoundPipe 31.9735x31.9735 wall 1.9983
  50 %: loops=1 [128pts/concave(62)]        REFUSED[NoBore]
  60 %: loops=2 [63pts/convex,63pts/convex] ACCEPTED RoundPipe 31.9735x31.9735 wall 1.9983
  END-TO-END 94 ms status=Observed   (evidence: station=40% ... lowVsHighDeviation=0.0000mm)
```

**A pipe with a cross-hole has a CONCAVE single loop at mid-span.** Two lobes joined around the
drilled-out bore are not convex. So a convexity test at mid-span alone cannot be terminal: it would
reclassify the exact part the 40 %/60 % recovery exists to save. The verdict has to be *corroborated
across stations*, which is also what the open sections actually provide:

| fixture | 40 % | 50 % | 60 % |
|---|---|---|---|
| `P1-C channel 80 X 8 x 860.step` (real) | 1 loop, **concave** (128 reflex) | 1 loop, concave | 1 loop, concave |
| `P1-L L110X110X9(1)[11].step` (real) | 1 loop, **concave** (64 reflex) | 1 loop, concave | 1 loop, concave |
| `pipe32-hole12` (cross-hole pipe) | **2 loops, convex each** | 1 loop, concave | **2 loops, convex each** |
| `bar32-solid` (solid bar) | 1 loop, **convex** | 1 loop, convex | 1 loop, convex |

So the rule implemented is: **the mid-span single loop is concave AND every re-cut station that
produced a section also produced exactly one concave loop.** A cross-hole pipe vetoes itself at 40 %
and 60 % (two convex loops), a solid bar vetoes itself everywhere (convex), and an open section
corroborates at 3/3 stations. This is the difference between "the reader saw one concave loop" and
"the part measures as an open profile at every station I cut" — only the second is a verdict.

---

## 2. The convexity predicate

### Choice

A **rotational (signed-turn) test with a perpendicular-depth gate**, in `SectionContourMath`
(`src/TPNA_V2.Geometry/Recognition/SectionContour.cs` — the natural home: it already owns
`ContourLoop`, `SignedArea`, `NormalizeOrientation`, `ValidRing`).

For each vertex `b` with neighbours `a`, `c` (ring, wraparound):

```
cross   = (b-a) x (c-b)            mm²   (z of the 2D cross product)
winding = sign(SignedArea(ring))         (+1 CCW, -1 CW — never read from the input)
depth   = cross * winding / |c - a|      mm   (signed perpendicular offset of b from chord a→c)
```

`depth > +eps` = a left turn (convex vertex); `depth < -eps` = a right turn (**reflex** vertex);
`|depth| <= eps` = collinear within tolerance. The loop is **convex** when no vertex is reflex.

### Why this and not the alternatives

- **Not a bare cross-product sign test.** The loop is sampled (`ContourSectionReader.SamplesPerCurve
  = 64`, and `docs/section-contour-spec.md` §6 records that a STEP *straight* edge is 2 points while
  the same IGES edge is 64 collinear points). A bare `sign(cross)` calls a flat face concave the
  moment two consecutive sample points are collinear — i.e. every rectangle. The depth gate is what
  makes sampled flats read as "straight" instead of "turning".
- **Not cross-product sign comparison between adjacent edges** either: that is the same predicate
  without the epsilon, and it fails the same way.
- **Not convex-hull-area comparison.** It needs a hull implementation (O(n log n) vs O(n)), and its
  threshold is a dimensionless area *fraction* with no physical meaning for a machinist. On sigma's
  loops (2347–5608 points) the fraction is also dominated by tessellation noise. The depth gate is a
  **distance in mm**, directly comparable to the project's own measurement-error budget.
- **Dividing by `|c - a|`, not by `|b - a|`.** The quantity then means exactly what it claims: how
  far the vertex sits off the chord joining its neighbours, in mm. It is invariant to how densely
  the edge before `b` happens to be sampled, which matters because STEP and IGES deliver different
  densities for the same geometry.

### The epsilon: `1e-4` mm, and where the number comes from

`SectionContourMath.ConvexityDepthToleranceMm = 1e-4` — the same "float noise only" scale as the
file's existing `StitchToleranceMm = 1e-4`, applied to the same measured data, but justified here on
its own terms by measurement on all 8 committed convex loops and both real open sections:

| quantity | measured | ratio to 1e-4 |
|---|---|---|
| reflex vertices on every convex real loop (pipe STEP/IGES, 45×45, 60×40, 40×40) | **0** at every station | — |
| double-precision noise floor on these coordinates (|coord| ≤ ~1700 mm) | ~1e-16 mm depth | 1e12× below |
| **smallest genuine concavity**, real channel (R8 fillet chain) | **2.152E-03 mm** | 21.5× above |
| smallest genuine concavity, real angle (R9 fillet chain) | **3.716E-03 mm** | 37× above |
| sharp notch corners, real channel / angle | 39.2 mm / 77.8 mm | 4–8e5× above |
| Phase A's worst contour measurement error (`ContourSectionReader` doc) | 0.0099 mm | 99× above |

The binding constraint is **not** the flat-face case (which produces *exact* zero, not noise) but the
**fillet-arc case**: on the real channel the 128 "reflex vertices" are the R8 fillet being
tessellated, each turning 2.15E-3 mm off its neighbours' chord. A gate of 1E-2 mm — which a naive
"is the cross product small" guess would suggest — makes the real channel **CONVEX** (verified: at
eps 1E-2 the probe reports `nonCollinear=4 reflex=0 -> CONVEX`, i.e. only the two sharp notch corners
survive). That is the trap in this phase, and 1e-4 sits 21× under it while still 100× below the
instrument's own error, so a turn the predicate ignores is a turn the cut could not have measured
anyway.

**Documented limit** (recorded in the XML doc): a reflex turn shallower than 1e-4 mm over its chord
reads as straight. At `SamplesPerCurve = 64` that is a fillet radius below ~0.7 mm — an order of
magnitude under the contour reader's 0.0099 mm accuracy.

### API

```csharp
public const double ConvexityDepthToleranceMm = 1e-4;
/// True when no vertex turns inward by more than ConvexityDepthToleranceMm.
/// Throws ArgumentException for a ring that bounds no material (same contract as SignedArea).
public static bool IsConvex(ContourLoop loop);
```

Pure arithmetic — keeps the file's "no CAD type may appear here" rule intact.

---

## 3. The enum / refusal change

`ContourSectionReader.ContourRefusal` is a **public enum on a public type**. `grep -rn "ContourRefusal"
src/ tests/` finds: `ContourSectionReader.cs` (the enum, its 6 assignment sites), `PartRecognizer.cs`
(2 comparisons, the `SectionAt.Refusal` field, 3 constructor sites), and 3 test sites. **There is no
exhaustive `switch` over it anywhere** and it never crosses the isolation/worker boundary (no
`Refusal` token in `TPNA_V2.Recognition.*`), so adding a member cannot break serialization.

New member beside `NoBore`:

```csharp
/// <summary>
/// One loop and no bore, where that single outline is CONCAVE: an OPEN profile (channel, angle,
/// ...). Distinct from <see cref="NoBore"/> because the reason a machinist reads must say what
/// the part actually is — NoBore's text ("a solid bar is not a tube") is simply wrong for a
/// channel. The caller must still re-cut clear of mid-span first: a cross-hole pipe's mid-span
/// section is ALSO a concave single loop (measured), so this refusal is corroborated across
/// stations before it may terminate the part.
/// </summary>
OpenSection,
```

### The `loopCount == 1` branch

**Before** (`ContourSectionReader.cs:377-384`):

```csharp
if (loopCount == 1)
{
    reason = Refuse(
        "1 loop and no bore: a tube needs an inner loop to measure a wall, and a solid " +
        "bar is not a tube");
    refusal = ContourRefusal.NoBore;
    return false;
}
```

**After** — unchanged for a convex loop, split for a concave one:

```csharp
if (loopCount == 1)
{
    ContourLoop only = loops[0];
    if (only is null)
    {
        reason = Refuse("loop 0 is null");
        return false;
    }

    // One loop means a solid bar OR an open section, and the difference is measurable on the
    // loop itself: a solid bar's outline is convex, an open profile's is not (the channel notch
    // and the angle's inner corner are reflex vertices; so is every vertex of a tessellated
    // fillet chain, which is why the gate is a depth in mm and not a cross-product sign).
    if (!SectionContourMath.IsConvex(only))
    {
        reason = Refuse(
            "1 loop and no bore, and that single outline is CONCAVE (it turns back on itself) " +
            "- an OPEN profile such as a channel or an angle, not a closed tube: a tube needs " +
            "an inner loop to measure its wall. Open profiles are not supported yet");
        refusal = ContourRefusal.OpenSection;
        return false;
    }

    reason = Refuse(
        "1 loop and no bore: a tube needs an inner loop to measure a wall, and a solid " +
        "bar is not a tube");
    refusal = ContourRefusal.NoBore;
    return false;
}
```

Note the reason string: it contains **`"no bore"`** (so `Gap5ShapeTests`' channel assertion
`Contains("no bore")` stays true) and it does **not** contain `"solid"` (so the open-section message
never claims to be a solid bar, and the solid-bar test's `Contains("solid")` still pins the *NoBore*
text). `"1 loop and no bore"` is kept as the shared prefix of both — it is a true statement about
both.

---

## 4. The `NoBore` branch in `PartRecognizer.TryContourSection`

### Before (`PartRecognizer.cs:634-668`)

```csharp
if (mid.Refusal == ContourSectionReader.ContourRefusal.NoBore)
{
    // ... comment: a cross-hole removes the bore at exactly mid-span ...
    SectionAt low  = CutAt(shape, axis, tMin + 0.4 * span, span);
    SectionAt high = CutAt(shape, axis, tMin + 0.6 * span, span);
    if (low.Section is not null && high.Section is not null)
    {
        double agreement = WidthDeviation(low.Section, high.Section);
        if (agreement <= ContourEquivalence.CoincidenceToleranceMm)
        {
            evidence.Add("station=40% (the mid-span cut found no bore: ...) lowVsHighDeviation=...");
            contourLoopCount = low.Loops;
            section = low.Section;
            return ContourAttempt.Classified;
        }
        evidence.Add("station=40% midCutNoBore lowVsHighDeviation=... (above the ... limit)");
    }
}

// Multi-interval..., a mid-span cut that cannot measure, and every other refusal keep the
// established fall-through.
reason = mid.Reason;
return ContourAttempt.FallThrough;
```

### After

```csharp
// A cross-hole pipe's mid-span section is a CONCAVE single loop too (measured: D32x2 with a D12
// hole reads 1 loop / 62 reflex vertices at 50 %), so BOTH single-loop refusals owe the recovery
// a chance. The verdict only becomes terminal below, once the re-cuts have failed to find a bore.
if (mid.Refusal is ContourSectionReader.ContourRefusal.NoBore
                or ContourSectionReader.ContourRefusal.OpenSection)
{
    SectionAt low  = CutAt(shape, axis, tMin + 0.4 * span, span);   // unchanged
    SectionAt high = CutAt(shape, axis, tMin + 0.6 * span, span);   // unchanged
    if (low.Section is not null && high.Section is not null)
    {
        double agreement = WidthDeviation(low.Section, high.Section);
        if (agreement <= ContourEquivalence.CoincidenceToleranceMm)
        {
            evidence.Add(...);                  // unchanged
            contourLoopCount = low.Loops;       // unchanged
            section = low.Section;              // unchanged
            return ContourAttempt.Classified;   // unchanged
        }
        evidence.Add(...);                      // unchanged
    }

    // ---- OPEN-SECTION VERDICT (new) ------------------------------------------------------
    // The recovery found no bore. An open profile is the one single-loop section that still
    // says something definite: it is concave at EVERY station cut. That is what separates it
    // from a solid bar (convex everywhere -> keeps falling through unchanged) and from a
    // cross-hole pipe whose bore the re-cut could not restore (convex 2-loop sections at 40/60
    // veto it, so it keeps today's path). 313 s of ray scan re-derives what 0.1 s already knew.
    if (mid.Refusal == ContourSectionReader.ContourRefusal.OpenSection
        && low.Refusal == ContourSectionReader.ContourRefusal.OpenSection
        && high.Refusal == ContourSectionReader.ContourRefusal.OpenSection)
    {
        evidence.Add($"stations=40%/50%/60% concaveOpenSection=True (the section is concave at " +
                     $"all three stations, so it is an open profile, not a solid bar)");
        reason = mid.Reason;
        return ContourAttempt.Verdict;
    }
}

// Multi-interval..., a mid-span cut that cannot measure, and every other refusal keep the
// established fall-through.
reason = mid.Reason;
return ContourAttempt.FallThrough;
```

`ContourAttempt.Verdict` is the existing terminal arm: the caller (`PartRecognizer.cs:194-206`)
already emits `sectionSource=contour verdict reason=...` and returns
`RecognitionStatus.MeasurementFailed` with that reason, never reaching the topology screen or a ray.

### The solid bar: measured, and deliberately NOT short-circuited

Brief item 3 asks for the current cost, then a recorded decision. Measured end-to-end on
`Gap5Solids.SolidBar()` (`bar32-solid`, synthetic D32 solid bar, 200 mm, 3 faces):

```
[phase] contour done 15ms ok=False
[phase] scan-mid done 32962ms fine=360
[phase] scan-check done 61630ms fine=360
END-TO-END 61634 ms status=MeasurementFailed
reason: section is not a closed single-interval tube/pipe: 0/360 rays fit the support-width model
```

**61 634 ms to reach the same refusal it had at 15 ms.** It also refuses, and it also wastes the
scan — but this phase leaves it on the fall-through path, because:

1. Its refusal message is *already correct* ("a solid bar is not a tube"); the open-section phase
   changes no text a solid bar's machinist reads.
2. Short-circuiting it would change an end-to-end reason string that no test in this phase owns, and
   the brief scopes this phase to open sections.
3. It is the exact shape whose loop is *indistinguishable* from a cross-hole pipe's re-cut stations
   (both convex), so any tuning mistake there hits the recovery this phase exists to protect.

Recorded as a follow-up: **`bar` short-circuit = a second, separate phase** with its own before/after
(baseline measured here: 61 634 ms, `0/360 rays fit the support-width model`).

---

## 5. RED tests — names and literal expectations

New file `tests/TPNA_V2.Geometry.ImportTests/OpenSectionVerdictTests.cs`
(`[Collection(RealFixtureCollection.Name)]` — the real-fixture collection serialises OCCT use; two of
these tests import real customer files and one builds+imports a synthetic solid).

### RED = compile failure (the predicate does not exist)

| test | literal expectation |
|---|---|
| `C_a_sampled_rectangle_is_convex_even_though_flats_carry_collinear_points` | `Assert.True(SectionContourMath.IsConvex(loop))` on a 400×200 rectangle with 20 collinear samples per flat (81 points) |
| `C_a_sampled_regular_hexagon_is_convex` | `Assert.True(...)`, 6 sides × 10 samples + collinear flats |
| `C_a_sampled_circle_is_convex` | `Assert.True(...)`, 256-point tessellated circle |
| `C_a_sampled_channel_outline_is_concave` | `Assert.False(...)` on the C outline (sharp corners + collinear flats) |
| `C_a_sampled_angle_outline_is_concave` | `Assert.False(...)` on the L outline |
| `C_a_reflex_turn_below_the_depth_gate_reads_as_convex` | rectangle with one vertex pulled inward by 1e-5 mm → `Assert.True(...)`; the same vertex pulled inward by 1e-2 mm → `Assert.False(...)` |
| `C_a_fillet_chain_tessellated_the_way_a_cut_delivers_it_is_concave` | channel outline whose inner corners carry an R8 arc sampled at 64 points/quarter → `Assert.False(...)` (this is the real-fixture case that a 1e-2 mm gate would get wrong) |
| `C_tryclassify_names_a_single_concave_loop_an_open_section` | `Assert.Equal(ContourRefusal.OpenSection, refusal)`, `Assert.Contains("no bore", reason)`, `Assert.Contains("CONCAVE", reason)`, `Assert.Contains("open", reason, OrdinalIgnoreCase)` |
| `C_tryclassify_still_names_a_single_convex_loop_a_no_bore_solid` | `Assert.Equal(ContourRefusal.NoBore, refusal)`, `Assert.Contains("solid", reason)` |

RED is `error CS0117: 'SectionContourMath' does not contain a definition for 'IsConvex'` (and
`'ContourRefusal' does not contain a definition for 'OpenSection'`).

### RED = a real timing failure (run BEFORE the fix, number pasted in the report)

| test | expectation |
|---|---|
| `P1_C_channel_terminates_on_the_contour_verdict_in_seconds` | `PartRecognizer.ObserveBatch` on `TestFiles/U profile - 80x8/STEP/P1-C channel 80 X 8 x 860.step` → `Assert.Equal(MeasurementFailed, status)`; reason contains `"open"` (OrdinalIgnoreCase) and `"no bore"`; `Assert.DoesNotContain(evidence, e => e.Contains("scan progress"))`; **`Assert.True(elapsed < TimeSpan.FromSeconds(5), "...")`** with the measured number printed |
| `P1_L_angle_terminates_on_the_contour_verdict_in_seconds` | same for `TestFiles/L Profile/STEP/P1-L L110X110X9(1)[11].step` |

Measured before (this phase's before/after evidence, brief): channel **313 394 ms**, angle **440 s**.
My own probe of the *synthetic* channel (`Gap5Solids.Channel()`, 100×50×10 × 300) measured
**119 564 ms** end-to-end, which is the same defect at a smaller ray count.

### The regression this phase exists to protect

| test | expectation |
|---|---|
| `Cross_hole_pipe_still_recovers_its_bore_from_the_40_and_60_percent_cuts` | `Gap5Solids.SideHolePipe()` → `PartRecognizer.RecognizeBatch` → `Assert.Equal(Observed, status)`, `Assert.Null(ReviewReason)`, `PipeProfileDimensions` with `OutsideDiameterMm == 31.973 (±0.05)`, `WallThicknessMm == 1.998 (±0.02)`, `LengthMm == 300.0 (±0.01)`, evidence contains a line containing `"mid-span cut found no bore"` |

Pinned nominal basis: the comment at `PartRecognizer.cs:635-641` records "a D32x2 pipe with a D12
cross-hole read 1 loop at 50 %, and clean 31.973 mm / 1.998 mm sections at 40 % and 60 %, agreeing to
0.0000 mm". My independent probe reproduces it exactly (31.9735 / 1.9983, `lowVsHighDeviation=0.0000mm`,
end-to-end 94 ms, `Observed`) — so the asserted values are the measured ones, not values read back
from a constant.

### Existing assertions this phase changes (and why)

| file:line | current | change | why |
|---|---|---|---|
| `Gap5ShapeTests.cs:221` | `Assert.Equal(NoBore, refusal)` on the **channel** | → `Assert.Equal(OpenSection, refusal)` | sanctioned by the brief: the phase exists to make a channel stop reporting as a solid bar. `Contains("no bore")` (line 222) is kept true by the new text — verified by design, asserted by test. |
| `Gap5ShapeTests.cs:206` (solid bar) | `Assert.Equal(NoBore, …)` + `Contains("1 loop and no bore")` + `Contains("solid")` | **unchanged** | a solid bar is convex, so it keeps `NoBore` and its exact text. This is the sharpest constraint, and it is satisfied by construction. |
| `ContourSectionReaderTests.cs:479` | `Assert.Equal(NoBore, …)` on `Outer(Rectangle(45,45))` | **unchanged** | a bare rectangle is convex → still `NoBore`. The brief allowed an edit; measurement says none is needed, and leaving it untouched makes it a free regression guard on the convex branch. |
| `ContourSectionIntegrationTests` (sigma) | — | **not touched** | sigma is `MultiInterval`/face-count, a different branch. Re-run filtered, line reported. |

No timing assertion owned by another phase is touched.

### Mutation requirement

After GREEN: force `SectionContourMath.IsConvex` to `return true;` (before its body) and re-run only
the two real-fixture tests. Expected: both fail on the **timing** assertion (they fall back to the
scan) and/or the reason assertion. If they still pass, the recogniser is not consulting the
predicate. Restore, re-run, GREEN again.

---

## 6. Measured baselines (this machine, HEAD `0536d55`, Release)

| suite | command | measured BEFORE | measured AFTER |
|---|---|---|---|
| `TPNA_V2.Geometry.ImportTests` | `dotnet test tests/TPNA_V2.Geometry.ImportTests -c Release --nologo` | **Failed: 0, Passed: 76, Total: 76** (40 s) | **Failed: 0, Passed: 89, Total: 89** (39 s) |
| `TPNA_V2.Geometry.IntegrationTests` **filtered** | `--filter "FullyQualifiedName~ContourSectionIntegrationTests"` | **Failed: 0, Passed: 5, Total: 5** (5 s) | **Failed: 0, Passed: 5, Total: 5** (4 s) |
| worker rebuild (required — the worker carries its own `Geometry.dll`) | `dotnet build src/TPNA_V2.Recognition.Worker -c Release` | `0 Warning(s) 0 Error(s)` | `0 Warning(s) 0 Error(s)` |
| solution, full rebuild | `dotnet build TPNA_V2.sln -c Release --no-incremental` | — | `0 Error(s)`, **4 warnings** (all pre-existing, in files this phase did not touch: `ResponseValidator.cs:113`, `FailClosedTests.cs:89`, `ProtocolTests.cs:565`×2) |

Totals: ImportTests **76 → 89** (13 new `[Fact]`s in `OpenSectionVerdictTests.cs`; the file gained one
more than planned — the degenerate-single-loop contract test, added because the guard that keeps
`TryClassify` from throwing on an invalid ring is a decision this phase introduced). Filtered
integration stays **5**. Build 0 errors.

### Before / after wall clock, both real parts (`PartRecognizer.ObserveBatch`, Release)

| part | before (brief) | before (my RED run) | **after (measured)** | speed-up |
|---|---|---|---|---|
| `P1-C channel 80 X 8 x 860.step` | 313 394 ms | **6 m 47 s** (407 s, `Failed!`) | **149 ms** | ~2 100x vs brief / 2 700x vs RED |
| `P1-L L110X110X9(1)[11].step` | 440 s | **20 s** (RED, `Failed!`) | **39 ms** | ~11 000x |

Mutation (`IsConvex` forced to `return true`): both real-fixture tests **failed on the timing
assertion** — channel **521.2 s**, angle **18.8 s** — proving the recogniser consults the predicate.
Restored; `grep -rn MUTATION src/ tests/` is clean.

Probe artefacts (disposable, `scratch/gap5/`, not tracked, not part of the product):
`ConvexProbe.cs`, `DecisionProbe.cs`, `VerdictProbe.cs` + three `Program.cs` dispatch lines. Logs under
`out/` (git-ignored).

---

## 7. Rollback point

**`git checkout -- .` at HEAD `0536d55`** restores the tree exactly. The diff is confined to:

```
src/TPNA_V2.Geometry/Recognition/SectionContour.cs        (+ predicate: const, IsConvex, helpers)
src/TPNA_V2.Geometry/Recognition/ContourSectionReader.cs   (enum member + loopCount==1 split)
src/TPNA_V2.Geometry/PartRecognizer.cs                     (NoBore branch: dispatch + verdict arm)
tests/TPNA_V2.Geometry.ImportTests/OpenSectionVerdictTests.cs   (new)
tests/TPNA_V2.Geometry.ImportTests/Gap5ShapeTests.cs       (one assertion, line 221)
```

Nothing else. Not committed (the controller reviews and commits).

---

## 8. Order of work

1. Write this sub-plan. ✔
2. Write `OpenSectionVerdictTests.cs` → **RED (compile failure)**: record `error CS0117`.
3. Make it compile minimally? **No** — the timing tests must be observed failing *before* the product
   change. So: add the *enum member and predicate only* (no caller change) so the file compiles, then
   run the two real-fixture tests → **RED (timing)**: paste the real `Failed!` line and elapsed ms.
4. Add the `TryContourSection` verdict arm (the product change) → those two go GREEN.
5. Fix the one sanctioned assertion (`Gap5ShapeTests:221`) and confirm the solid-bar test never moved.
6. Full `ImportTests` (expect 86) + filtered integration (expect 5).
7. Mutation: `IsConvex → true` ⇒ the two real tests must fail; restore.
8. Report. Do not commit.
