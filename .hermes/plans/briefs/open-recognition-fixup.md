# Brief — Phase 2 FIX-UP (the previous run died mid-phase; 7 tests are RED)

## What happened

The Phase 2 subagent's **owner process exited** before it recorded a result. Its work is on disk,
uncommitted, and **it builds cleanly but does not pass**: `ImportTests 98/105, 7 failed`.

The work is **worth keeping** — the design is sound and the child made a significant, verified correction
to my brief (see §2). This brief is to finish it, not rewrite it. A snapshot of the current state is
preserved at `out/p2-rescue/` (`tracked.patch`, `OpenSectionMeasurement.cs`,
`OpenProfileRecognitionTests.cs`) — read it before you start so you can see what already exists.

**Do not start over.** Do not delete `OpenSectionMeasurement.cs` or
`OpenProfileRecognitionTests.cs`. Fix what is red.

## 1. The state you inherit

Files in the working tree (uncommitted, from HEAD `f21922f`):

| file | state |
|---|---|
| `src/TPNA_V2.Geometry/Recognition/OpenSectionMeasurement.cs` (new, 60 L) | the measurement record |
| `src/TPNA_V2.Geometry/Recognition/ContourSectionReader.cs` (+675) | `FamilyChannel`/`FamilyAngle`, one-mouth screen, min-area frame, side occupancy, channel + angle branches |
| `src/TPNA_V2.Geometry/PartRecognizer.cs` (+94) | the OpenSection path now measures instead of refusing |
| `tests/.../OpenProfileRecognitionTests.cs` (new, 429 L) | 9+ cases, the two traps pinned |
| `tests/.../OpenSectionVerdictTests.cs` (+16/−?) | one assertion loosened to accept a measurement |

Build: **0 errors, 3 warnings** (pre-existing). `ImportTests`: **98 passed, 7 failed**.

## 2. The child's correction to the brief — ACCEPTED, verified by the controller

My brief said the real C80×8 channel is "8 thick / 35 clear". **That came from the CSV label and it is
wrong about the geometry.** The child measured the actual B-rep and said so. I re-verified this myself
with an independent probe on the real fixture:

```
dominant V: v=-22.500x4 v=22.500x2 v=-22.499x2 v=-22.496x2 v=-22.490x2 v=-22.483x2
dominant U: u=40.000x2 u=-40.000x2 u=38.177x1 u=-38.177x1 u=-38.084x1
faces=14 points=260
```

The V coordinates **ramp continuously** (`-22.499`, `-22.496`, `-22.490`, `-22.483` …) — the flange is
**drafted**, not flat — and U jumps `40.000 → 38.177` (a **toe chamfer**). So this fixture has a 5.5 mm
web and **no single flange thickness**. The child's approach (report the mid-depth value and state the
measured draft rather than dressing a fillet sweep up as thickness) is **correct**. Keep it.
`C_a_real_C80x8_channel_classifies_and_MEASURES_instead_of_refusing` **passes** — leave it alone.

## 3. Seven failures, diagnosed by the controller — fix these

**A. The angle is classified as a CHANNEL, then refused (1 failure).**
`C_a_real_L110x110x9_angle_classifies_with_its_measured_leg_thickness`,
`C_a_ROTATED_or_MIRRORED_angle_outline_is_the_SAME_profile` (and the transposed-channel cases share the
symptom). Evidence from the run:

```
expected a supported open profile, refused: contour: the outline reads as a channel but a member has
no measurable thickness (sideOccupancy[desc 1.0000 1.0000 0.0341 0.0341], web=9, flanges=9/9)
```

Occupancies `[1, 1, 0.0341, 0.0341]` are **the angle's** signature (two adjacent full sides, two bare) —
and the channel arm at `ContourSectionReader.cs:931` is claiming it. The angle arm exists at `:976` but
never runs. Fix the **dispatch order / channel predicate**, not the angle arm. Note `web=9 flanges=9/9`
means the channel arm already measured three legitimate leg thicknesses, which is a good hint about what
the frame looks like — do not throw that arithmetic away, it may be reusable.

**B. The T-profile is accepted as a channel (1 failure —
`C_unsupported_concave_silhouettes_are_REFUSED_rather_than_nestable`).** This is a real classifier bug,
not a bad test. Measured by the controller on the test's own vertices: the T has bbox 80 × 50 with side
occupancies `bottom=1.00, top=0.75, left=1.00, right=1.00`.

The channel rule is `full == 3 && exactly one LONG side full && both short sides full`, and the T
satisfies all of it. What the rule **misses**: a channel's mouth side is **BARE** (`<= 0.10`), while the
T's mouth side is `0.75` — material at both ends, which is a **notch/slot**, not an open mouth. Requiring
the mouth side to be `bare` (not merely "not full") is the fix. Check the same reasoning for the Z and
keyed-bar cases in that test; they are supposed to fail for related reasons and you should confirm each
one is refused for the *right* reason, not by luck.

