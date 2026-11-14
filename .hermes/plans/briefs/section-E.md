# Phase E brief — retire the dead paths, prove the full gate, document

**Read this brief in full, then write your own sub-plan before touching any product code.**

> Final phase. Its gate is not a filtered suite — it is the **complete** Geometry suite plus a
> byte-identical plan hash. Do not declare done on a green subset.

## Repo facts (do not re-derive)

- Root: `C:/Users/Berke/Desktop/TPNA_V2`, branch `feat/occtsharp`, HEAD `2f30ce7`.
- Shell is **git-bash** (POSIX); native tools need `C:/...` paths.
- **Baselines at phase D's commit — controller-verified, re-measure each yourself before you start:**
  `Domain` **153**, `Import` **44**, `Cli` **52**, `Isolation` **68**, `Desktop` **37**,
  `Geometry.IntegrationTests` **115**, of which **114 pass**.

## KNOWN pre-existing failure — do NOT try to fix it

`IsolatedWorkerRealTests.ProseJunkStepIsHandledInsideTheChildProcessOnly` expects `WorkerCrashed` and
gets `LoadFailed`. The controller reproduced it with phase D's changes stashed, so it predates this
work and is out of scope. **Report it as the single expected failure; do not "fix" it and do not
weaken its assertion.** If any OTHER test fails, that is new and must be reported, not worked around.

## The stale-binary trap that cost the controller two cycles today

`dotnet test --no-build` will happily run a `Geometry.dll` from 13 minutes ago while you debug a fix
that IS working. Before any measurement that matters:

```bash
dotnet build tests/TPNA_V2.Geometry.IntegrationTests -c Release   # not just the worker
dotnet build src/TPNA_V2.Recognition.Worker -c Release            # worker carries its own copy
```

Check with `ls -la --time-style=+%H:%M:%S <dll>` that the timestamp is newer than your edit. Do not
report a number you did not confirm against a fresh DLL.

## Mandated first step

Write `.hermes/plans/briefs/section-E-subplan.md` with: exactly what you will delete vs demote, the
full-gate command and time budget, the hash checks, and the rollback point. **No `src/` edit before it
exists.** Report its path.

## Your job — four parts

### 1. Retire what the contour path made redundant — **the controller already checked this**

I grepped both candidates at `2f30ce7` before briefing you. **Neither is dead.** Do not delete them
on the assumption that they are; verify the specific reachability question below and record your
finding either way.

| Candidate | Call site | Reachable? |
|---|---|---|
| `PartRecognizer.MaxSectionFaces` + pre-screen (lines ~193–208) | fires when the face census AND the contour both refused | **Yes.** It is the fast refusal for a 257-face sigma before any axis/scan work. |
| `SolidMeasurement.HasMultipleMaterialIntervals` (called at ~line 266) | runs on the ray path for parts **under** 64 faces that both cheap readers refused | **Yes**, by construction — but is it reachable *for any real fixture*? |

**The one honest question to answer:** after the contour reader exists, is
`HasMultipleMaterialIntervals` reachable by any fixture? If a part survives the face screen (<64 faces),
is refused by the census, and is refused by the contour, does it then reach the probe?
- If **no fixture reaches it**, that is a finding — say which stage refuses each fixture first, and
  leave the code in place (it is a live safety net for unseen input; deleting it would turn a fast
  refusal into a multi-minute scan for a shape nobody has measured yet).
- If **some part reaches it**, report that part by name.

Prefer keeping a cheap, reachable refusal over deleting it. "Unreachable by the current fixtures" is
not "dead code" — these are guard rails for input we have not seen.

Also check these, which are more likely to be genuinely stale:

| Candidate | Question |
|---|---|
| `SectionSourceContour`'s `method=sectionCut` evidence token | is it still emitted and still useful, or did the census fix make the contour path rarely taken? |
| the `censusReason` quoted into contour evidence ("the face census refused this part") | still accurate now that the census is fixed and refuses less often? |
| `ContourSectionReader.Approximate` / `SamplesPerCurve` constants | used, or dead after wiring? |

### 2. Prove the full gate — the actual deliverable

