# Sub-plan — SOLID BAR terminates on its measured verdict

Parent brief: `.hermes/plans/briefs/solid-bar.md`. Branch `feat/occtsharp`, rollback point
`a2131e0` (`docs(brief): solid-bar short-circuit, with the trap I hit probing it`).

## 0. Baselines I measured myself (before any edit)

| suite | command | result |
|---|---|---|
| `TPNA_V2.Geometry.ImportTests` | `dotnet test tests/TPNA_V2.Geometry.ImportTests -c Release --filter "FullyQualifiedName!~ZCtrlSolidBarProbe"` | **89 passed, 0 failed** (`out/solidbar-baseline-import.log`) |
| `ContourSectionIntegrationTests` (filtered only) | `--filter "FullyQualifiedName~ContourSectionIntegrationTests"` | **5 passed, 0 failed** (`out/solidbar-baseline-contour-integration.log`) |

The `!~ZCtrlSolidBarProbe` filter excludes an **untracked controller probe** sitting in the
suite (`tests/TPNA_V2.Geometry.ImportTests/ZCtrlSolidBarProbe.cs`, `git status` shows it as
`??`). It is not mine and I do not modify or delete it; without the filter the count is 90.

## 1. The measurement that decides the design (`out/solidbar-triple-probe.log`)

