# Phase E brief — retire the dead paths, prove the full gate, document

**Read this brief in full, then write your own sub-plan before touching any product code.**

> Final phase. Its gate is not a filtered suite — it is the **complete** Geometry suite plus a
> byte-identical plan hash. Do not declare done on a green subset.

## Repo facts (do not re-derive)

- Root: `C:/Users/Berke/Desktop/TPNA_V2`, branch `feat/occtsharp`. HEAD is whatever `git log -1` says.
- Shell is **git-bash** (POSIX); native tools need `C:/...` paths.
- Baselines at phase D's commit — **confirm each yourself before you start**:
  `ImportTests` 37, `Domain` 151, `Cli` 52, `Isolation` 68, `Desktop` 37,
  `Geometry.IntegrationTests` **110 + phase D's new cases**.

## Mandated first step

Write `.hermes/plans/briefs/section-E-subplan.md` with: exactly what you will delete vs demote, the
full-gate command and time budget, the hash checks, and the rollback point. **No `src/` edit before it
exists.** Report its path.

## Your job — four parts

### 1. Retire what the contour path made redundant (only what is provably dead)

Candidates, in order of confidence. For each, **grep for callers and tests first** and put the grep
output in your sub-plan before deleting anything:

| Candidate | Why it may be dead | Check |
|---|---|---|
| `PartRecognizer.MaxSectionFaces` + its pre-screen block | the contour classifier refuses multi-interval by loop count, which is the semantic verdict | does the face-count screen still fire for any supported part? If it now shadows the contour path for a shape the contour could classify, **keep it** and say why |
| the multi-interval ray probe `SolidMeasurement.HasMultipleMaterialIntervals` | it is only reached if sigma survives the contour refusal | grep its callers; if unreachable, delete; if reachable, keep and document |

**Do not delete on suspicion.** A path that still fires for one real input is not dead, and deleting it
turns a refusal into a 4-minute scan. If you cannot prove a path unreachable, leave it and record why
in the sub-plan.

### 2. Prove the full gate — the actual deliverable

```bash
dotnet build src/TPNA_V2.Recognition.Worker -c Release    # MANDATORY: worker carries its own Geometry.dll
dotnet test tests/TPNA_V2.Geometry.IntegrationTests -c Release --nologo > out/gate-final.log 2>&1
```

**Redirect to a file — never pipe through `grep`/`tail`.** Piping buffers until exit and hides all
progress; the controller lost two 45+ minute runs to that this session.

Report the exact `Passed! - Failed: ... - Total: ...` line and the wall clock. **Time budget: it should
now be a few minutes, not 45.** If it is still > 15 minutes, that is a finding — say which test is slow
and paste its duration; do not declare the phase green.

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