**C. Two tests assert a value that is not a length (2 failures).**
`C_both_channel_fixtures_measure_the_same_profile_and_the_same_web_side` and
`C_a_TRANSPOSED_channel_outline_is_the_SAME_profile_not_a_different_one`:

```
Expected: 76.35484964913627
Actual:   7.815970093361102E-14
```

`76.354…` is the **clear mouth span**, but the assertion is on a field that measures ~0. Decide which
field the test meant and fix the test (the channel's clear span is already asserted in the headline
case at 76.354). If the field genuinely should be 76.354 for a transposed loop and is not, that is a
**classifier** bug — say which you concluded and why.

**D. The I-beam's refusal text does not contain `2 reflex` (1 failure).**
`C_a_real_I_beam_is_REFUSED_by_its_second_mouth_not_accepted_as_an_open_profile` expects `Contains("2 reflex")`
and `Contains("not a channel or angle")`; the actual text begins `contour: the outline reads as a channel b…`.
The I-beam **is** being refused, so this may be only the message. Do **not** just reword the test to match:
first establish **why** the HE100A is refused — if it is refused by the channel arm's
"no measurable thickness" rather than by the two-mouth screen, the two-mouth screen is not doing its job
and the message is a symptom. The test comment claims "measured: 128 + 128 vertices" for the two reflex
runs; verify that against the real fixture before trusting it.

**E. `P1_L_angle_terminates_on_the_contour_verdict_in_seconds` (in `OpenSectionVerdictTests`) expects the
old refusal text to contain `MEASURED`.** That test was written for `aec743a`'s behaviour, where an angle
was refused. Now the angle **classifies**, which is the point of Phase 2. This assertion is expected to
change: update it to assert the new terminal outcome (a measurement) rather than a refusal — and say so
explicitly in your report. This is the one place where a `aec743a` test is legitimately superseded.

At the end of it, `OpenSectionVerdictTests` must still contain a fast-refusal case for an **unsupported**
open shape, so the `aec743a` protection is not lost — it just moves from the angle to a shape we do not
support.

## 4. Gates that must not move (the controller re-runs all of these)

1. **Closed tubes byte-identical.** Baseline at `606c509`, measured by the controller:
   ```
   nest --parts TestFiles/40x40x4SquareTubeWorkbenchChasisParts/naming/STEP
        --cutting-list .../PartTable 40x40x4.csv --stock 6000 --gap 3 --kerf 0 --common-cuts true
   -> exit 0, 4373 ms
   -> totals.stocks=4  placements=19  unplaced=0  blocked=0  definitionsNotReady=0
      commonCuts=5  remnants=1  remnantMm=4474  barsByLength=[6000 x4]
   -> plan.json sha256 f342c1a058d10e70… (first 16)
   ```
   `warnings` may grow from new evidence; **no number may move.**
2. **Sigma still refused** by the face-count screen, message unchanged (`ContourSectionIntegrationTests`
   5/5).
3. **Solid bar still refused in ~54 ms** (`606c509`) — must not regress into the scan.
4. **Cross-hole pipe still classifies** as a round pipe.
5. **Unsupported open shapes still refuse fast** — the terminal refusal, not a 360-ray scan.

## 5. Discipline

- Redirect long output to a file (`> out/p2f-*.log 2>&1`). **Never pipe through `grep`/`tail`.**
- xunit console output is truncated in this repo — write probe output to a file under `out/`.
- Shell is git-bash; native tools take `C:/...` paths.
- Do not modify `TestFiles/`. Do **not** touch `src/TPNA_V2.Domain/` (Phase 3 owns it).
- Baselines: `Geometry.ImportTests` **95** (HEAD) / currently 105 total with 7 red. Run the filtered
  `ContourSectionIntegrationTests` (5/5). Do **not** run the whole IntegrationTests suite.
- Build 0 errors; report warnings, leave warnings in files you do not own.
- **Do NOT commit.**

## First action

Read `out/p2-rescue/tracked.patch` and the two rescued files, then write
`.hermes/plans/briefs/open-recognition-fixup-subplan.md` with: your diagnosis of each of the 7 failures
(one paragraph each, in the A–E order above), the exact rule change for the channel/angle dispatch and
for the T-profile's BARE-mouth requirement, the RED→GREEN evidence you will capture, and the rollback
point. Report that path. Do not edit `src/` or `tests/` before it exists.

Then report: sub-plan path, per-failure verdict (fixed-in-code vs corrected-test, one line each), the
suite lines, the SQ comparison, and **anything in the inherited 675-line diff you judge wrong but were
not asked to fix** — flag it rather than silently leaving it.
