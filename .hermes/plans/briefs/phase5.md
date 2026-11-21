# Brief — Phase 5 + the open-profile grouping fix

**Repo** `C:/Users/Berke/Desktop/TPNA_V2`, branch `feat/occtsharp`, HEAD `da0c36c`.
**You own this phase end to end.** Write `.hermes/plans/briefs/phase5-subplan.md` BEFORE you edit
`src/` or `tests/`, then execute it.

**Two scopes, both required.** Part A is the grouping defect (the important one). Part B is report
polish. Do A first: it changes what the report shows.

---

# PART A — a 180° rotated channel IS the same part (USER DECISION, LOCKED)

The user has ruled, verbatim: **"180 degree rotation of a channel is the same part as it is. Its not
different."** Treat that as settled. Do not re-open it, and do not add a review path for it.

## A1. The measured situation

Each real fixture currently splits into **two groups carrying the same label**. Measured by the
controller, `out/rotprobe2.txt` + `out/v4-rot2-U.log` + `out/v4-rot2-L.log`:

```
U channel  P1 vs P2   raw Hausdorff direct = 16.378592   under rot180 = 0.000000
U channel  P1 vs P3   raw Hausdorff direct =  0.000000   under rot180 = 16.378592
L angle    P1 vs P2   raw Hausdorff direct = 54.594335   under rot180 = 0.000000
```

**The rot180 residual on the RAW measured loops is exactly 0.000000 mm on both fixtures.** The parts
are bit-identical geometry; the split is entirely an artifact of the comparator.

## A2. Why the comparator misses it — two independent causes

`Domain/OpenContourIdentity.cs`, `OpenContourEquivalence`:

1. **`PhaseWindowSamples = 2`** (`:438`). `OutlineDeviation` only tries shifts `-2..+2` (`:471`). The
   180° rotation needs a shift of **216** (U) / **176** (L) samples — nowhere near the window.
2. **The measure is pointwise Chebyshev on equal-arc samples** (`:478`), which is only meaningful when
   the two loops are already in phase. After the correct integer shift the residual measures
   **0.239 mm (U) / 0.377 mm (L)** — above the 0.1 mm rule — and fractional refinement only reaches
   **0.174 mm**. That residual is **resampling, not geometry** (proven by the 0.000000 raw Hausdorff
   above). Widening `CoincidenceToleranceMm` to "fix" it would be a lie about the parts.

## A3. The fix: correspondence-free comparison, full-circle, plus 180°

Replace the pointwise-`k`-window measure with a **symmetric set-to-set Hausdorff distance** over the
whole outline, taking the minimum of the identity and the 180°-rotated comparison:

- Compute, for two outlines, `max(maxᵢ minⱼ cheb(aᵢ,bⱼ), maxⱼ minᵢ cheb(aᵢ,bⱼ))` — both directions, so
  it is a genuine distance and not a one-sided cover.
- Compare `b` directly and `b` rotated 180° (`(x,y) → (−x,−y)`, already centroid-centred by
  `TryBuild`, so this is exactly a 180° rotation about the section centroid), taking the smaller.
- **Keep `CoincidenceToleranceMm = 0.1`.** Do NOT widen it. The measurement above says it is already
  the right number.
- Cost note: outlines are 360 points. A naive O(n²) is 129 600 comparisons per pair per pose — do a
  **sweep/sorted-axis or grid early-exit** so a real job with dozens of parts stays fast. State the
  measured per-pair cost in your report; the whole job currently nests in ~1.6 s and must not regress
  noticeably.

## A4. The negative control that MUST keep refusing

Correspondence-free measures are weaker than pointwise ones, so the channel-vs-bounding-rectangle
control is mandatory. The controller measured it with the planned measure:

```
Hausdorff(channel, its bounding rectangle) = 31.065102 mm   (tolerance 0.1)  => REFUSED
```

