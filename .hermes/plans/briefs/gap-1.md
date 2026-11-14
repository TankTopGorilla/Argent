# Brief — Gap 1: the operator cannot see the cut angles

Repo: `C:/Users/Berke/Desktop/TPNA_V2` · branch `feat/occtsharp` · HEAD `9c34f96`
Shell: git-bash on Windows. Native tools (dotnet, git) need `C:/...` paths, not `/c/...`.
Read this brief in full before doing anything.

## MANDATORY FIRST STEP — your own plan

Before you edit ANY file under `src/` or `tests/`, write
`.hermes/plans/briefs/gap-1-subplan.md` containing:

1. the exact types and members you will add or change, with `file:line` for each current site;
2. the RED test names you will write, in the order you will write them;
3. the cumulative suite totals you expect (see "Suite totals" below);
4. the rollback point (`git stash` / commit sha you can return to);
5. the risks you see.

Report that path in your final message. Do not edit product code before that file exists.
Your sub-plan must not merely restate this brief — it must add the concrete API decisions.

## The problem (verified by the controller, not remembered)

`EndCut` is measured for every part and stored on `ImportedPartDefinition.LeftEnd` / `.RightEnd`
(`src/TPNA_V2.Domain/Parts.cs:19-20`). `PrototypeRunner` already reads it to decide placement
readiness (`src/TPNA_V2.Application/PrototypeRunner.cs:223-224`). But it is then **dropped**:
`PlacedRow` (`src/TPNA_V2.Application/PrototypeResult.cs:7-12`) carries only
`InstanceId, DefinitionId, LengthMm, StartMm, CommonCutPartnerId`, and `PlanDocument.PlanPlacement`
(`src/TPNA_V2.Application/PlanDocument.cs:28`) carries `InstanceId, DefinitionId, LengthMm, StartMm`.

Consequence, measured on a real fixture: the 60×40 stair job has ends at **90°, 54.14°, 27.07°,
62.93°, and a two-region 54.14° + 35.86°**, and `report.md` prints only
`| Stock | Part | Length | Start | End | Stock waste |` — no cut information at all.
An operator at the saw cannot cut this job from the tool's own output.

The end-cut type hierarchy you must carry (`src/TPNA_V2.Domain/EndCuts.cs`):

- `SquareEndCut` — untouched square end, no angle
- `SimpleEndCut` — one planar face; `NormalAngleDeg` in (0,90) exclusive; `TryGetMiterAngleDeg`
- `ComplexEndCut` — ≥2 `CutFaceRegion { NormalAngleDeg [0,90), AreaMm2 > 0 }`; **no** single angle
- `ReviewRequiredEndCut` — unresolved, carries `Reason`; never yields an angle

**The angle is normal-vs-axis, and a SQUARE end is 0°, not 90°.** Verified in the domain after the
first implementation: `EndCutKind.Square` documents "square end (normal angle 0°)"
(`src/TPNA_V2.Domain/EndCuts.cs:12`), `SimpleEndCut` rejects anything outside (0°, 90°) *exclusive*
(`EndCuts.cs:58-59`), and the cutting-list saw angle converts as `normal = |90 − saw|`
(`tests/TPNA_V2.Geometry.IntegrationTests/TestPaths.cs:40`). A 45° miter therefore reads 45°, and a
square end has no angle at all — print it as the word `Square`, never as a number. State the convention
in the report header so a machinist cannot misread it, and say explicitly that the saw setting is
`90 − normal` because that is the number written on their cutting list.

## What to build

### 1. Carry the ends into the report model

Add to `PlacedRow` (`PrototypeResult.cs`) the two ends as your own **report DTOs**, not raw domain
records: the domain records are abstract with four subtypes and must not leak a JSON shape that
`PlanDocument`'s reader then has to special-case. Suggested shape — you may refine it, but keep the
information:

```
public sealed record CutFaceDto(double NormalAngleDeg, double AreaMm2);
public sealed record EndCutDto(string Kind, double? NormalAngleDeg,
                              ImmutableArray<CutFaceDto> Regions, string? Reason);
```

`Kind` must be a stable literal vocabulary — `"SQUARE"`, `"SIMPLE"`, `"COMPLEX"`, `"REVIEW_REQUIRED"`.
Write a single converter (`EndCutDto From(EndCut cut)`) and use it for both ends. Do not put a
`switch` with a silent `default` arm that collapses unknown types to `"SIMPLE"` — an unrecognised
end must become `"REVIEW_REQUIRED"` with a reason naming the actual runtime type.

Populate it in `PrototypeRunner` where `PlacedRow` is built
(`src/TPNA_V2.Application/PrototypeRunner.cs:248`). The definition is already reachable there via
`job.Requests.Single(r => r.Definition.Id == definitionId).Definition` — verify that
`LeftEnd`/`RightEnd` are on that `Definition` and use them; do not re-measure.

### 2. Carry them into `plan.json`

Extend the JSON payload in `ReportWriter.Json` (`src/TPNA_V2.Application/ReportWriter.cs`, placement
block around line 190) with `leftEnd` / `rightEnd`. Round angles to 3 decimals with
`CultureInfo.InvariantCulture`, matching how `Round()` is used for millimetres.

`PlanDocument.Load` reads only keys it knows (`PlanDocument.cs:378`) — confirm adding keys does not
break `tpna export`, and add the DTO fields to the reader only if you actually need them for export.
**Export does not need them.** Adding keys to `plan.json` must not change the export behaviour or the
bytes of the exported STEP files.

### 3. Per-stock cut schedule in `report.md`

Add a new section per stock, in **physical order left→right**, that a person can read at the saw:

| Seq | Part | Length (mm) | Left cut | Right cut | Starts at (mm) | Ends at (mm) |
|----:|------|---:|---|---|---:|---:|

- `Left cut` / `Right cut` render `Square` for a square end, `54.138° (normal-vs-axis)` for a simple
  miter, `2 regions: 54.138° / 35.862°` for a complex end, and `REVIEW: <reason>` for a review end.
- A **common cut** must be shown as one cut, not two: where `CommonCutPartnerId` is set, print
  `shared with <partner>` on the boundary and make clear a single saw cut produces both faces.
- Print the **remnant** at the right-hand end of the bar: usable length minus the used span.
- State the angle convention once at the top of the section.

Keep the existing tables — this is additive. Do not renumber the four existing sections; add yours
as §3 and let the old §3/§4 become §4/§5, or add as §5. Determinism must be preserved: no timestamps,
and the existing `report.md` hash gate must still be reproducible (the hash **will** change because
you are adding a section — that is expected, but the file must be stable across two runs).

### 4. Same information in `report.html`

`HtmlReportWriter` (`src/TPNA_V2.Application/HtmlReportWriter.cs`) is SVG-only, no JavaScript, no
external assets. Add the cut schedule as HTML text beside each stock bar. Do not add a script tag or
a remote stylesheet. The existing single part colour `#4F7CAC`, red `#C62828` shared-cut marks and
white separators stay as they are.

## RED first — TDD, no exceptions

Write the failing tests before the production change, run them, and paste the actual
`Failed!` line in your report. Minimum set:

1. A `PlacedRow` from a real fixture with a `SimpleEndCut` exposes that angle in the DTO — assert the
   **literal** value `54.138` (3 dp) for the known 60×40 P1 left end, not a value copied from the
   constant that produced it. A self-referential assertion (`Assert.Equal(cut.NormalAngleDeg, dto.NormalAngleDeg)`)
   certifies nothing; pin the literal.
2. A `ComplexEndCut` keeps **both** regions — assert 2 regions with angles 54.138 and 35.862, and
   assert no single `NormalAngleDeg` is emitted for it.
3. A `ReviewRequiredEndCut` round-trips as `REVIEW_REQUIRED` with its reason non-empty, and yields no angle.
4. An unknown/`null` end becomes `REVIEW_REQUIRED`, never silently `SQUARE` (mutate the code once to
   prove this test bites — e.g. temporarily make the default arm return `"SQUARE"` and watch it fail).
5. `plan.json` gains `leftEnd`/`rightEnd` and `tpna export` on that plan still produces the same
   number of STEP files with the same solid counts.
6. `report.md` contains the cut-schedule section, the angle convention line, and a `shared with`
   marker on a known common-cut stock.

If a test cannot fail when you break the implementation, it is not a test — say so and rebuild it.

## Suite totals

Baseline at `9c34f96` (controller-run, not remembered):
Domain **153**, Geometry.Import **50**, Cli **52**, Recognition.Isolation **68**, Desktop **37**,
Geometry.Integration **115 total (114 pass + 1 known pre-existing failure)**.

Add your new cases; report the measured totals you actually observe and the per-file counts you added.
Do not "fix" your numbers to match mine — if your baseline differs, say so in the report.

## Verification you MUST run (and paste output for)

Fast suites only. **Do not run the Geometry.Integration suite** — the controller owns it.

```
dotnet build TPNA_V2.sln -c Release            # must be 0 errors
dotnet test tests/TPNA_V2.Domain.Tests -c Release --nologo
dotnet test tests/TPNA_V2.Cli.Tests -c Release --nologo
dotnet test tests/TPNA_V2.Desktop.Tests -c Release --nologo
```

Then generate a report end-to-end and **read it** — not just check it exists:

```
dotnet run --project src/TPNA_V2.Cli -c Release -- nest \
  --parts "TestFiles/60x40x3.2RectangularTubeStairChasisParts/naming/STEP" \
  --cutting-list "TestFiles/60x40x3.2RectangularTubeStairChasisParts/naming/PartTable.csv" \
  --stock 12000 --gap 3 --kerf 0 --out out/gap1
```

Paste the new section of `out/gap1/report.md` into your report, and state whether the angles match
the cutting list. If a part shows `REVIEW`, say which and why — do not hide it.

## Hard constraints

- **Do NOT modify anything under `TestFiles/`.**
- **Do not run `dotnet format`** or any workspace-wide formatter; format your own hunks by hand.
- **Never pipe a long test run through `grep`/`tail`** — redirect to a file and read the file.
- Do not build the whole solution while a recognition worker process is running (DLL lock).
- `TPNA_V2.Domain` stays pure — no CAD/OCCT types, and no report/JSON concerns in it. The DTO belongs
  in `TPNA_V2.Application` (reporting), **not** in Domain.
- Do not change any geometric measurement, tolerance, or nesting decision. This gap is purely
  "carry what is already measured to the operator". If you find yourself editing `Nesting/`,
  stop and report instead.
- Do not weaken or delete an existing assertion. The one known pre-existing failure
  (`IsolatedWorkerRealTests.ProseJunkStepIsHandledInsideTheChildProcessOnly`) is out of scope — leave it.
- Do not commit. The controller commits after review.

## Final report format

1. Sub-plan path.
2. What you changed, per file, with `file:line`.
3. RED evidence: the exact `Failed!` line(s) before the fix.
4. GREEN evidence: exact `Passed!`/`Failed!` lines for every suite you ran.
5. The cut-schedule section pasted verbatim from `out/gap1/report.md`.
6. Deviations from this brief and why.
7. Anything you could not verify.
