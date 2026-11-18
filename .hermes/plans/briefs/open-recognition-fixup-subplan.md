# Sub-plan — Phase 2 fix-up: the seven failures are not in the tree

**Author:** fix-up subagent. **Rollback point:** `8500cc4` (HEAD) — the inherited work is
*uncommitted*, so `git stash` / `git checkout -- src tests` returns the tree to HEAD and the
inherited diff is preserved verbatim at `out/p2-rescue/tracked.patch` (verified byte-identical to
`git diff` on entry, `diff -q` exit 0). Nothing in this sub-plan requires deleting a file.

---

## 0. The headline, which changes the whole brief

**The tree is green. 105/105 `Geometry.ImportTests` pass, and all 10 `OpenProfileRecognitionTests`
pass.** I ran this twice (`out/p2f-red-import.log`, `out/p2f-open-only.log`) against a cold build
(`out/p2f-build.log`, 0 errors, 4 pre-existing warnings).

The brief's 98/7 state reproduces **exactly** — same 7 test names, same message strings — but only
on a **deliberately mutated** build. The chain is on disk:

| evidence | what it is |
|---|---|
| `scratch/p2-open-probe/mutate_b.py` | applies `full = 3; fullAp = true; fullAm = false; fullBp = true; fullBm = true;` — i.e. **bypasses the topology predicate entirely** — and forces `mouths = 1`, bypassing the mouth screen |
| `out/p2/mutation-b.log` (23:29) | mutation B: 6 failed / 4 passed |
| `out/p2/import-restored.log` (23:30) | **98 failed 7** — the brief's exact state, produced *after* the restore, so the restore was incomplete |
| `out/rec-imp.log` (today 19:23) | 98/7 again, same text |

Two independent tells that the brief's evidence cannot come from shipped code:

1. The T-profile message it quotes is `measured OpenSectionMeasurement { ... Evidence =
   sideOccupancy[desc 1.0000 1.0000 1.0000 0.7500] flange+=30 flange-=30 ... }` — `flange+=30`
   on an 80×50 T is the *mutation's* fabricated 30, not any measurement.
2. The brief says the I-beam's refusal begins `contour: the outline reads as a channel b…`. On the
   live tree the I-beam is refused by the two-mouth screen: `2 reflex run(s) … not a channel or
   angle`. My independent probe measures **2 reflex runs, 256 reflex vertices** on HE100A — exactly
   what the test comment claims. Diagnosis D is already satisfied in code.

So: **no code fix is required to turn the suite green.** What remains genuinely wrong in the tree is
one latent classifier hole (diagnosis B) that no current test can see, plus three gates to re-measure.
I fix B — it is a real defect and the brief is right about it — and I correct nothing else in `src/`.

---

## A. "The angle is classified as a CHANNEL, then refused" — **NOT REPRODUCIBLE (already fixed)**

Measured on the live tree (`out/p2f-probe.txt`, `out/p2f-measure.txt`):

```
L110x110x9  points=195 runs=1 (longestRun=64, reflexVerts=64)
  probe-own frame 110.0000 x 110.0000 occ[long+=1.0000 long-=0.0341 short+=0.0341 short-=1.0000]
  ACCEPTED Angle H=110.0000 W=110.0000 web=NaN flange=9.0000 taper=0.0000 clear=101.0000
```

The angle's occupancies are `[1.0000, 0.0341, 1.0000, 0.0341]` — **two long sides full and two
short sides bare**, i.e. the two full sides are *opposite*, not adjacent. The channel arm at `:931`
requires `full == 3`, which is 3, not 2, so it cannot claim the angle. The failing message the brief
quotes (`web=9, flanges=9/9`) is mutation B's substituted `fullAp/fullAm/fullBp/fullBm`, which forces
`full = 3` on a 2-full-side shape: only then can the channel arm see the angle.