- Keep `tests/TPNA_V2.Domain.Tests/OpenContourIdentityTests.cs`'s existing bounding-rectangle and
  mirrored-UNP cases green — they are the reason this type exists (a channel and its rectangle have
  **identical** support-width profiles, difference 0.000 mm).
- **Add an explicit Hausdorff negative control** so the new measure is pinned directly, not only via
  the classifier.

## A5. Honest limits — state these in your report, do not paper over them

- A set-to-set measure is invariant under phase, which is what makes rot180 work. It is **also**
  invariant to point correspondence, so say plainly in the code comment what it can and cannot
  distinguish. It cannot tell "same shape, points in a different order" from "same shape, points in
  the same order" — that is the intended trade.
- The measure must not become a hull comparison. If you implement it as a convex hull, a channel and a
  solid bar of the same outline would merge. Compare the **sampled outline points**, not a hull.
- Do not touch `ContourEquivalence` (the CLOSED tube comparator). Different rule, different data,
  out of scope.

## A6. Gate

Both real fixtures must nest into **ONE group each** (`stocks` may still be >1; count the JOBS):

```
U channel  -> expect jobs = 1   (measured before the fix: 2)
L angle    -> expect jobs = 1   (measured before the fix: 2)
```

`review` must stay 0, and the closed-tube SQ `plan.json` must stay **byte-identical**
(sha256 `f342c1a058d10e70…`).

---

# PART B — report polish

The report is already honest and shape-agnostic. Verified by the controller on real output:
`out/v4-U/report.md` names the family (`Channel 80x45x7.789w5.5`), and a mixed job
(`out/p3c/mixed-out/report.md`) already prints three separate jobs —
`RectangularTube 40x40x4`, `Channel 80x45x7.789w5.5`, `Angle 110x110x9` — each with real measured cut
angles (`61.928°/28.072°`, `45°/45°`, `30°/30°`). So this is **verify and tidy, not build**.

The one real defect, measured: the cut-schedule cells **repeat `(normal-vs-axis)` on every row and wrap
the table** — the token appears **13 times** in one report, while §3's header already states the
convention once.

- Remove the repeated `(normal-vs-axis)` suffix from the cells; keep the header sentence that defines
  it. Both `ReportWriter` (markdown) and `HtmlReportWriter` if both carry it.
- Assert on the rendered report text: the schedule contains the degrees values and does **not**
  repeat the convention token per row.
- Confirm `report.md`, `report.html` and `plan.json` still agree on the job list and cut angles after
  Part A (one group per fixture).

---

# Rules — non-negotiable

- **Domain stays pure.** No CAD/OCCT types, no `ProjectReference`. `OpenContourEquivalence` is Domain.
- **A bounding box is NEVER a nesting input.** The outline points are a measurement; a bbox is not.
  Compare the sampled outline, never a hull or a span.
- **Do not widen a tolerance to make a test pass.** If something needs >0.1 mm to merge, that is a
  finding to report, not a number to change.
- **`TestFiles/` is read-only.** Scratch to `out/`.
- **Rebuild the recognition worker** before measuring — it carries its own `Geometry.dll`.
- **Redirect long test output** to a file; never pipe through `grep`/`tail`.
- **Mutation-check, both directions**, including the WIRING: (a) make the new rot180 branch
  unreachable → the one-group test must go red; (b) widen the measure so it always matches → the
  bounding-rectangle negative control must go red.
- Stage explicit paths; **do not commit** — the controller reviews and commits.
- Known pre-existing red, out of scope, do not fix or weaken:
  `IsolatedWorkerRealTests.ProseJunkStepIsHandledInsideTheChildProcessOnly`.

# Report back

1. Sub-plan path, and every place this brief was wrong, with the measurement.
2. RED line, then GREEN.
3. Each mutation (both directions) and which test caught it.
4. Job counts for U and L (before → after), the SQ sha256, and the measured per-pair comparison cost.
5. Anything unverified — mark it **UNVERIFIED**.
