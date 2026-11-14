# Brief — Gap 4: export of a square job never finishes

Repo: `C:/Users/Berke/Desktop/TPNA_V2` · branch `feat/occtsharp` · HEAD `53b41a9`
Shell: git-bash on Windows. Native tools take `C:/...` paths, not `/c/...`.
Read this brief in full before doing anything.

## MANDATORY FIRST STEP — your own plan

Before you edit ANY file under `src/` or `tests/`, write
`.hermes/plans/briefs/gap-4-subplan.md` with: the exact types/members you will add or change with
`file:line`, the RED test names in write order, expected **cumulative** suite totals, the rollback
point, and the probe you will run to prove the angle matches the ray path. Report the path.
Do not edit product code before that file exists.

## What is broken (controller-measured, not remembered)

A published `--smoke` run on the 40×40×4 SQ fixture nested in ~2 s
(`stocks=4 unplaced=0 blocked=0 review=0`) and then **never finished exporting**:

```
[phase] scan progress rays=60/360 fine=0 elapsed=81085ms
[phase] scan progress rays=120/360 fine=0 elapsed=158271ms
[phase] scan progress rays=180/360 fine=0 elapsed=250248ms
worker exited abnormally (exit code 143) before writing a response
```

Killed at 300 s. Reproduced from the repo build with `tpna export --plan …`, so it is **not** a stale
publish artifact.

### Root cause (verified)

`src/TPNA_V2.Geometry/Export/PartExporter.cs`:

- line 295: `SectionObservation? parametric = ParametricRoundSection(shape, station);`
- lines 329-334: that helper returns `null` unless
  `string.Equals(p.Family, "RoundPipe", StringComparison.Ordinal)`
- line 312 (the `else`): `SolidMeasurement.ScanSection(shape, origin, axis, station)` — the full
  360-ray sweep — for every square and rectangular definition.

The 1.9 s PIPE export measured earlier passed **only** because a round pipe took the parametric
branch. Square/rect pay the sweep per definition.

### Why the round-only guard exists (read this before you "fix" it)

The comment at `PartExporter.cs:290-294` says square/rect keep the scan because there the profile
**angle** orients the section in the stock frame, and the parametric reader was thought not to supply
it. That reasoning is out of date: `ParametricSection` now carries
`OuterWidthsMm` / `InnerWidthsMm`, the **360-sample analytic support-width profile in the same
`SectionBasis` the scan uses** (`src/TPNA_V2.Geometry/Recognition/ParametricSection.cs:36-53`).

`ClassifySection` derives the angle from exactly that profile
(`src/TPNA_V2.Geometry/Recognition/SolidMeasurement.cs:301-341`):

```csharp
int i1 = Array.IndexOf(wOut, minW);
...
profileAngle = i1 * 2 * Math.PI / Rays * 180 / Math.PI;
if (profileAngle > 90) profileAngle -= 180;
```

where `wOut[i] = scan.OuterWidths[i] + scan.OuterWidths[(i + Rays/2) % Rays]`.

So the angle **is** derivable from the parametric profile by the identical rule — no rays needed.

## What to build

1. Extend the parametric export section so square and rectangular tubes are accepted, not just
   `RoundPipe`.
2. Derive `ProfileAngleDeg` from `ParametricSection.OuterWidthsMm` using **the same rule**
   `ClassifySection` uses (min-width sample index → degrees → normalise to (-90, 90]). Factor that
   rule into one shared function and have **both** paths call it, so the two conventions cannot drift.
   If `OuterWidthsMm` is empty or shorter than 360 samples, do **not** invent an angle and do not fall
   back to the ray scan inside the helper — see "Failure behaviour" below.
3. Keep round pipes exactly as they are (`ProfileAngleDeg: 0`, rotation-invariant).

**The angle must match the ray path to a tight tolerance**, because it rigidly orients the part in the
stock frame: a wrong angle rotates the exported solid, which is a silent, expensive defect. Assert
agreement, do not assume it.

## Failure behaviour — this decides whether the fix is safe

The existing helper catches everything and returns `null`, which then falls into the ray sweep. If you
widen the helper and it still returns `null` for a shape you did not expect, **you have not fixed the
job — you have moved the 300 s hang to a different fixture.** So:

- Returning `null` must remain possible only when the part genuinely is not a prismatic tube the
  parametric reader understands.
- Add an explicit, counted failure path: when the parametric read succeeds but the profile is
  unusable, fail that **placement** with a named reason (`"parametric section has no usable support
  profile"`) instead of silently paying a multi-minute sweep. A named failure is a bug report; a
  timeout is not.
- Do **not** delete the ray path — it is the fallback for parts the parametric reader cannot describe.
  But it must not be reachable for a shape that already has a valid parametric section.

## RED first — TDD, no exceptions

Write the failing tests first and paste the real `Failed!` line(s).

