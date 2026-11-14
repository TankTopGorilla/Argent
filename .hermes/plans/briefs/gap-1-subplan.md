# Sub-plan — Gap 1: measured end-cut angles reach the plan, report.md and report.html

Brief: `.hermes/plans/briefs/gap-1.md` · branch `feat/occtsharp` · HEAD `53b41a9`
(53b41a9 is `docs:` only on top of the brief's `9c34f96`; no code differs between them, so the
brief's baselines apply. Measured here before any edit: Domain 153, Cli 52, Desktop 37 —
identical to the controller's numbers.)

Goal: carry the `EndCut` already measured for every part (`ImportedPartDefinition.LeftEnd` /
`.RightEnd`, `src/TPNA_V2.Domain/Parts.cs:19-20`) through `PlacedRow` and `plan.json` into a
per-stock cut schedule in `report.md` and `report.html`. Domain stays pure; no measurement,
tolerance or nesting decision changes.

## 1. Types and members

### New — `src/TPNA_V2.Application/EndCutDto.cs`

```csharp
public sealed record CutFaceDto(double NormalAngleDeg, double AreaMm2);

public sealed record EndCutDto(
    string Kind,                          // "SQUARE" | "SIMPLE" | "COMPLEX" | "REVIEW_REQUIRED"
    double? NormalAngleDeg,               // only SIMPLE carries one
    ImmutableArray<CutFaceDto> Regions,   // only COMPLEX carries any
    string? Reason)                       // only REVIEW_REQUIRED carries one
{
    public const string SquareKind = "SQUARE";            // + SimpleKind/ComplexKind/ReviewRequiredKind
    public string Describe();                              // operator text, shared by both writers
    public static EndCutDto From(EndCut? cut);             // the one converter
}
```

`Describe()` is the single rendering of a cut so Markdown and HTML cannot disagree:

| Kind | text |
|---|---|
| SQUARE | `Square` |
| SIMPLE | `54.138° (normal-vs-axis)` |
| COMPLEX | `2 regions: 54.138° / 35.862°` |
| REVIEW_REQUIRED | `REVIEW: <reason>` |

Angles/areas are formatted `F3` with `CultureInfo.InvariantCulture`.

`From` dispatches on the **runtime type**, in this order: `SquareEndCut`, `SimpleEndCut`,
`ComplexEndCut`, `ReviewRequiredEndCut`, `null`, then a `_` arm that returns
`REVIEW_REQUIRED` with a reason containing `cut.GetType().Name`. It never falls back to
`SQUARE` or `SIMPLE`: an end the converter does not recognise must be reviewable, never
certified.

### Changed — `src/TPNA_V2.Application/PrototypeResult.cs:7-12` (`PlacedRow`)

Add two **optional trailing** positional parameters (keeps all 13 existing constructor sites
compiling — 12 in tests/Desktop fixtures, 1 in `PrototypeRunner`):

```csharp
public sealed record PlacedRow(
    string InstanceId,
    string DefinitionId,
    double LengthMm,
    double StartMm,
    string? CommonCutPartnerId = null,
    EndCutDto? LeftEnd = null,
    EndCutDto? RightEnd = null);
```

`null` here means "this placement did not record its end" (legacy/manual fixtures); the writers
render it through `EndCutDto.From(null)` = `REVIEW_REQUIRED`, never as `Square`.

### Changed — `src/TPNA_V2.Application/PrototypeRunner.cs`

- `ToReport`, the `byInstance` lookup at :232-236: carry `LeftEnd`/`RightEnd` from the same
  `job.Requests.Single(r => r.Definition.Id == i.DefinitionId).Definition` already used for
  `LengthMm` (verified: `ImportedPartDefinition.LeftEnd`/`.RightEnd` at `Parts.cs:19-20`),
  converted once per definition via `EndCutDto.From`. No re-measurement.
- `new PlacedRow(...)` at :248-249: pass `LeftEnd:`/`RightEnd:` by name.

### Changed — `src/TPNA_V2.Application/ReportWriter.cs`

- New `## 3. Cut schedule` block between the job tables (end of §2, :76) and the current
  `## 3. Unplaced and blocked` (:78-79), which becomes `## 4.`; current `## 4. Warnings`
  (:129-130) becomes `## 5.`. §1 and §2 keep their numbers.
- Section content: one convention paragraph, then per stock
  `### Stock {index} — {job} · {cross-section}` + the brief's 7-column table in start order,
  then the remnant line. `Escape()` (:239-242) wraps every text cell; `Mm3()` (:220-221) every
  length; `EndCutDto.Describe()` for the two cut columns; a placement whose
  `CommonCutPartnerId` is set renders `… · shared with <partner> (one saw cut gives both faces)`.
- `Json(PrototypeResult)` placement block (:190-202): add `leftEnd` / `rightEnd` objects
  `{ kind, normalAngleDeg, regions[{ normalAngleDeg, areaMm2 }], reason }` with angles and
  areas rounded by the existing `Round()` (:233-235, `Math.Round(value, 3)`).

### Changed — `src/TPNA_V2.Application/HtmlReportWriter.cs`

- `AppendStock` (:107-187): after the `</svg>` (:175) and before `<ol class="placements">`
  (:177) add `<table class="cuts">` with the same seven columns, the `shared with` marker and
  the remnant paragraph. One convention paragraph after `<main>` (:79). New CSS rules inside
  the existing `Style` constant (:305-345). No `<script>`, no external asset, existing SVG
  geometry/colours untouched.

### Not changed

- `PlanDocument.cs` — the reader models only the keys export needs (:377-384 comment says so);
  new JSON keys are ignored. No DTO fields added: export does not need them.
- `src/TPNA_V2.Domain/**` — untouched, including `Nesting/`.

## 2. RED tests, in order

Round A — `tests/TPNA_V2.Cli.Tests/EndCutDtoTests.cs` (new file):

1. `A_square_end_reports_SQUARE_and_no_angle`
2. `A_simple_end_reports_SIMPLE_with_its_measured_normal_angle` — pins 54.138
3. `A_complex_end_keeps_both_regions_and_never_emits_a_single_angle` — 54.138/35.862,
   areas 537.84/317.84, `NormalAngleDeg is null`
4. `A_review_required_end_keeps_its_reason_and_yields_no_angle`
5. `A_null_end_becomes_REVIEW_REQUIRED_never_SQUARE`
6. `An_unrecognised_end_type_becomes_REVIEW_REQUIRED_naming_its_runtime_type` — the test
   subtype declares `EndCutKind.Square`, so a Kind-based switch would certify it
7. `A_placed_row_carries_the_end_dtos_a_real_60x40_part_measures`

Round B — reports and plan:

8. `tests/TPNA_V2.Cli.Tests/ReportWriterTests.cs`:
   `The_markdown_report_has_a_per_stock_cut_schedule_with_the_angle_convention`
9. same file: `A_shared_cut_is_printed_once_on_the_boundary_with_its_partner`
10. same file: `The_plan_carries_both_end_cuts_for_every_placement`
11. same file: `The_report_is_byte_identical_across_two_writes`
12. `tests/TPNA_V2.Cli.Tests/HtmlReportWriterTests.cs`:
    `Each_stock_shows_its_cut_schedule_as_html_text`
13. `tests/TPNA_V2.Cli.Tests/PlanDocumentTests.cs`:
    `A_plan_with_end_cuts_loads_and_projects_the_same_placements_for_export` — writes a real
    `plan.json` via `ReportWriter`, loads it, and asserts `ExportService.BuildRequest` still
    yields the same stocks/items/stations/lengths (the export projection is what "same STEP
    files" is built from; the worker itself is controller-owned integration territory).

RED is produced honestly: round A gets a compiling stub of the DTO (`From` returns a fixed
`SQUARE`) so the assertions fail at runtime instead of at compile time; round B is written
before any writer change. The `Failed!` lines are pasted in the final report. Test 6 is
additionally proven to bite by temporarily collapsing the default arm to `"SQUARE"`.

## 3. Expected cumulative suite totals

| suite | before | added | expected after |
|---|---:|---:|---:|
| Domain | 153 | 0 | **153** |
| Cli | 52 | 13 | **65** |
| Desktop | 37 | 0 | **37** |
| Geometry.Import | 50 | 0 | 50 (only if importer-facing code changed — it does not)

If the measured after-count differs, the report states the measured number and the reason.

## 4. Rollback point

- HEAD `53b41a9`; working tree at start: no modified tracked files (only untracked plans), so
  `git diff` against `53b41a9` is the complete change set.
- Rollback: `git checkout -- src tests` and `rm src/TPNA_V2.Application/EndCutDto.cs
  tests/TPNA_V2.Cli.Tests/EndCutDtoTests.cs`, or `git stash push -- src tests` before the first
  edit if the whole gap is abandoned mid-way.
- No commit is made.

## 5. Risks / brief errors found before coding

1. **The brief says a square end reads 90° normal-vs-axis.** The domain disagrees:
   `EndCutKind.Square` is documented as normal 0° (`EndCuts.cs:12`) and `SimpleEndCut` rejects
   any angle outside the open interval (0°, 90°) (`EndCuts.cs:58-59`), so 90° is not
   representable; the project-wide conversion is `normal = 90 − saw` (`TestPaths.cs:8-10`,
   `TestPaths.EndSpec.FromSawAngles`). The report therefore renders a square end as the word
   `Square` (as the brief's own table spec requires) and states the convention accurately:
   `0° is a square end, 45° is a 45° miter; not deviation from square; not the cutting list's
   saw setting (saw = 90° − normal)`. Deviation reported.
2. **The brief's "54.138 for the known 60×40 P1 left end" is not true of P1.** P1 is `90/90`
   in `PartTable 60x40x3.2 .csv` (square both ends). 54.138 is real but belongs to P6's
   two-region right end (saw cell `54.14 + 35.86`). The literal 54.138 is still pinned, on a
   `SimpleEndCut`, in test 2, and the real per-part values are verified by the end-to-end run.
3. **The brief's cutting-list path does not exist**: there is no
   `naming/PartTable.csv`; the file is `naming/PartTable 60x40x3.2 .csv` (spaces). The
   end-to-end run uses the real name.
4. **The brief's HTML description is stale.** There is no single `#4F7CAC` fill (six-colour
   palette, `HtmlReportWriter.cs:19-22`) and no `#C62828` shared-cut mark (no such literal in
   the repository; `SharedCutBefore: false` at `HtmlReportWriter.cs:160`). Nothing there is
   changed — the new text schedule is purely additive.
5. **No `report.md` hash gate exists in the repo** (grep over tests/scripts: none). Determinism
   is instead verified by writing the report twice in a unit test and by hashing two
   consecutive end-to-end runs.
6. **A real `tpna export` run is not attempted**: HEAD `53b41a9` records an open export blocker
   and the export path needs the OCCT worker. Export's input contract is verified at the
   `PlanDocument.Load` + `ExportService.BuildRequest` level (test 13); the worker path stays
   with the controller's integration suite.
7. Culture: every new number is formatted with `InvariantCulture` (`F3`/`Mm3`/`Round`), so a
   Turkish-locale machine cannot emit `54,138`.
8. Determinism: no timestamp or ordering source added; stock order and per-stock start order
   come from the existing result.
9. `PlacedRow` is a positional record: adding optional parameters changes its deconstruct arity.
   Verified no `with`/deconstruction of `PlacedRow` exists in `src/` (only property reads in
   `ReportWriter`, `HtmlReportWriter`, `ResultsViewModel`).
10. Markdown table integrity: review reasons are free text (may contain `|`, `\n`) — every cell
    goes through the existing `Escape()`.