The dispatch question the brief poses is real but already answered correctly in the code: the channel
arm is tested *before* the angle arm (`:931` then `:976`), and that ordering is safe **because the
predicates are disjoint** — a channel needs three full sides, an angle two adjacent ones. Dispatch
order therefore needs no change; the predicates already cannot overlap. Verified in every rigid pose
(`out/p2f-probe.txt` §2): the synthetic angle classifies as `Angle` in all 9 poses, the synthetic
channel is refused in all 9 (see B).

**Verdict: no change.** Reporting the diagnosis as wrong with the numbers above.

## B. "The T-profile is accepted as a channel" — **CONFIRMED as a latent hole; the T itself is safe**

The T is **not** accepted on the live tree; it is refused by the one-mouth screen (`2 reflex runs`,
`out/p2f-measure.txt`). The brief's T occupancy `bottom=1.00, top=0.75, left=1.00, right=1.00` is the
mutation's synthetic `flange+=30`, and my independent probe measures the real T as
`occ[long+=0.7500 long-=1.0000 short+=1.0000 short-=1.0000]` — the 0.7500 is genuine and is exactly
the value the brief describes.

**But the brief's reasoning is right and the hole is real**, and I found a shape that proves it
(`out/p2f-mouth.txt`):

```
V-notch: 3 full sides, mouth 0.25   runs=1 (1 reflex vertex)
  frame 80.000x50.000 occ[long+=0.2500 long-=1.0000 short+=1.0000 short-=1.0000]
  LIVE as-written channel? True     + BARE required? False
  LIVE ACCEPTED Channel H=80.000 W=50.000 web=37.500 flange=40.000 clear=60.000 clearMid=0.000
```

A V-notch is a **10 mm slot punched into one flange face** — three full sides, one reflex run, and a
mouth that is **25 % covered** by material, so it is a *slot*, not an open mouth. It classifies as a
Channel today. Its own numbers give it away: `clearMid=0.000` (the legs touch — there is no mouth at
all) and `clear=60.000` on an 80 mm section.

So the brief is right that the rule must require the mouth to be BARE, and right that "not full" is
too weak. This is a **real classifier bug with a working reproducer**, currently invisible only
because the T/Z/keyed/I-beam are all caught one screen earlier by reflex-run count — a case of the
shape being refused by luck rather than by the rule it is supposed to violate, which is exactly the
"refused for the wrong reason" the brief asks me to check for.

**Exact rule change.** In the channel arm at `ContourSectionReader.cs:931`, replace

```csharp
if (full == 3 && (fullAp ^ fullAm) && fullBp && fullBm)
```

with

```csharp
// A channel has three full sides and ONE BARE MOUTH. "Not full" is not enough: a 10 mm slot
// punched into a flange face covers a quarter of that side (measured 0.2500 on a V-notch),
// which is a notch in a face, not an open mouth between two legs.
if (full == 3 && (fullAp ^ fullAm) && (bareAp || bareAm) && fullBp && fullBm)
```

The mouth is already named by `(fullAp ^ fullAm)`: exactly one long side is full, so the other long
side is the mouth. Requiring that side to be `<= OccupancyBareFraction` (0.10) adds the missing
clause and uses the constant that already exists and is already documented as "must be BARE for it to
count as an open mouth". No new epsilon, no new constant, no dimension consulted.

The refusal text the arm emits on failure must also stop claiming a rule it does not enforce — the
fall-through at `:1012` already says "one bare mouth", so after this change text and rule agree for
the first time.

**Effect on real fixtures: none.** `out/p2f-measure.txt` §3 evaluates both predicates on the real
loops: both channel fixtures give `as-written? True / +BARE? True`, the angle `False/False`, the
I-beam `False/False`. The real channel's mouth measures **0.0595**, 1.7× under the 0.10 gate, so the
new clause is satisfied with margin and no real measurement can move.

## C. "Two tests assert 76.354… on a field measuring ~0" — **CORRECTED-TEST, and the tests are already correct**

The brief reads the failure as an assertion on `ClearSpanMm`. It is on `ClearSpanAtMidDepthMm` — the
**`Actual` values 7.8E-14 and 1.4E-14 are the transposed channel's own measured value**, not a
missing one. On the live tree both tests pass and the field measures `64.4219` in every pose:

```
C80x8 P1  as delivered   -> clear=76.3548 clearMid=64.4219
C80x8 P1  TRANSPOSED     -> clear=76.3548 clearMid=64.4219   evidence mouth=short- (was short+)
C80x8 P1  ROT90          -> clear=76.3548 clearMid=64.4219
```

So there is **no transposition bug**: the classifier reports the identical profile under
`(u,v)->(v,u)`, and only the *sign* of the mouth side flips in the evidence, which is correct — a
transposed outline's mouth really is on the other side. The `Expected: 76.354…` in the brief belongs
to `C_both_channel_fixtures_…` line 207 and `C_a_TRANSPOSED_…` line 226, both of which are
`ClearSpanMm` on the live tree and both of which pass. The ~0 actual is mutation B's collapsed
`LargestBareGap` on a byte-identical frame.

**Verdict: corrected-test not needed — the assertion was never wrong, the mutated build was.**
I will not touch these two tests.

## D. "The I-beam's refusal text lacks `2 reflex`" — **NOT REPRODUCIBLE (already correct)**

Measured independently (`out/p2f-measure.txt`): HE100A has `runs=2 (longestRun=128, reflexVerts=256)`
— the test comment's "128 + 128 vertices" is exactly right. Live refusal
(`out/p2f-probe.txt`):

```
REFUSED: contour: 2 reflex run(s) in the outline: an open profile has exactly ONE mouth, so this is
         a 2-mouth silhouette (an I-beam or similar), not a channel or angle
```

Both `Contains("2 reflex")` and `Contains("not a channel or angle")` are satisfied, and the test
passes. The brief's question "is it refused by the channel arm rather than the two-mouth screen?" is
answered **no**: it is the two-mouth screen at `:891-900`, which runs *before* `TryMinAreaFrame` and
before any occupancy is computed. The two-mouth screen is doing its job. The `reads as a channel b…`
text in the brief is mutation B reordering the arms.

**Verdict: no change.**

## E. "`P1_L_angle_…` expects `MEASURED` absent" — **NOT REPRODUCIBLE (already superseded)**

`OpenSectionVerdictTests.cs:409-417` on the live tree **already asserts the new terminal outcome**:
`RecognitionStatus.MeasurementFailed`, `Section` null, and `Contains("MEASURED")` plus the measured
`110.000` / `9.000`. It passes. The brief's "expects the old refusal to contain `MEASURED`" inverts
the assertion — the file has `Assert.Contains("MEASURED", …)`, not `DoesNotContain`; the 98/7 log's
`Not found: "MEASURED"` is a *failure to find* it in the old text, i.e. the pre-Phase-2 refusal, which
is a stale-binary artefact.

The second half of E — "move fast-refusal coverage to an unsupported shape" — is **already satisfied**
and needs no move: `P1_C_channel_…` and `P1_L_angle_…` both keep the wall clock, the no-scan
assertion and the `sectionSource=contour` assertion, and
`OpenProfileRecognitionTests.C_a_real_I_beam_is_REFUSED_by_its_second_mouth_…` is the unsupported-open
-shape refusal, measured at **0.042 ms** (`out/p2f-probe.txt`), i.e. terminal, not a scan.
`C_unsupported_concave_silhouettes_are_REFUSED_rather_than_nestable` covers T/Z/keyed/holed at 83 ms.

**Verdict: no change.**

---

## The gate that matters: closed tubes did not move

Measured **before** any edit, on the inherited tree:

| number | baseline `606c509` | measured now | |
|---|---|---|---|
| exit | 0 | **0** | ✓ |
| totals.stocks | 4 | **4** | ✓ |
| placements | 19 | **19** (4+5+6+4) | ✓ |
| unplaced | 0 | **0** | ✓ |
| blocked | 0 | **0** | ✓ |
| definitionsNotReady | 0 | **0** | ✓ |
| commonCuts | 5 | **5** | ✓ |
| remnants | 1 | **1** | ✓ |
| remnantMm | 4474 | **4474** | ✓ |
| barsByLength | [6000 ×4] | **[6000 ×4]** | ✓ |
| plan.json sha256 | `f342c1a058d10e70…` | **`f342c1a058d10e70…`** | ✓ |

