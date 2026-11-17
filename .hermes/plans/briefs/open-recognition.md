# Brief — Phase 2: recognise open profiles (C channel and equal-leg angle)

**Parent plan:** `.hermes/plans/2026-11-14_233311-open-section-nesting.md` §4 Phase 2.
Read that section and §8 (locked decisions D1–D5) before anything else.

## What has to change conceptually, and why this phase fights recent code

Phase 1 built the identity. Two short-circuits then landed that make an open profile **refuse in about a
second** (`aec743a`) and a solid bar refuse in 54 ms (`606c509`). Phase 2 **reverses part of that
behaviour on purpose**: `ContourRefusal.OpenSection` must stop being terminal for the two profiles we
intend to support, and become a *measurement* instead.

**Do not delete the fast refusal.** It stays exactly as it is for every open section we cannot yet
represent — the refusal path is what keeps an unsupported profile from being silently fabricated. Phase 2
wins by **measuring first**: try to classify the loop as a supported open profile; only if that fails does
the existing `Verdict` path run. A wrong answer here is a wrong part on the saw, so refuse by default.

## The real fixtures, measured by the controller (do not re-derive, but DO confirm)

`Raw` in the table is the label; the literal paths are below it. All four were read through
`ContourSectionReader.TryRead` at mid-span:

| fixture | loops | points | bbox (w × h) | convex | reflex verts |
|---|---|---|---|---|---|
| `U profile - 80x8/STEP/P1-C channel 80 X 8 x 860.step` | 1 | 260 | **80.000 × 45.000** | false | 128 |
| `U profile - 80x8/STEP/P2-C channel 80 X 8 x 890.step` | 1 | 260 | **80.000 × 45.000** | false | 128 |
| `L Profile/STEP/P1-L L110X110X9(1)[11].step` | 1 | 195 | **110.000 × 110.000** | false | 64 |
| `I Profile/STEP/P1-Hea HE100A(1)[1].step` | 1 | 264 | 96.000 × 100.000 | false | 256 |

Fully qualified: `C:/Users/Berke/Desktop/TPNA_V2/TestFiles/<above>`.

The CSV says the channel is **`80x8`** and the angle is **`110x110x9`**. Both numbers are corroborated by
the geometry (80 outer, 45 outer → 80 − 45 = 35 = 8 + 27; angle legs 110, thickness 9). Your classifier
must land on those CSVs as a check.

## TWO traps that decide the design — both measured, both will bite a naive classifier

**1. The channel's bounding box is ambiguous by size alone.** `80 × 45`. A C80×8 channel is
80 outer / 45 outer / 8 thick / 35 clear — so **`w − h = 35` and `h − w = −35` are equally consistent**.
Neither the bbox nor a ratio tells you which side is the web. The outline alone cannot settle it; you must
use the loop's own shape (which side has the two web/flange joins, i.e. the flange toes and the two inner
fillet arcs), not its dimensions.

**2. The equal-leg angle is 4-fold symmetric in its outline.** `110 × 110`, legs equal by construction, so
**two of its rotations are geometrically identical sections**. Phase 1 already recorded the consequence:
`rot90(L110x110x9) == mirror(L110x110x9)` (verified by the controller). So:
- the classifier must not depend on a handedness the geometry cannot define;
- do **not** invent an orientation rule here (D2 stands: a mirrored-only match is a different part);
- a rotated copy may legitimately classify as the same part — say so in your sub-plan and pin it.

**Corroborating detail you will need:** the reflex vertices in both fixtures are **partly fillet arcs**,
not sharp corners. Phase 1 measured the reflex depth of those arcs at **2.152E-03 mm (channel)** and
**3.716E-03 mm (angle)** and set `SectionContourMath.ConvexityDepthToleranceMm = 1e-4` accordingly.
Reuse `SectionContourMath.IsConvex` and that tolerance — do not introduce a second epsilon.

## What to measure, and the honest limit on size

An open profile has no bore, so there is no wall pair. Report what the outline actually gives:

- **overall width and height** (bbox of the loop) — exact, measured;
- **leg thickness** — one number for the angle (9), and for the channel the *material* thickness (8) plus
  the clear inner width (35). Derive these from the loop geometry; state the exact derivation in your
  sub-plan, and say what you would report if the loop were a shape where it cannot be derived;
- **family name** — an explicit vocabulary constant, in the same style as
  `ContourSectionReader.FamilyRound/Square/Rect`. Do **not** reuse `RectangularTube`, and do not emit a
  bare `"OPEN"`.

**`ParametricSection` needs a way to carry this**, and that is a decision you must make and justify:
its `D1Mm/D2Mm/Wall1Mm/Wall2Mm` are tube semantics (a bore implies two walls), and grading an open
profile must not fabricate a wall. Options include an added family plus a nullable wall, or a separate
observation type the caller dispatches on. **Whatever you choose must not loosen the closed-tube
invariants** — a closed tube must be byte-identical after this phase, which is a hard gate below.

**Watch the `UnsupportedProfileReason` gate.** It is built on "every ray crosses exactly 2 transitions"
(`PartRecognizer.cs:829-844`) and it currently refuses everything open *after* the expensive scan. An open
profile that now classifies must not then be rejected by that gate — check the path your measurement
takes, and if you route around the gate, say exactly where and why a tube can never take that route.

## Hard gates (the controller will re-run all of these)

