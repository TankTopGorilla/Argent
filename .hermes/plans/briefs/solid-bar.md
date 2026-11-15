# Brief — a SOLID BAR also terminates on its measured verdict (second short-circuit)

**Measured by the controller at the recogniser level, not just the cut**
(`PartRecognizer.ObserveBatch` on `Gap5Solids.SolidBar()` written to a temp STEP):

```
WALL_MS: 54303            <- 54.3 s for ONE part
STATUS:  MeasurementFailed
REASON:  section is not a closed single-interval tube/pipe: 0/360 rays fit the support-width
         model (scan[mid]: transitions [1]=360 fineRescans=360); multi-material-interval, open or
         slot/cavity sections (e.g. sigma/T-slot profiles) are not supported
EVIDENCE: sectionSource=contour refused reason=contour: 1 loop and no bore: a tube needs an inner
          loop to measure a wall, and a solid bar is not a tube
          scan[mid]: transitions [1]=360 fineRescans=360
          scan[check]: transitions [1]=360 fineRescans=360
```

The contour reader already knows it is a solid bar in **milliseconds**. The 360-ray scan then spends
**54.3 s** producing the same refusal — and it pays 360 fine rescans to do it. Same disease as the open
sections (`aec743a`), one shape further on. The open-section rule cannot help: a solid bar's single loop
is **CONVEX**, so it deliberately vetoes that verdict.

## The measured fact that makes this safe — and the trap I hit probing it

**My first premise was wrong, and the brief must not repeat it.** A raw transition count is
**origin-dependent**. Measuring `Gap5Solids.SolidBar()` directly with `ScanSection(shape, (0,0,0), …)`
gives a different signature than the recogniser does, because the recogniser scans from the **section
centre / COM offset**, not the model origin. I measured:

```
SOLID_BAR @50% at model origin: [0]=360 fine=360
SOLID_BAR @40% at model origin: [0]=360 fine=360
SOLID_BAR @60% at model origin: [0]=360 fine=360
```
against the recogniser's own evidence for the same solid: `transitions [1]=360`.

So **do not write a rule against `TransitionCounts` read at an origin of your choosing.** Any
signature-based rule must be evaluated at the same `scanOrigin` the caller uses
(`PartRecognizer.cs:300`, `Shift(comLineMid, centreOffMid)`), or it will mean something different from
what the scan means. If that is awkward, prefer a rule that does not read raw transitions at all.

**The measurement that actually matters is the ordering already in the code.** Read
`PartRecognizer.cs:634-690` before designing anything: the 40 %/60 % re-cut runs **first**, and
`low.Section is not null && high.Section is not null` (plus `WidthDeviation` agreement) is what
classifies a cross-hole pipe as a tube. A solid bar can never satisfy that — its re-cut stations also
have no bore, so `low.Section`/`high.Section` stay null and control reaches the fall-through below.

Therefore the safe rule is narrow and local:

> After the recovery has failed to produce a section, if the mid-span refusal is `NoBore` (a **convex**
> single loop — the reader already distinguished it from `OpenSection`) **and** the two re-cut stations
> are also `NoBore`, then this part has one convex boreless section at every station tested. Nothing
> downstream can represent that shape, and the 360-ray scan re-derives it at 54.3 s. Return
> `ContourAttempt.Verdict`.

That needs **no transition counts, no new geometry, and no new tolerance.** The cross-hole pipe is
untouched because it was already classified by the recovery above and never reaches this line; if its
recovery ever fails, `low`/`high` refuse as `OpenSection` (concave), not `NoBore`, so it still will not
be refused as a bar. **Prove that last sentence in a test rather than trusting it.**

## What must NOT change

**Do not turn `TransitionCounts[i] == 1` alone into a refusal.** A ray grazing an end-cut, a cope, a
miter, or a bore that a laser feature breaks can also read a single transition on some rays; a rule that
fires on any `1` would refuse real parts. The rule must require the *whole ring* to be single-transition
at *both* stations, exactly as the measured evidence shows for the bar (`[1]=360` twice), and any mixed
count must keep falling through to the scan unchanged.