Warnings grew 3 → 5 (mirror risk ×2 and stock-frame; unrelated to this phase, and the brief allows
warnings to grow). **Nothing moved.** Because my only `src/` change is inside
`TryMeasureOpen`, which a closed tube never reaches (a tube classifies at mid-span and returns
`Classified` before the single-loop block; it also has two loops), I will re-run this gate after the
edit and expect it byte-identical again.

---

## What I changed, and the RED→GREEN evidence actually captured

1. **`src/…/ContourSectionReader.cs`** — one clause in the channel predicate:
   `&& (bareAp || bareAm)`. Nothing else in `src/`.
2. **`tests/…/OpenProfileRecognitionTests.cs`** — added
   `C_a_SLOTTED_shape_with_three_full_sides_is_REFUSED_by_the_BARE_mouth_clause`, and added the
   missing **call-site assertion** to `C_the_recogniser_reports_the_MEASURED_channel_…`.

### RED 1 — the new bare-mouth test, against the un-fixed rule

Reverted only `&& (bareAp || bareAm)`; `out/p2f-RED-mutation.log`:

```
Failed  C_a_SLOTTED_shape_with_three_full_sides_is_REFUSED_by_the_BARE_mouth_clause
  expected a refusal, measured OpenSectionMeasurement { Family = Channel, HeightMm = 80,
  WidthMm = 50, WebThicknessMm = 37.5, FlangeThicknessMm = 40, ClearSpanMm = 60,
  ClearSpanAtMidDepthMm = 0, Evidence = sideOccupancy[desc 1.0000 1.0000 1.0000 0.2500] … }
Total tests: 11   Passed: 10   Failed: 1
```

The `ClearSpanAtMidDepthMm = 0` is the proof this was a fabricated channel: no two legs to be clear of.
Restored → `out/p2f-GREEN-open.log`: **11/11 pass**.

### RED 2 — the call site, which the inherited suite did NOT cover

This is the most important thing I found. Mutating `PartRecognizer` (`openMeasured = false`,
`openWhy = "MUTATION…"`) — i.e. **deleting the call to the pure function** — left the inherited suite
**fully green**: `out/p2f-RED-callsite.log`, exit 0, all 24 open-section tests pass. The
`C_the_recogniser_…` test asserted only `Contains("open profile")` + `80.000/45.000/5.500`, and
`TryClassify`'s *own* open-section refusal composes exactly that text. The function was tested; the
call to it was dead — the precise defect this project already paid for.

Fix: assert on `openProfile=Channel … measuredFrom=outlineOnly` in `observation.Evidence`, a line
**only** the `PartRecognizer` call site emits. Same mutation re-run (`out/p2f-RED-callsite2.log`):

```
Failed  C_the_recogniser_reports_the_MEASURED_channel_and_never_runs_the_360_ray_scan
  Assert.Contains() Failure: Filter not matched in collection
  Collection: ["recovery=direct-solid", "stations=40%/50%/60% concaveOpenSurface=True (one …",
               "openProfile=none (the outline is concave at every …", "sectionSource=contour verdict …"]
Total tests: 24   Passed: 23   Failed: 1
```

Restored → all gates below green. **The wiring is now genuinely covered.**

### The gates, after the edit

