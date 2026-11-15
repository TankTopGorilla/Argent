# Brief — HD-1: a part whose two ends differ can be exported axially mirrored, silently

Repo: `C:/Users/Berke/Desktop/TPNA_V2` · branch `feat/occtsharp` · HEAD `8d493d4`
Shell: git-bash on Windows. Native tools take `C:/...` paths, not `/c/...`.
Read this brief in full before doing anything.

## MANDATORY FIRST STEP — your own plan

Before you edit ANY file under `src/` or `tests/`, write
`.hermes/plans/briefs/hd-1-subplan.md` with: the exact types/members you will change (`file:line`), how
you will decide a part is mirror-ambiguous, the RED test names in write order with literal expected
values, cumulative suite totals, the rollback point, and the risks. Report that path.
Do not edit product code before that file exists.

## The gap (verified, and deeper than it looks)

`StockFrameBuilder` says so itself (`src/TPNA_V2.Domain/StockFrame.cs:13-15`):

> *"Which physical end of the part is 'left'. The measured axis carries a canonical sign chosen by
> recognition, so a part whose two ends differ may be exported axially mirrored; callers must flag that,
> never assume it."*

**Nothing flags it.** `grep -rn "mirror|Mirror|handed" src/TPNA_V2.Application src/TPNA_V2.Domain`
returns only unrelated hits (`PlanDocument`'s DTO mirrors, and `ContourEquivalence`'s *section* mirror
relation, which is a different thing).

And the canonical sign is chosen by **arbitrary world-axis ordering**, not by anything about the part:

```csharp
// src/TPNA_V2.Geometry/Recognition/SolidMeasurement.cs (inside DetectAxis)
if (cx < -1e-9 || (Math.Abs(cx) <= 1e-9 && (cy < -1e-9 || (Math.Abs(cy) <= 1e-9 && cz < 0))))
{ cx = -cx; cy = -cy; cz = -cz; }   // canonical sign
```

So for an asymmetric part (one mitered end and one square end — P3/P4/P7 in the SQ fixture are exactly
this) the exported solid may be the mirror image of what the cutting list asked for, with no warning.
A saw operator cannot see that from the report: both ends are named, both angles are right, only the
handedness is wrong.

**Do not "fix" this by inventing an orientation rule.** There is no geometric fact that says which end
of a given STEP file is the left end; the cutting list's `Left End Cut` / `Right End Cut` columns are the
only statement of intent, and they may themselves be written from either end. The correct deliverable is
**detection and disclosure**, not a guess.

## What to build

### 1. Classify whether a part is axial-mirror-ambiguous

A part is **symmetric in its ends** when swapping A and B yields the same part (same end kind and same
angles/regions, within the existing tolerance). Then handedness does not matter and nothing should be
reported. Otherwise the part is **asymmetric** and its export orientation is a real risk.

This belongs beside the existing end comparison logic. Look at how `EndCut` values are compared today and
reuse that comparison rather than writing a second one. **Note: I grepped and there is no end-equality
helper in the tree today** (`grep -rn "SameEnd|EndsMatch|CompareEnd" src/` → empty), so you will most
likely have to write one.

**Where to put it:** you may create **exactly one new file** in Domain,
`src/TPNA_V2.Domain/EndCutSymmetry.cs`, because a comparison of two `EndCut` values belongs beside
`EndCuts.cs` and Domain is the only place that may know the subtypes. Do **not** edit any *existing*
Domain file — that is the other subagent's territory. If you believe an existing Domain file must change,
**stop and report** instead of editing it; the controller will sequence it.

Put it behind a well-named API, e.g. `EndCutSymmetry.AreSwappable(EndCut a, EndCut b, out string? why)`,
and test it in `tests/TPNA_V2.Domain.Tests/EndCutSymmetryTests.cs` (a **new** test file — do not edit
existing test files in that project).

### 2. Compare against the cutting list's own statement

The cutting list already carries `Left End Cut` and `Right End Cut` per row. The bindings that interpret
those cells exist (see `tests/TPNA_V2.Geometry.IntegrationTests/TestPaths.cs:33-40`,
`EndSpec.FromSawAngles`, and `PrototypeRunner.FactsOf`). Use them: when a definition is asymmetric **and**
the measured A/B assignment contradicts the cutting list's left/right assignment, that is a real,
reportable mismatch.

Be careful and honest about what "contradicts" means:
- If the two ends are distinct kinds/angles, the assignment matters.
- If the cutting list says both ends are the same (e.g. `90/90`), a swap is harmless — do not warn.
- If the cutting list's cell could be read either way (a cope, a complex end), say so rather than
  guessing.

**If you conclude the comparison cannot be made reliably, say that in your report and deliver only the
ambiguity flag (part 1) plus a warning. That is an acceptable and useful outcome** — a silent mirror is
the bug; an honest "this part is asymmetric, verify the orientation" is the fix.

### 3. Surface it — never silently

Where the operator already looks:
- the **report** (`ReportWriter` / `HtmlReportWriter`) — a warning naming the instance and the two ends,
  identical in kind to the existing warnings list;
