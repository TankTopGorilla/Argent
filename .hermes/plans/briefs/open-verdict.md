# Brief — terminate recognition on a measured OPEN-SECTION verdict (recognition short-circuit)

**Measured severity, from the controller's own stage probe on one C-channel part**
(`TestFiles/U profile - 80x8/STEP/P1-C channel 80 X 8 x 860.step`, current HEAD):

```
[phase] import done        61 ms
[phase] contour done      116 ms  ok=False      <- the contour reader ALREADY refuses
[phase] scan-mid done  313394 ms  fine=103      <- the ray scan spends 5.2 min to agree
```

The contour reader measures the section and refuses it in **116 ms**. `PartRecognizer` then falls
through to the 360-ray scan, which re-measures the same section for **313 394 ms** and produces the
same refusal. On the four-part U-profile job that is a **>600 s timeout**; the L profile takes **440 s**.
Nothing is missing — the answer is known in 0.12 s and then thrown away.

**This is the whole point of the phase.** A workshop cannot wait 5–10 minutes to be told "this profile
is not supported yet". Getting that to under a second, with the same refusal text, is the win.

## The defect, precisely

`ContourSectionReader.TryClassify` collapses two different facts into one refusal:

```
if (loopCount == 1)
{
    reason = "1 loop and no bore: a tube needs an inner loop to measure a wall, and a solid bar is not a tube";
    refusal = ContourRefusal.NoBore;
    return false;
}
```

One loop means **either** a solid bar **or** an open section (channel, angle). `PartRecognizer` then
treats `NoBore` as "cannot settle it -> re-cut clear of mid-span, else `FallThrough`" — deliberately,
because a pipe with a laser cross-hole also loses its bore exactly at mid-span and must still be
recovered. So the honest fast case cannot be separated from the recovery case today.

The two must keep working:

| case | one loop at mid? | must end as |
|---|---|---|
| pipe with cross-hole (Ø32×2, D12 hole) | yes | **recovered** at 40 %/60 %, classified as a tube |
| solid bar | yes | refused, and fast |
| **open section (C 80×8, L 110×110×9)** | yes | refused, and **fast** — the target of this phase |
| sigma (257 faces) | n/a | refused by the **face-count screen**, message unchanged |

## Three existing tests will push back — read this before you design

The controller traced these; do not rediscover them the hard way.

**1. `Gap5ShapeTests.Solid_bar_is_refused_by_the_cut_and_not_measured_as_a_tube`** pins
`ContourRefusal.NoBore`, `Contains("1 loop and no bore")` and `Contains("solid")` on a **convex solid
bar**. So if you make the single-loop reason say "open section", **that test goes red**. This is the
sharpest constraint in the phase:

- The solid bar must keep a reason containing `solid`.
- The open section must stop claiming to be a solid bar.
- Therefore `NoBore` cannot be one shared message any more: you need **two** refusals (or one refusal
  plus a discriminator the caller reads). That is the design decision the phase is really about.

**2. `Gap5ShapeTests.Open_channel_is_refused_by_the_cut_and_not_measured_as_a_tube`** pins
`NoBore` + `Contains("no bore")` on a **channel**. Its `NoBore` assertion will also need updating when
you split the enum — updating **that assertion is expected and sanctioned**, because the phase exists to
distinguish these two. Say which assertions you changed and why in your report. You may change
`Assert.Equal(NoBore, refusal)` to your new value and keep `Contains("no bore")` true if your new
reason still says it.