```bash
dotnet build tests/TPNA_V2.Geometry.IntegrationTests -c Release
dotnet build src/TPNA_V2.Recognition.Worker -c Release
dotnet test tests/TPNA_V2.Geometry.IntegrationTests -c Release --no-build --nologo > out/gate-final.log 2>&1
```

**Redirect to a file — never pipe through `grep`/`tail`.** Piping buffers until exit and hides all
progress; the controller lost two 45+ minute runs to that this session.

Expected now: **115 total, 114 passed, 1 failed** (the known junk-STEP test). Report the exact
`Passed! - Failed: ... - Total: ...` line and the wall clock. Measured at phase D: **56 s**. Time
budget: a few minutes. If it is > 15 minutes, that is a finding — name the slow test and its duration
rather than declaring the phase green.

### 3. Prove the plan is byte-identical

```bash
rm -rf out/e-sq && dotnet run --project src/TPNA_V2.Cli -c Release -- nest \
  --parts "TestFiles/40x40x4SquareTubeWorkbenchChasisParts/naming/STEP" \
  --cutting-list "TestFiles/40x40x4SquareTubeWorkbenchChasisParts/naming/PartTable 40x40x4.csv" \
  --stock 6000 --gap 3 --kerf 0 --out out/e-sq
sha256sum out/e-sq/plan.json
```

Expected — **must match exactly**:
`6ee485e39b33d666cee8c263a883ae7045b1535e29b7cfd63cd6b1bdb21f26f2`

Also run the IGES square fixture end-to-end and report its plan/report **stocks, utilisation and
timing** — this is the user-visible proof that the refactor did what it was for:

```bash
dotnet run --project src/TPNA_V2.Cli -c Release -- nest \
  --parts "TestFiles/45x45x2SquareTubeFrame/naming/IGES" \
  --cutting-list "TestFiles/45x45x2SquareTubeFrame/naming/PartTable.csv" \
  --format IGES --stock 6000 --gap 3 --kerf 0 --out out/e-sq-iges
```

Report: stocks, unplaced, blocked, review, wall clock. Before this work that path spent 28–95 s per
station in `centre-offset` plus a 360-ray sweep.

### 4. Document

Append a dated entry to `HANDBOOK.md` **§11 Work log** (follow the existing entry format exactly) and
update `docs/occtsharp-migration-status.md`:
- what the contour path is and where it sits in the recogniser's order,
- the measured numbers (IGES before/after, full-gate duration, hash),
- what was retired and why,
- what remains unverified (be honest — e.g. coped/mitered stations were never section-probed).

## Constraints

- No tolerance-constant changes unless you delete the constant entirely as dead code.
- No `TestFiles/` edits, no `dotnet format`, never `git add -A`.
- Do not edit `SectionContour.cs`, `ContourSectionReader.cs` or `PartRecognizer.cs` logic beyond the
  deletions in part 1. If you find a behaviour defect, **report it** — do not fix it in this phase; a
  behaviour fix here would ride in under a "cleanup" label and invalidate the hash gate.
- If the full gate fails, **stop and report**: the failing test name, its message, and whether it also
  fails at phase D's commit (check with `git stash` + rerun, then restore). Do not "fix" a test to make
  the gate green.

## Commit contract

```
HANDBOOK.md
docs/occtsharp-migration-status.md
<any deleted files, if part 1 proved them dead>
```
Message: `docs: section-contour refactor verified end-to-end (phase E)`

If part 1 deleted code, make that a **separate** commit:
`refactor(geometry): retire the ray paths the contour reader made unreachable (phase E)`

## Final report format

```
SUB-PLAN: .hermes/plans/briefs/section-E-subplan.md
COMMITS: <sha subject> (one or two)
RETIRED: <what you deleted + the grep proving it dead, or "nothing — all paths still reachable">
GATE:    Passed! - Failed: X, Passed: Y, Total: Z, Duration: <d>   wall clock=<m:ss>
SQ HASH: <actual sha256>  expected 6ee485e3...  MATCH=<bool>
IGES JOB: stocks=<n> unplaced=<n> blocked=<n> review=<n> wall=<s>
SLOWEST: <test name + duration, so a future regression is measurable>
DOCS: <files updated>
UNVERIFIED: <or "none">
```