- the **plan** if the existing warnings already travel there (check `plan.json`'s `warnings`; do not
  invent a new channel if one exists);
- **not** a new exit code and **not** a hard failure — this is disclosure, not refusal, because the part
  still nests correctly in length and station.

### 4. Do not change the order of anything

Sorting, stationing, nesting and the common-cut pass must be untouched. Prove it: the SQ `plan.json` must
be byte-identical before and after for the jobs that are end-symmetric, and for asymmetric ones the only
diff may be the added warning.

## RED first — TDD, no exceptions

Paste the real `Failed!` line(s):

1. An end-symmetric part (both `Square`, or a symmetric `45/45` miter) → **no** ambiguity warning.
2. An asymmetric part (`90/45`) → a warning naming it, with both ends described.
3. The warning does **not** change the plan's placements, stations, stock count or utilization.
4. If you implement the cutting-list comparison: a case where measured A/B contradicts the list →
   reported; and a `90/90` case → not reported.
5. Determinism: two runs give identical warnings in identical order.

Prove each new assertion bites by mutating the implementation once and pasting both results.

## Baseline — measure, do not trust

At HEAD `8d493d4` (controller-run): Domain **170**, Import **76**, Cli **103**, Recognition.Isolation
**68**, Desktop **48**, Geometry.Integration **115** (114 pass + the known pre-existing failure).

Run **Domain**, **Cli** and **Geometry.Import** suites. **Do NOT run
`TPNA_V2.Geometry.IntegrationTests`** — the controller owns that gate. Report your own measured baseline.

## VERIFY — run and paste

```
dotnet build TPNA_V2.sln -c Release                 # 0 warnings AND 0 errors
dotnet test tests/TPNA_V2.Domain.Tests -c Release --nologo
dotnet test tests/TPNA_V2.Cli.Tests -c Release --nologo
dotnet test tests/TPNA_V2.Geometry.ImportTests -c Release --nologo
```

Then the real fixture that has the problem — the SQ job contains `90/45` and `45/45` parts:

```
dotnet run --project src/TPNA_V2.Cli -c Release -- nest \
  --parts "TestFiles/40x40x4SquareTubeWorkbenchChasisParts/naming/STEP" \
  --cutting-list "TestFiles/40x40x4SquareTubeWorkbenchChasisParts/naming/PartTable 40x40x4.csv" \
  --stock 6000 --gap 3 --kerf 0 --out out/hd1-sq
```

Paste the warning lines from `report.md`, and the SHA-256 of `plan.json` compared to the controller's
baseline `2e56fcb27036519480fb017f8272ecfdf024c124993e2a4942624b6981a335f4` (if your change adds warnings
to `plan.json`, the hash will legitimately differ — in that case show that placements/stations are
identical and say so explicitly).

Also run the 60×40 job (mitered ends) and paste its warnings.

## Hard constraints

- **Do not add a NuGet package.**
- **Do not modify `TestFiles/`.**
- Do not change `StockFrameBuilder`'s canonical-sign logic, `DetectAxis`, tolerances, measurement maths,
  the nesting kernel, or the common-cut merger. This task **discloses** a limitation; it does not try to
  solve orientation.
- Do not change placement order, stationing, stock count or utilization.
- Do not weaken an existing assertion. `IsolatedWorkerRealTests.ProseJunkStepIsHandledInsideTheChildProcessOnly`
  is a known pre-existing failure — out of scope.
- Never pipe a long command through `grep`/`tail`; redirect to a file and read it.
- No `dotnet format`. Format your own hunks by hand.
- **Another subagent is working in this repo right now** on the stock/clamp validation task. It owns
  `src/TPNA_V2.Domain/**` and `tests/TPNA_V2.Domain.Tests/**`, **with one exception granted to you**: the
  single new file `src/TPNA_V2.Domain/EndCutSymmetry.cs` and its test
  `tests/TPNA_V2.Domain.Tests/EndCutSymmetryTests.cs` are yours. Everything else in those two folders is
  theirs — do not edit an existing Domain file or an existing Domain test file. If a build or test failure
  names a file you do not own, retry once after ~60–90 s and report it — never edit it.
  You also own `src/TPNA_V2.Application/**` (except `PrototypeRunner.cs`, which is shared — minimal change,
  reported), `src/TPNA_V2.Recognition.Isolation/**`, `tests/TPNA_V2.Cli.Tests/**` and
  `tests/TPNA_V2.Geometry.ImportTests/**`.
- **Do not commit.** The controller commits after review.

## Final report format

1. Sub-plan path.
2. Changes per file with `file:line`.
3. Your definition of "end-symmetric" and why it is the right one.
4. Whether you implemented the cutting-list comparison, and if not, why not.
5. RED evidence: exact `Failed!` line(s) + mutation proof.
6. GREEN evidence per suite.
7. The SQ warning lines and the `plan.json` comparison; the 60×40 warnings.
8. Deviations and anything unverified.