1. **The defect itself.** Export the 40×40×4 SQ fixture and assert it completes inside a hard
   time budget. A wall-clock assertion is flaky in CI, so the load-bearing assertion is the
   **behavioural** one: no part takes the ray-scan path. Assert
   `ProfileAngleDeg` is produced by the parametric branch (e.g. a counter/diagnostic on the helper,
   or assert the emitted `SectionObservation` has the parametric family) and that the export returns
   `written == stocks` for all 4 stocks. Record the wall clock in the report as a measurement, not as
   the gate.
2. **Angle agreement.** For a square fixture, the parametric `ProfileAngleDeg` equals the angle
   `ClassifySection` computes from a real scan of the same solid, within 0.01°. Prove it with a probe
   that runs both paths on the same shape. Paste both numbers.
3. **The extracted rule is one function**, and a hand-built profile (e.g. 360 samples whose minimum is
   at a known index) yields the expected angle — including a negative one for an index past 180, to
   pin the `- 180` normalisation.
4. **Rect with unequal axes**: 60×40 must still give D1/D2 with the thin direction correct, so the
   part does not export rotated 90°.

If a test cannot fail when you break the implementation, it is not a test — say so and rebuild it.

## VERIFY — you MUST run these and paste output

```
dotnet build TPNA_V2.sln -c Release                  # 0 errors
dotnet test tests/TPNA_V2.Domain.Tests -c Release --nologo
dotnet test tests/TPNA_V2.Geometry.ImportTests -c Release --nologo
dotnet test tests/TPNA_V2.Cli.Tests -c Release --nologo
```

Then the real gate — the thing that is broken today:

```
cd C:/Users/Berke/Desktop/TPNA_V2
rm -rf out/gap4
dotnet run --project src/TPNA_V2.Cli -c Release -- nest \
  --parts "TestFiles/40x40x4SquareTubeWorkbenchChasisParts/naming/STEP" \
  --cutting-list "TestFiles/40x40x4SquareTubeWorkbenchChasisParts/naming/PartTable 40x40x4.csv" \
  --stock 6000 --gap 3 --kerf 0 --out out/gap4 > out/gap4-nest.log 2>&1
dotnet run --project src/TPNA_V2.Cli -c Release --no-build -- export \
  --plan out/gap4/plan.json --out out/gap4 > out/gap4-export.log 2>&1
```

Paste the export's summary line and its wall clock. Before the fix this command does not terminate
in 300 s; after it, report the real number.

Also re-prove the round path did not regress:

```
dotnet run --project src/TPNA_V2.Cli -c Release --no-build -- nest \
  --parts "TestFiles/32x2TubeProfileFrame/naming/STEP" \
  --cutting-list "TestFiles/32x2TubeProfileFrame/naming/PartTable.csv" \
  --stock 6000 --gap 3 --kerf 0 --out out/gap4-pipe
```
then export it. The PIPE stock must still produce **5 solids** and the exported STEP must re-import
clean.

## Hard constraints

- **Do NOT run `tests/TPNA_V2.Geometry.IntegrationTests`** — the controller owns the full gate.
  You may read its files to see what it asserts.
- **Do NOT modify `TestFiles/`.** Scratch files go under `out/` or `%TEMP%`.
- **Never pipe a long command through `grep`/`tail`** — redirect to a file and read the file.
  A pipeline buffers until exit and hides progress; that already cost this project two 45-minute runs.
- Do not run `dotnet format` or any workspace-wide formatter; format your own hunks by hand.
- Do not change any **tolerance**, the nesting kernel, or `SolidMeasurement`'s measurement maths.
  You may extract the angle rule and share it, but its numeric behaviour must be unchanged for the
  scan path — prove that with test 2.
- Do not weaken or delete an existing assertion. The one known pre-existing failure
  (`IsolatedWorkerRealTests.ProseJunkStepIsHandledInsideTheChildProcessOnly`) is out of scope.
- `TPNA_V2.Domain` stays pure — no OCCT types.
- Do not commit. The controller commits after review.

## Suite totals at HEAD (controller-run; report your own measured numbers, do not force-match mine)

Domain **153**, Geometry.Import **50**, Cli **52**, Recognition.Isolation **68**, Desktop **37**,
Geometry.Integration **115 total (114 pass + 1 known pre-existing failure)**.

## Final report format

1. Sub-plan path.
2. Changes per file with `file:line`.
3. RED evidence: the exact `Failed!` line(s).
4. The angle-agreement probe output (both numbers, and the delta).
5. GREEN evidence: exact `Passed!`/`Failed!` lines for every suite.
6. The export summary line and wall clock **before and after**.
7. The PIPE re-proof result (5 solids? common volume?).
8. Deviations from this brief and why.
9. Anything you could not verify — say so plainly rather than implying it was tested.