I did not take the ordering on trust. Probe `scratch/gap5/TripleStationProbe.cs`
(`Gap5Probe.exe triple`) cuts every synthetic shape at the **three stations PartRecognizer
actually cuts, in the order it cuts them** (50 % first, then the recovery's 40 %/60 %), through
the real `ContourSectionReader.TryRead` + `TryClassify`, and reports the refusal TOKEN:

```
=== bar32-solid ===
  mid  50 %: read=True loops=1 refusal=NoBore       15ms
  low  40 %: read=True loops=1 refusal=NoBore        4ms
  high 60 %: read=True loops=1 refusal=NoBore        4ms
  recovery: FAILS (low.Section or high.Section is null) -> control reaches the fall-through

=== pipe32-hole12 (D32x2, D12 cross-hole at mid-span) ===
  mid  50 %: read=True loops=1 refusal=OpenSection  13ms
  low  40 %: read=True loops=2 refusal=None         15ms  ACCEPTED RoundPipe 31.9735x31.9735 wall 1.9983
  high 60 %: read=True loops=2 refusal=None         11ms  ACCEPTED RoundPipe 31.9735x31.9735 wall 1.9983
  recovery: low.Section is not null AND high.Section is not null -> deviation=0.0000 mm (gate 0.10 mm)

=== channel-100x50 ===   mid/low/high all OpenSection -> recovery FAILS
=== pipe32x2 ===         mid/low/high all ACCEPTED (classified at the mid-span cut)
=== twobore-80x40 ===    mid/low/high all MultiInterval -> recovery FAILS
=== hexagon-45-3 ===     mid/low/high all NotRectangular -> verdict at the existing rectangle screen
```

So the controller's ordering hypothesis **holds, and now has numbers**: the cross-hole pipe is
classified by the recovery (`low.Section is not null && high.Section is not null`, deviation
0.0000 mm) and `return ContourAttempt.Classified` at `PartRecognizer.cs:660` fires **before**
the line I am changing. Two independent facts protect it, both measured:

1. **Ordering** — it never reaches the fall-through (probe line 2 above).
2. **Token** — even if the recovery failed, its mid-span token is `OpenSection` (concave,
   1 loop) and its re-cut stations yield *sections*, not refusals, so the triple
   `(NoBore, NoBore, NoBore)` is unreachable for it. `NoBore` is issued by
   `ContourSectionReader.TryClassify` only in the `loopCount == 1 && convex` branch
   (`ContourSectionReader.cs:434-438`); a 2-loop section can never produce it.

Not repeated from the first draft: **no transition counts anywhere in this rule.** The rule
reads refusal tokens only, which are origin-independent (they are a property of the loop
topology at a station, not of where the scan origin sat).

## 2. The branch condition

Two existing facts already carry the convexity test, so the rule needs no new geometry and no
new tolerance: `ContourRefusal.NoBore` **means** "one loop, no bore, outline CONVEX"
(`ContourSectionReader.cs:390-438`), and `ContourRefusal.OpenSection` means the same but
CONCAVE. So:

> After the 40 %/60 % recovery has failed to produce a section **and** after the existing
> open-section corroboration has failed to fire, if the mid-span token and **both** re-cut
> tokens are `NoBore`, the part has one convex boreless outline at every station tested.
> Nothing downstream can represent that shape; the 360-ray scan only re-derives it (54.3 s
> measured). Return `ContourAttempt.Verdict`.

**Why it cannot fire on a cross-hole pipe:** `NoBore` requires `Loops == 1` *and* convexity;
the cross-hole pipe's 40 %/60 % stations produce **2 loops and classify**, so `low`/`high`
carry `Refusal == None`, and its mid-span station carries `OpenSection`. Any one
non-`NoBore` token vetoes. And it is classified at `:660` before this branch regardless.

**Why three stations, not one:** a bar with a notch that ends before mid-span reads
`(NoBore, OpenSection, NoBore)`. That part is *not* a solid bar — it has a machined feature —
and it must keep the existing slow path rather than be refused on a single station's word.
This is the exact case mutation (b) is designed to break.

**Why not "refuse on `[1]=360` transitions":** origin-dependent (the controller's measured
trap: `[0]=360` at the model origin vs `[1]=360` at the section centre), and a ray that
grazes a cope/miter can read a single transition without the part being a bar.

## 3. The reason text (and why it beats today's)

Today a bar reads:

> `section is not a closed single-interval tube/pipe: 0/360 rays fit the support-width model
> (scan[mid]: transitions [1]=360 fineRescans=360); multi-material-interval, open or
> slot/cavity sections (e.g. sigma/T-slot profiles) are not supported — review required, no
> verified profile is issued`

Three things are wrong for a bar: it says **slot/cavity/sigma** (the part is a bar), it reports
a **ray count** (the rays never measured anything useful), and it implies a *topology* defect in
a part whose section is perfectly simple.

New text (emitted through the existing `ContourAttempt.Verdict` path, so it becomes
`Observation.FailureReason` verbatim and is repeated in evidence as
`sectionSource=contour verdict reason=…`):

> `contour: solid bar — the section has one closed outline and no bore at 40 %, 50 % and 60 %
> of the length, so there is no inner wall to measure. A solid section is not a tube or an open
> profile: only hollow sections (round pipe, square/rectangular tube) have a profile this tool
> can nest, so no verified profile is issued`

Why it is better for the operator: it names the part (**solid bar**), states the measurement
that proves it (*no bore at three stations*, so it is not one bad cut), says **why** it cannot
be used (no inner wall → no tube profile), and keeps the project's established closing clause
`no verified profile is issued` (same as `NotRectangular`, `OpenSection`, sigma). It does not
claim the part is unsupported for a reason the machinist cannot see.

Nothing pins the recogniser-level bar text today: `Gap5ShapeTests.Solid_bar_is_refused_by_the_cut…`
asserts at the **cut** stage only (`ContourSectionReader`'s own `NoBore` wording, unchanged);
there is no solid-bar STEP fixture on disk. Verified by `rg` over `tests/`.

## 4. Branch changes, before / after

`src/TPNA_V2.Geometry/PartRecognizer.cs`, inside
`if (mid.Refusal is NoBore or OpenSection)` (`:634`), after the open-section corroboration
(`:684-694`) and before the closing brace at `:695`.

**BEFORE**

```csharp
            if (mid.Refusal == ContourSectionReader.ContourRefusal.OpenSection
                && low.Refusal == ContourSectionReader.ContourRefusal.OpenSection
                && high.Refusal == ContourSectionReader.ContourRefusal.OpenSection)
            {
                evidence.Add(
                    "stations=40%/50%/60% concaveOpenSection=True (one loop with no bore at every " +
                    "station tested, and that single outline is concave at every one: an open " +
                    "profile, not a solid bar)");
                reason = mid.Reason;
                return ContourAttempt.Verdict;
            }
        }

        // Multi-interval (the topology screen owns sigma's product message), a mid-span cut that
        // cannot measure, and every other refusal keep the established fall-through.
        reason = mid.Reason;
        return ContourAttempt.FallThrough;
```

**AFTER** (added block; nothing above it changes)

```csharp
            if (mid.Refusal == ContourSectionReader.ContourRefusal.OpenSection
                && low.Refusal == ContourSectionReader.ContourRefusal.OpenSection
                && high.Refusal == ContourSectionReader.ContourRefusal.OpenSection)
            {
                ... unchanged ...
            }

            // ---- SOLID-BAR VERDICT ------------------------------------------------------
            // The recovery found no bore, so the part is boreless at every station cut. When all
            // three stations are NoBore — one loop, CONVEX, no bore — nothing downstream can
            // represent the part and the 360-ray width model only re-derives this refusal:
            // measured 54 303 ms on a D32 solid bar, with a message about slot/cavity profiles
            // that describes a sigma, not a bar. <see cref="SolidBarVerdict"/> is the whole rule.
            if (SolidBarVerdict(mid.Refusal, low.Refusal, high.Refusal))
            {
                evidence.Add(
                    "stations=40%/50%/60% solidBar=True (one loop with no bore at every station " +
                    "tested, and that single outline is CONVEX at every one: a solid section, not " +
                    "an open profile)");

                // mid.Reason describes ONE cut ("1 loop and no bore: … a solid bar is not a
                // tube"). A machinist needs the part's verdict and the measured basis for it, so
                // the reason is composed here instead of quoting the station.
                reason =
                    "contour: solid bar — the section has one closed outline and no bore at " +
                    "40 %, 50 % and 60 % of the length, so there is no inner wall to measure. " +
                    "A solid section is not a tube or an open profile: only hollow sections " +
                    "(round pipe, square/rectangular tube) have a profile this tool can nest, " +
                    "so no verified profile is issued";
                return ContourAttempt.Verdict;
            }
        }

        ... unchanged tail ...
```

plus one new internal predicate in the same file (internal so `ImportTests`
(`InternalsVisibleTo`) can pin its truth table with literals):

```csharp
    /// <summary>
    /// The SOLID-BAR corroboration rule: a boreless CONVEX outline at mid-span AND at both
    /// re-cut stations. Small on purpose — it is the decision the whole short-circuit rests on,
    /// so the truth table is pinned directly rather than only through a 200 mm synthetic solid.
    ///
    /// <para><b>Why the tokens carry the convexity test.</b> <see cref="ContourSectionReader"/>
    /// issues <c>NoBore</c> only for one loop whose outline is CONVEX, and <c>OpenSection</c>
    /// for the same loop when it is CONCAVE, so requiring <c>NoBore</c> three times is exactly
    /// "one convex boreless section at every station tested" — no new geometry, no new
    /// tolerance.</para>
    ///
    /// <para><b>Why all three stations.</b> One station is not a verdict: a bar notched before
    /// mid-span reads (NoBore, OpenSection, NoBore) — it has a machined feature and must keep
    /// the established path. And a cross-hole pipe never reads NoBore at all: its mid-span loop
    /// is CONCAVE (OpenSection, measured 128 points / 62 reflex vertices) and its re-cuts
    /// restore the bore (2 loops, classified).</para>
    /// </summary>
    internal static bool SolidBarVerdict(
        ContourSectionReader.ContourRefusal mid,
        ContourSectionReader.ContourRefusal low,
        ContourSectionReader.ContourRefusal high) =>
        mid == ContourSectionReader.ContourRefusal.NoBore
        && low == ContourSectionReader.ContourRefusal.NoBore
        && high == ContourSectionReader.ContourRefusal.NoBore;
```

Reachability check (asked for explicitly): the branch is reached only when
`mid.Classified == false` (`:581`), `mid.Read == true` (`:619`), the token is `NoBore` or
`OpenSection` (`:634`), **and** the recovery at `:648-667` did not return `Classified`. The
probe's `recovery: FAILS` line proves a real solid bar satisfies all of it; the bar's measured
`54 303 ms` post-branch cost proves control does reach the fall-through today.

## 5. RED tests and their literal expectations

New file `tests/TPNA_V2.Geometry.ImportTests/SolidBarVerdictTests.cs`.

1. **`Solid_bar_terminates_on_its_measured_verdict`** — `PartRecognizer.ObserveBatch` on
   `Gap5Solids.SolidBar()` written to a temp STEP.
   - `Assert.True(elapsed < TimeSpan.FromSeconds(5))` **first**, message carrying the measured
     seconds and the 54.3 s baseline. **RED = a timing failure before the fix.**
   - `Assert.Equal(RecognitionStatus.MeasurementFailed, status)`, `Assert.Null(section)`.
   - reason `Contains "solid bar"`, `Contains "no bore at 40 %, 50 % and 60 %"`,
     `Contains "no verified profile is issued"`, `DoesNotContain "slot/cavity"`.
   - evidence: contains `sectionSource=contour` + `verdict`; `DoesNotContain "scan progress"`,
     `"scan[mid]"`, `"scanOrigin="` (no ray was cast — same proof shape as aec743a's tests).
2. **`Cross_hole_pipe_is_still_classified_as_a_tube`** — the regression, at recogniser level:
   `Observed`, `RoundPipe`, OD `31.973 ± 0.05`, wall `1.998 ± 0.02`, length `300.0 ± 0.01`,
   and evidence contains `the mid-span cut found no bore` (proves it got there *through the
   recovery*). The same shape is already pinned end-to-end by
   `OpenSectionVerdictTests.Cross_hole_pipe_still_recovers_its_bore_from_the_40_and_60_percent_cuts`
   and `Gap5ShapeTests.Tube_with_a_cross_hole_is_measured_as_a_round_pipe`; this adds the
   recogniser-level assertion the brief asks for and nothing more.
3. **`Cross_hole_pipe_cannot_produce_the_solid_bar_token_triple`** — the sentence the brief
   says to prove rather than trust, with numbers: cut the same solid at 50 %, 40 %, 60 % and
   assert the tokens are literally `(OpenSection, None, None)` and that the two re-cut stations
   each classify a `RoundPipe` `31.9735 × 31.9735` wall `1.9983`. Therefore
   `SolidBarVerdict(...)` is false for this part **even if the recovery failed**.
4. **`Solid_bar_verdict_needs_three_stations_not_one`** — the close call, pinned on the helper
   with literal expectations. Full table over `{NoBore, OpenSection, None, MultiInterval}` at
   the three stations (64 combinations, generated) with **exactly one** `true`:
   `(NoBore, NoBore, NoBore)`. Named cases asserted individually:
   `(NoBore, OpenSection, NoBore)` → `false` (a bar notched before mid-span),
   `(NoBore, NoBore, OpenSection)` → `false`, `(NoBore, None, NoBore)` → `false` (a re-cut that
   read nothing is a doubt, not a verdict), `(OpenSection, OpenSection, OpenSection)` → `false`
   (that triple belongs to aec743a's rule, not this one).
5. **`Notched_bar_is_not_refused_as_a_solid_bar_at_the_cut_stage`** — the same close call on a
   REAL synthetic solid, cheap because it stops at the cut: new `Gap5Solids.NotchedBar()`
   (D32 solid bar 200 mm, a 10 mm rectangular bite 0–90 mm) cut at 40 %/50 %/60 % must read
   `(OpenSection, NoBore, NoBore)` — the exact mixed triple rule 4 rejects. Pins that the
   premise of rule 4 is achievable geometry, not a hypothetical enum.

Closed tubes: no new slow test — covered by `ContourSectionIntegrationTests.Step_path_still_reports_the_face_census`
and `Pipe32*` fixtures. Sigma: `ContourSectionIntegrationTests` pins its face-count message and
path; I do not touch either the message or `MaxSectionFaces`.

## 6. Mutations I will run (both directions)

- **(a) Unreachable fast path** — make `SolidBarVerdict` return `false`. Expected: test 1 fails
  on **timing** (re-measured ~54 s), the rest green. Proves the branch is wired, not dead code.
- **(b) Blunderbuss** — make the rule fire on the mid-span token alone
  (`mid == NoBore`). Expected: test 4 fails on `(NoBore, OpenSection, NoBore)` and on
  `(NoBore, None, NoBore)`. Test 2 stays **green**, and that is the honest result: the
  cross-hole pipe is protected by the *ordering* (classified at `:660`), which test 3 pins
  separately with its token triple. I will report both facts as measured rather than claim the
  cross-hole test goes red.

## 7. Rollback

`git checkout -- src/TPNA_V2.Geometry/PartRecognizer.cs tests/TPNA_V2.Geometry.ImportTests/`
returns to `a2131e0`'s content; the new test file and the new sub-plan are new files, so
deleting `SolidBarVerdictTests.cs` (plus the `Gap5Solids.NotchedBar` block) is the whole
rollback. No commit is made by me — the controller reviews and commits.

## 8. Discipline

Long output to `out/solidbar-*.log`, never piped. `TestFiles/` untouched. No whole
`Geometry.IntegrationTests` run. Build must be 0 errors; warning count reported. The
pre-existing failure `IsolatedWorkerRealTests.ProseJunkStepIsHandledInsideTheChildProcessOnly`
is out of scope and untouched.

---

## 9. RESULTS (measured, after implementation)

### Wall clock for the solid bar, one recogniser call

| | wall clock | reason a machinist reads |
|---|---|---|
| **before** | **67 741 ms** (`out/solidbar-before-clock.log`), 58 831 ms in the xunit run | "…0/360 rays fit the support-width model (scan[mid]: transitions [1]=360 fineRescans=360); multi-material-interval, open or slot/cavity sections (e.g. sigma/T-slot profiles)…" |
| **after** | **58 ms**, then 21 ms and 22 ms on repeat (`out/solidbar-after-clock.log`) | "contour: solid bar — the section has one closed outline and no bore at 40 %, 50 % and 60 % of the length, so there is no inner wall to measure. A solid section is not a tube or an open profile: only hollow sections (round pipe, square/rectangular tube) have a profile this tool can nest, so no verified profile is issued" |

~1 170x on the first call, ~3 000x on repeat. The 6-test file now totals **539 ms**.

### RED (before the branch was wired)

```
  Failed TPNA_V2.Geometry.ImportTests.SolidBarVerdictTests.Solid_bar_terminates_on_its_measured_verdict [58 s]
  Error Message:
   the solid bar took 58.8 s (58831 ms); the contour reader settles this part in ~15 ms and the
   360-ray fallback measured 54 303 ms to reach the same refusal
Failed!  - Failed:     1, Passed:     0, Skipped:     0, Total:     1, Duration: 58 s
```

The assertion was **not** shortened to make it pass; 5 s stands and the fix met it at 0.5 s
total for all six tests.

### Mutation (a) — fast path unreachable (`SolidBarVerdict` returns `false`)

`out/solidbar-mutation-a.log`:

```
  Failed …Solid_bar_terminates_on_its_measured_verdict [FAIL]
  Error Message: the solid bar took 52.5 s (52484 ms); …
  Failed …A_plain_solid_bar_reads_a_convex_boreless_outline_at_all_three_stations [FAIL]
  Failed …Solid_bar_verdict_needs_a_convex_boreless_outline_at_all_three_stations [FAIL]
Failed!  - Failed:     3, Passed:     3, Total:     6, Duration: 53 s
```

The end-to-end test fails **on timing at 52.5 s**, i.e. the branch is genuinely wired and the
green suite is not dead code behind it.

### Mutation (b) — fire on the mid-span token alone (`mid == NoBore`)

`out/solidbar-mutation-b.log`:

```
  Failed …A_keyway_that_ends_before_mid_span_reads_the_mixed_triple_and_is_not_refused_as_a_bar [111 ms]
  Error Message: the keyway bar is (NoBore, OpenSection, NoBore): one station is not a verdict
  Failed …Solid_bar_verdict_needs_a_convex_boreless_outline_at_all_three_stations [FAIL]
  Error Message: Collection: [Tuple (NoBore, NoBore, NoBore), Tuple (NoBore, NoBore, OpenSection), …]
Failed!  - Failed:     2, Passed:     4, Total:     6, Duration: 544 ms
```

`Cross_hole_pipe_is_still_classified_as_a_tube` stayed **green**, which is the honest result and
not a weakness: the cross-hole pipe is protected by the **ordering** (it is classified at `:660`
and never reaches this branch), and that protection is pinned separately and numerically by
`Cross_hole_pipe_cannot_produce_the_solid_bar_token_triple` — measured
`(OpenSection, None, None)` with 31.9735 / 1.9983 mm sections at both re-cuts agreeing to
0.0000 mm. Mutation (b) cannot reach the pipe at all, which is exactly what the ordering claims.

### GREEN

```
Passed!  - Failed: 0, Passed: 95, Skipped: 0, Total: 95, Duration: 34 s   TPNA_V2.Geometry.ImportTests
Passed!  - Failed: 0, Passed:  5, Skipped: 0, Total:  5, Duration:  4 s   ContourSectionIntegrationTests
```

Import 89 → 95 (+6 new); sigma's face-count message and path untouched (5/5). Build: **0 errors,
0 warnings** in the changed projects (the whole-solution build's 3 warnings are pre-existing, in
`FailClosedTests.cs`, `ProtocolTests.cs`, `PreviewViewModelTests.cs` — none mine).

### Files

- modified `src/TPNA_V2.Geometry/PartRecognizer.cs` (+79/−3): the `SolidBarVerdict` predicate,
  the branch, the evidence line, the operator reason, and one stale comment corrected in the
  block above (it claimed a bar "falls through unchanged").
- modified `tests/TPNA_V2.Geometry.ImportTests/Gap5Solids.cs` (+29): `KeywayBar()`.
- new `tests/TPNA_V2.Geometry.ImportTests/SolidBarVerdictTests.cs` (6 tests).
- new `.hermes/plans/briefs/solid-bar-subplan.md` (this file).
- scratch probes only (not in the solution): `scratch/gap5/TripleStationProbe.cs`,
  `BarClockProbe.cs`, and two dispatcher lines in `scratch/gap5/Program.cs`.