Also required: the **reason the machinist sees** must stay honest. The current message is the
ray-model one ("0/360 rays fit the support-width model … multi-material-interval, open or slot/cavity
sections"). For a solid bar that is a confusing thing to read — the part is not a slot profile, it is a
bar. Whether you keep that text or replace it with a solid-bar-specific one is **your decision to make
and justify**; if you change it, say what it becomes and why it is better for the operator. Note
nothing pins the recogniser-level text for a bar today (checked: no test asserts it, and there is no
solid-bar STEP fixture on disk — the shape is synthetic).

## Scope

- `src/TPNA_V2.Geometry/PartRecognizer.cs` — the `NoBore` branch after the 40 %/60 % recovery.
- `src/TPNA_V2.Geometry/Recognition/SectionContour.cs` **only if** you need to reuse
  `SectionContourMath.IsConvex` from the recogniser — do not change its signature or its tolerance.
- `tests/TPNA_V2.Geometry.ImportTests/` — new tests.

**Do not touch** `ContourSectionReader.cs` (the open-section rule from `aec743a` is settled and its
three-station corroboration must stay exactly as it is) and do not touch `ContourSectionIntegrationTests`
(sigma's face-count message and wall-clock ceiling are pinned).

## The three-way distinction that must survive — this is the whole phase

| shape | mid-span loop | 40 % / 60 % | must end as |
|---|---|---|---|
| **solid bar** | 1 loop, **convex**, `[1]=360` | `[1]=360` | refused **fast**, named |
| **cross-hole pipe** | 1 loop, **concave**, `[?]` | **2 loops** (bore back) | **classified as a tube** |
| **open profile** | 1 loop, concave | concave, `[?]` | refused fast (`aec743a`, already done) |
| closed tube | 2 loops | 2 loops | classified (unchanged) |
| sigma | multi-loop | — | face-count screen (unchanged) |

The cross-hole pipe is the trap and it is **measured**: CONCAVE at mid-span (128 points, 62 reflex
vertices) and it recovers 2 loops at 40 %/60 %. It is classified by the recovery **before** your branch
is reached, so it must keep being classified. Additionally its `OpenSection` refusal (concave) is a
different token from the bar's `NoBore` (convex), so even a failed recovery cannot make it look like a
bar. Assert that reasoning holds rather than assuming it.

## Tests — RED first, literal numbers

1. **`Solid_bar_terminates_on_its_measured_verdict`** — `PartRecognizer.ObserveBatch` on
   `Gap5Solids.SolidBar()` written to a temp STEP ends `MeasurementFailed`, the reason names a solid
   bar (pin whatever text you chose), **and completes in under 5 s** (measured today: 54.3 s, so ~10×
   headroom). Print the elapsed value in the assertion message.
2. **`Cross_hole_pipe_is_still_classified_as_a_tube`** — `Gap5Solids.SideHolePipe()` still ends
   `Observed` with a round-pipe section. This is the regression the phase must not cause; there is an
   existing test (`Gap5ShapeTests.Tube_with_a_cross_hole_is_measured_as_a_round_pipe`) — confirm it
   still passes and add an assertion only if it does not already cover the recogniser level.
3. **A closed tube is untouched** — reuse an existing fixture assertion rather than adding a new slow
   test; if you add one, keep it to the cut path.
4. **The close call that did not happen** — a synthetic single-loop **convex** boreless section must be
   refused as a solid bar, while a **concave** one at the same stations must stay `OpenSection`. Pin
   whatever helper or branch decides it, with literal expectations. This is the test that stops the two
   verdicts collapsing into one.

**RED evidence:** case 1's RED is a **timing failure** — run it before the fix and paste the real
`Failed … [54 s]` line.

**Mutation, both directions (they prove different things):**
- Make the new branch unreachable (never return `Verdict`) → case 1 must fail on **timing**. That
  proves the fast path is actually wired and not dead code behind a green suite.
- Make it fire on `NoBore` alone **without** checking the re-cut stations → case 2
  (cross-hole pipe) and/or case 4 must fail. That proves the rule is not a blunderbuss.

## Discipline

- Redirect long output to a file (`> out/solidbar-*.log 2>&1`). **Never pipe through `grep`/`tail`** —
  two gate runs were lost that way in this project.
- Shell is git-bash; native tools take `C:/...` paths.
- Do not modify `TestFiles/`.
- Report `TPNA_V2.Geometry.ImportTests` (**baseline 89** — measure it yourself) and the filtered
  `ContourSectionIntegrationTests` (5/5 today). Do **not** run the whole IntegrationTests suite; it
  carries a known pre-existing failure (`IsolatedWorkerRealTests.ProseJunkStepIsHandledInsideTheChildProcessOnly`)
  that is out of scope and must not be "fixed".
- Build must be 0 errors. Report the warning count; leave warnings in files you do not own.
- **Do NOT commit.** The controller reviews and commits.

## First action, before any product edit

Write `.hermes/plans/briefs/solid-bar-subplan.md` with: the exact branch condition you chose and why it
cannot fire on a cross-hole pipe; the reason text you will emit and why it is better for the operator
than today's; the `NoBore`-branch changes as before/after code; the RED test names with literal
expectations; both suites' measured baselines; and the rollback point. Report that path. Do not edit
`src/` or `tests/` before it exists.

Also state in the sub-plan how you confirmed the branch is reached at all — the ordering argument above
is mine, and you are the one who can check it against the tree.

Then report: sub-plan path, files touched, the transition measurements, RED evidence with real
`Failed!` lines and elapsed numbers, both mutation results, GREEN suite lines, and the measured
before/after wall clock for the solid bar.