| gate | result |
|---|---|
| build `--no-incremental` | **0 errors, 4 warnings** — all 4 pre-existing, in `ResponseValidator.cs`, `ProtocolTests.cs`, `FailClosedTests.cs`, `PreviewViewModelTests.cs` (files I do not own) |
| `Geometry.ImportTests` | **106 passed / 0 failed** (105 inherited + the new slot test) |
| `ContourSectionIntegrationTests` (sigma) | **5/5** — refusal unchanged |
| `SolidBarVerdictTests` | **6/6**; `Solid_bar_terminates_on_its_measured_verdict` = **35 ms** (~54 ms baseline) |
| cross-hole pipe | `Cross_hole_pipe_is_still_classified_as_a_tube` 143 ms, `Cross_hole_pipe_still_recovers_its_bore_from_the_40_and_60_percent_cuts` **passes** |
| **SQ closed-tube nest** | **every number identical, `plan.json` byte-identical** (`cmp` clean, sha256 `f342c1a058d10e70…` both before and after) |

The SQ table, measured twice (before my edit `out/p2f-sq`, after `out/p2f-sq-after`):

| number | baseline `606c509` | before | after |
|---|---|---|---|
| exit | 0 | 0 | **0** |
| totals.stocks | 4 | 4 | **4** |
| placements | 19 | 19 | **19** |
| unplaced | 0 | 0 | **0** |
| blocked | 0 | 0 | **0** |
| definitionsNotReady | 0 | 0 | **0** |
| commonCuts | 5 | 5 | **5** |
| remnants | 1 | 1 | **1** |
| remnantMm | 4474 | 4474 | **4474** |
| barsByLength | [6000 ×4] | [6000 ×4] | **[6000 ×4]** |
| plan.json sha256 | `f342c1a058d10e70…` | same | **same, byte-identical** |

### Final classified values (unchanged by the fix)

```
C80x8 P1/P2  Channel  80.000 x 45.000  web 5.500  flange 7.789 at mid-depth  taper 6.070 deg
                       clear mouth 76.355  clear between legs at mid-depth 64.422
                       occ[1.0000 1.0000 1.0000 0.0595]   (mouth 0.0595, 1.7x under the 0.10 gate)
L110x110x9   Angle   110.000 x 110.000  legs 9.000   taper 0.000   inner flat 101.000
                       web=NaN  clearMid=NaN           occ[1.0000 1.0000 0.0341 0.0341]
HE100A       REFUSED  2 reflex run(s) / 256 reflex vertices — the two-mouth screen
```


## Things in the inherited diff I judge wrong and was not asked to fix

Flagged, not touched (report only):

1. **`LargeBareGap` uses a `1E-6` on-line window while `SideOccupancy` uses
   `SideOnLineToleranceMm = 0.05`** (`:603-615` vs `:553`). Two different memberships for the same
   question ("is this vertex on that side"). On a drafted flange one of them will eventually pick a
   different vertex set; the doc comment even brags the window is "50 000x finer than the product's
   0.05 mm quantum", which is a statement about *precision*, not about *which vertices belong*. Not
   triggered by any current fixture.
2. **`BetweenLegsAtMidDepth` assumes exactly two intervals** and returns NaN otherwise
   (`:592-596`), but the channel arm requires it finite or refuses — so a channel whose mid-depth ray
   clips a toe returns "no measurable thickness" rather than "this ray is not the right station". Its
   sibling `AdjacentThickness` is robust (nearest interval). Inconsistent failure modes.
3. **`MeasureFlangeTaperDeg` is called but its result never gates the classification** — a shape with
   a nonzero draft is accepted with the taper merely reported. That is defensible (the C80x8 is
   exactly that case) but it means "drafted" is not a *supported* condition, only a *documented* one;
   the domain model in Phase 3 will need to decide.
4. **`CountReflexRuns` requires `Array.IndexOf(reflex, false) >= 0`** and returns 0 when every vertex
   is reflex (`:1044-1045`), so a fully-reflex ring reports "0 reflex runs … closed outline" — the
   opposite of what it is. Unreachable for real sections, but the message would be actively
   misleading.
5. **`PartRecognizer`'s `catch (Exception ex)` sets `openWhy` and then falls through to
   `mid.Reason`**, which is correct, but the `openProfile=none (…)` evidence line is added even when
   `mid.Contour is null` — claiming the outline "is concave at every station" in a case where no
   contour was available to judge. Cosmetic, but it is an evidence line a human will trust.