1. **Closed tubes unchanged.** The controller's baseline at `606c509`, measured just before this
   dispatch — **match these exactly**:

   ```
   nest --parts TestFiles/40x40x4SquareTubeWorkbenchChasisParts/naming/STEP
        --cutting-list .../PartTable 40x40x4.csv --stock 6000 --gap 3 --kerf 0 --common-cuts true
   -> exit 0, 4373 ms
   -> totals.stocks=4  placements=19  unplaced=0  blocked=0  definitionsNotReady=0
      commonCuts=5  remnants=1  remnantMm=4474  barsByLength=[6000 x4]
   -> plan.json sha256 f342c1a058d10e70... (first 16)
   ```

   `warnings` will legitimately differ if you add evidence lines; **every number above must not move**.
   Run it yourself and paste the comparison.
2. **Sigma still refused** by the face-count screen with its message unchanged
   (`ContourSectionIntegrationTests` pins it, 5/5 today).
3. **Solid bar still refused in ~54 ms** (`606c509`) — do not regress it into the scan.
4. **A cross-hole pipe still classifies** as a round pipe (ordering at `PartRecognizer.cs:648-660`).
5. **Unsupported open shapes still refuse fast** — a channel with a hole, or any open section you do not
   support, must keep the current terminal refusal, not fall into the 360-ray scan.

## Tests — RED first

New file, e.g. `tests/TPNA_V2.Geometry.ImportTests/OpenProfileRecognitionTests.cs`:

1. **The real C80×8 channel classifies** as an open channel with `width=80.000`, `height=45.000`,
   `thickness=8.000`, clear inner `35.000` (assert to 0.01 mm). Print measured values in the message.
2. **The real L110×110×9 angle classifies** with legs `110.000`, thickness `9.000`.
3. **The channel's web side is determined by shape, not by dimension** — assert the classifier reports the
   same web side for both channel fixtures (860 and 890 — same profile, different length) and that a
   *transposed* outline (swap U/V, i.e. the 45 × 80 pose) classifies as the same profile rather than
   being mistaken for a different one. This is the trap in §1 above; pin whichever behaviour you choose.
4. **The angle's rotation is the same part** — a 90° rotated L outline classifies as `L110x110x9`, not as
   a new shape (trap §2).
5. **A solid bar is still refused**, fast, with its `606c509` reason.
6. **Sigma still refused** `MultiInterval` / face-count (may reuse the existing test — do not duplicate).
7. **A tube is untouched**: one closed-tube classification asserted with literal numbers.
8. **Determinism**: the same fixture classified twice yields identical values.

**RED evidence required.** Cases 1–2 are new behaviour: run them before the implementation and paste the
real `Failed!` line (they will fail because open sections currently return a refusal, which is exactly the
behaviour you are replacing). Case 3–4's RED is a compile failure if you introduce a new member, or a real
assertion failure if not — say which.

**Mutation:** make the new classifier always return "not an open profile" and show cases 1–2 fail
(proves the wiring). Then make it accept **any** concave single loop and show that some case fails — an
unsupported open shape must still refuse (`aec743a`'s rule); if nothing fails, you have no guard against
classifying a channel-with-a-hole as a plain channel.

## Scope and ownership

- `src/TPNA_V2.Geometry/Recognition/ContourSectionReader.cs` — the classify branch for one concave loop.
- `src/TPNA_V2.Geometry/Recognition/ParametricSection.cs` — ONLY if you must extend it; justify it.
- `src/TPNA_V2.Geometry/PartRecognizer.cs` — the `OpenSection` path, so a *supported* profile measures
  instead of refusing.
- `tests/TPNA_V2.Geometry.ImportTests/` — new tests.

**Do not touch** `src/TPNA_V2.Domain/` (Phase 3 owns it — the domain cannot hold an open section yet and
that is deliberate; if you think you need a Domain change, stop and report it instead of making it),
`TestFiles/`, or `ContourSectionIntegrationTests`.

## Discipline

- Redirect long output to a file (`> out/p2-*.log 2>&1`). **Never pipe through `grep`/`tail`** — two gate
  runs were lost that way in this project.
- Shell is git-bash; native tools take `C:/...` paths.
- xunit console output (`ITestOutputHelper`) is truncated in this repo — write probe output to a file
  under `out/` and read the file.
- Baselines to measure yourself: `TPNA_V2.Geometry.ImportTests` (**95**) and the filtered
  `ContourSectionIntegrationTests` (5/5). Do **not** run the whole IntegrationTests suite; it carries a
  known pre-existing failure (`IsolatedWorkerRealTests.ProseJunkStepIsHandledInsideTheChildProcessOnly`)
  that is out of scope and must not be "fixed".
- Build must be 0 errors. Report the warning count; leave warnings in files you do not own.
- **Do NOT commit.** The controller reviews and commits.

## First action, before any product edit

Write `.hermes/plans/briefs/open-recognition-subplan.md` with: your exact classification rule (how you
tell a channel from an angle from an unsupported concave shape, and how you settle the web side without a
dimension); how you carry the measurement through `ParametricSection` without loosening tube invariants;
the `UnsupportedProfileReason` routing; the RED test names with literal expectations; both suites'
measured baselines; and the rollback point. Report that path. Do not edit `src/` or `tests/` before it
exists.

Then report: sub-plan path, files touched, RED evidence with real `Failed!` lines, both mutation results,
GREEN suite lines, the closed-tube regression evidence (SQ job numbers vs `606c509`), and the measured
wall clock for each fixture.