**3. `ContourSectionReaderTests`** line ~479 asserts `NoBore` for a bare rectangle with no hole (same
situation as #1).

You **may** edit those three assertions. You may **not** edit `ContourSectionIntegrationTests`
(sigma's face-count message and wall-clock ceiling), and you may not weaken any timing assertion other
than the ones this phase's own tests add.

**4. The cross-hole recovery has no committed test.** `grep -rn "cross-hole\|CrossHole" tests/` returns
nothing; the recovery is documented in a comment at `PartRecognizer.cs:635-641` and was proven by a
throwaway probe. So there is **no suite that will catch you breaking it** — which makes it your most
important test to write. The comment records the measurement: "a D32x2 pipe with a D12 cross-hole read
1 loop at 50 %, and clean 31.973 mm / 1.998 mm sections at 40 % and 60 %, agreeing to 0.0000 mm".
Build that solid (a Ø32×2 pipe with a Ø12 radial hole through both walls at mid-span) with
`Gap5Solids`-style construction — follow `tests/TPNA_V2.Geometry.ImportTests/Gap5Solids.cs` for the
pattern — and assert it still classifies as a tube with the bore recovered. **Without that test the
phase can silently delete the recovery.**

## The discriminator: convexity of the single loop

A solid bar's section is a **convex** loop. An open section's is **concave** — the channel notch and the
angle's inner corner are reflex vertices. That is a property of the measured loop, available in
`SectionContour`/`ContourLoop.Points`, and it costs microseconds.

**No convexity helper exists in the tree** (`grep -ri convex src/TPNA_V2.Geometry/` returns nothing) —
you will write one. Design decision you must make, state, and justify in your sub-plan:

- **Which predicate.** Rotational (cross-product sign consistency over consecutive edge pairs) versus
  convex-hull-area comparison versus a local reflex test with a straightness epsilon. Note the loop is
  **sampled** (`SamplesPerCurve = 64`), so collinear points along a flat face will produce
  near-zero cross products: a naive `sign` test will call a rectangle concave. Say how you handle that
  (epsilon on the cross product scaled by edge lengths, in mm² — not a bare absolute constant).
- **Where it lives.** `SectionContourMath` already holds loop geometry (`SignedArea`,
  `NormalizeOrientation`, `ContourLoop`, `ValidRing`). That is the natural home; a new file is fine if
  you justify it.
- **What tolerance.** Express it as an area or a distance in mm, and say where the number comes from.
  Reuse `ContourEquivalence.CoincidenceToleranceMm = 0.1` only if it is genuinely the right scale here;
  the existing doc for that constant describes *identity comparison*, not shape classification, so do
  not reuse it reflexively.

## Scope

- Add the convexity predicate and a way for the caller to distinguish an open section from a solid bar.
  **Preferred:** a new `ContourRefusal.OpenSection` beside `NoBore` — the reason string a machinist
  reads must say what the part actually is, and `NoBore`'s current text ("a solid bar is not a tube")
  is simply wrong for a channel. Note this is a **public enum** on a public type; check for exhaustive
  switches over it (`grep -rn "ContourRefusal" src/`) before adding a member, and handle every one.
- In `PartRecognizer.TryContourSection`, the `NoBore` branch must:
  1. **keep** the 40 %/60 % re-cut recovery exactly as it is (cross-hole pipes must still classify);
  2. after the re-cut also fails to find a bore, check convexity of the single loop and return
     `ContourAttempt.Verdict` (which already terminates with `MeasurementFailed`) instead of
     `FallThrough` **when the loop is concave**;
  3. leave a genuinely convex single loop (solid bar) on whatever path it takes today — measure that
     first and say what it currently costs, then decide and record whether it also short-circuits.

**You may NOT change sigma's message or its path.** `ContourSectionIntegrationTests` pins
`topology: 257 faces exceeds` (line 262) and a wall-clock ceiling (line 268). Sigma is
`MultiInterval`/face-count, a different branch — do not touch it, and re-run that test to prove it.

## Files

- `src/TPNA_V2.Geometry/Recognition/SectionContour.cs` (convexity predicate) — and/or
  `ContourSectionReader.cs` (refusal plumbing). Both are yours.
- `src/TPNA_V2.Geometry/PartRecognizer.cs` — the `NoBore` branch only.
- `tests/TPNA_V2.Geometry.ImportTests/` — new test file for the predicate and the recogniser decision.

Another subagent is **not** running right now; you own these files exclusively for this phase. Still,
keep the diff to the branches named above — no drive-by refactors.

## Tests — RED first, and they must be able to fail

`tests/TPNA_V2.Geometry.ImportTests/OpenSectionVerdictTests.cs` (name yours to taste):

1. **Convexity predicate, synthetic:** a regular hexagon and a rectangle (sampled, like the reader
   does) are **convex**; a C-channel outline and an L outline are **concave**. Pin the literal
   booleans. Include one loop with **collinear sample points** on a flat face and assert it still reads
   convex — this is the epsilon test.
2. **The real channel short-circuits:** `PartRecognizer.ObserveBatch` on
   `TestFiles/U profile - 80x8/STEP/P1-C channel 80 X 8 x 860.step` ends `MeasurementFailed` with a
   reason that names an open/non-convex section, **and completes in under 5 s**. Use a literal
   `Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5))` with the measured value printed; the
   current number is 313 s, so the assertion has ~60× headroom and will still catch a regression to the
   scan.
3. **The real angle short-circuits** the same way on
   `TestFiles/L Profile/STEP/P1-L L110X110X9(1)[11].step`.
4. **The cross-hole pipe still classifies** — `TestFiles/32x2TubeProfileFrame/naming/STEP` (or the
   existing fixture the current NoBore recovery test uses; find it and reuse it) must still produce a
   classified tube. This is the regression that matters most: **if this breaks, the phase is wrong.**
5. **Sigma unchanged:** relies on the existing `ContourSectionIntegrationTests`; re-run it and paste
   the line. Do not duplicate it.

**RED evidence required.** For case 1 the RED is a compile failure (the predicate does not exist).
For cases 2–3 it is a real timing failure — run the test **before** the fix and paste the actual
elapsed number, even though it takes ~5 minutes. That measurement is the phase's before/after evidence;
do not skip it or shorten the timeout to make it "pass quickly".

**Mutation requirement:** make the convexity predicate always return `true` (never concave) and show
that cases 2–3 fail. If they do not, the recogniser is not consulting the predicate and the phase has
not landed where it claims.

## Discipline

- Redirect long output to a file (`> out/opensection-*.log 2>&1`). **Never pipe through `grep`/`tail`**
  — two gate runs were lost that way in this project.
- Shell is git-bash; native tools take `C:/...` paths, not `/c/...`.
- Do not modify `TestFiles/`.
- Suites you must run and report: `TPNA_V2.Geometry.ImportTests` (baseline **76**, measure it yourself)
  and `TPNA_V2.Geometry.IntegrationTests` **filtered to `ContourSectionIntegrationTests`** — do NOT run
  the whole integration suite (slow, and it carries a known pre-existing failure,
  `IsolatedWorkerRealTests.ProseJunkStepIsHandledInsideTheChildProcessOnly`, which is out of scope and
  must not be "fixed").
- Build must be 0 errors. Report the warning count; do not fix warnings in files you do not own.
- **Do NOT commit.** The controller reviews and commits.

## First action, before any product edit

Write `.hermes/plans/briefs/open-verdict-subplan.md` with: the predicate you chose and why, the epsilon
and its source, the exact `NoBore` branch changes with before/after code, the RED test names with
literal expectations, the measured baseline for both suites, the cumulative totals, and the rollback
point. Report that path. Do not edit `src/` or `tests/` before it exists.

Then report: sub-plan path, files touched, RED evidence (the real `Failed!` lines and the measured
elapsed numbers), the mutation result, GREEN suite lines, and the measured before/after wall clock for
both real parts.
