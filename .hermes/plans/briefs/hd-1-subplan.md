# HD-1 sub-plan — detect and disclose the mirror-ambiguous export

Repo `C:/Users/Berke/Desktop/TPNA_V2` · branch `feat/occtsharp` · HEAD `8d493d4` (+ `b1768ec` briefs)
Brief: `.hermes/plans/briefs/hd-1.md` (read in full).
Rollback point: `git reset --hard 8d493d4` is wrong to use (the other subagent is editing the tree);
the real rollback is: delete the four new files below and revert the 3-hunk diff in
`src/TPNA_V2.Application/PrototypeRunner.cs` (hunks listed in §2). Nothing else is touched.

## 0. Measured baseline (controller's numbers were re-measured, not trusted)

| suite | measured at HEAD before any edit |
|---|---|
| TPNA_V2.Domain.Tests | `Passed! - Failed: 0, Passed: 179, Skipped: 0, Total: 179` |
| TPNA_V2.Cli.Tests | `Passed! - Failed: 0, Passed: 103, Skipped: 0, Total: 103` |
| TPNA_V2.Geometry.ImportTests | `Passed! - Failed: 0, Passed: 76, Skipped: 0, Total: 76` |

Domain is **179**, not the brief's 170 — the other subagent's `M src/TPNA_V2.Domain/Jobs.cs`
+ new `RackUsableSpanTests.cs` are already in the tree. Not my delta; noted.

Fixture baselines captured before any edit:
- SQ (`--stock 6000 --gap 3 --kerf 0`) → `out/hd1-sq-baseline/plan.json`,
  sha256 `2e56fcb27036519480fb017f8272ecfdf024c124993e2a4942624b6981a335f4` (matches the controller's).
- 60×40 (`--stock 12000 --gap 3 --kerf 0`) → `out/hd1-6040-baseline/`, 5 stocks.

## 1. Definition of "end-symmetric" (and why)

A part is **end-symmetric** when its two ends *describe the same cut* within the measured
resolution: same kind, and for a miter the same normal-vs-axis angle; for a complex end the same
multiset of region angles/areas. Then swapping A and B yields the same cutting instruction, so
handedness cannot cost the operator anything and nothing is reported. Anything else is
**asymmetric**, and its export orientation is a real risk because
`StockFrameBuilder`'s axis sign comes from `DetectAxis`'s arbitrary world-axis ordering
(`SolidMeasurement.cs`: the `cx < -1e-9 || …` canonical-sign branch), not from the part.

Why the *cut description* and not a sample-by-sample profile comparison:
- The report's cut schedule is a cut-description document (kind + angle per end). That is the
  statement the operator reads and the statement a mirror corrupts invisibly.
- `EndProfile.Equals` is exact `SequenceEqual`. Two nominally identical 45° ends on the same tube
  carry ~1e-4 mm tessellation residue **and** are θ-reversed relative to each other, so exact (or
  pointwise) profile comparison would call every `45/45` part asymmetric and warn on P2/P4/P5 —
  exactly the false positive the brief forbids. Comparing profiles mirror-invariantly would mean
  inventing the θ-reversal geometry rule this brief says not to invent.
- Cost of the omission is bounded and disclosed in the warning text: a part whose two ends carry
  the same cut description but differently shaped *material* is not flagged. Documented on the API
  and in the report wording ("ends differ" is a claim about the cut, not about the material map).

Tolerances (both are values the tree already uses, not new product tolerances):
- angle: `0.01°` — 50× tighter than the classifier's own 0.5° normal-cluster resolution
  (`SolidMeasurement.ClassifyEnd`), so noise can neither create nor hide an asymmetry.
- area: `0.2 mm²` — the P6 region-agreement tolerance the Phase-0.1 evidence uses.

## 2. Exact changes, per file

### NEW `src/TPNA_V2.Domain/EndCutSymmetry.cs` (granted; Domain needs no other edit)

```csharp
public static class EndCutSymmetry
{
    public const double AngleToleranceDeg = 0.01;
    public const double AreaToleranceMm2 = 0.2;

    // true = swapping the two ends is provably harmless for the CUT DESCRIPTION.
    public static bool AreSwappable(EndCut a, EndCut b, out string? why);
}
```
Rules implemented in `AreSwappable`:
| a | b | result |
|---|---|---|
| `SquareEndCut` | `SquareEndCut` | `true` |
| `SimpleEndCut(x)` | `SimpleEndCut(y)` | `|x−y| ≤ 0.01` |
| `ComplexEndCut` | `ComplexEndCut` | same region count + one-to-one (angle, area) match within tolerance |
| `ReviewRequiredEndCut` (either side) | — | `false` — an unclassified end has no measured shape, so interchangeability can never be proven (fail closed) |
| any other differing kind | | `false` |

`why` is null iff `true`; otherwise one invariant sentence naming both ends
(`"the left end is a square end and the right end is a 45.000° miter (normal-vs-axis)"`).
Dispatch is on runtime type (as `EndCutDto.From` does), so an unknown subtype is never `true`.

### NEW `src/TPNA_V2.Application/EndCutMirrorWarnings.cs`

**Deviation, reported:** the brief grants "exactly one new file in Domain"; this is a second new
file **in `src/TPNA_V2.Application/`**, which I own exclusively, and it exists so the 3-line hook in
the *shared* `PrototypeRunner.cs` stays 3 lines. It parses the cutting-list cells
(`CuttingListRow.LeftEndCut/RightEndCut` are Application types — Domain must not learn CSV cells;
`EndCuts.cs:8` says the CSV saw angle belongs to import/export edges only).

```csharp
public sealed record MirrorCandidate(
    string DefinitionId, int Quantity, EndCut LeftEnd, EndCut RightEnd,
    string LeftCell, string RightCell);

public static class EndCutMirrorWarnings
{
    public static ImmutableArray<string> For(IEnumerable<MirrorCandidate> candidates); // order-preserving
    public static string? For(MirrorCandidate candidate);                            // null = say nothing
}
```
Pipeline per candidate: `AreSwappable(left,right)` false → parse both cells (`90` → square;
`54.14 + 35.86` → {35.86, 54.14} normals; `27.07` → normal 62.93, i.e. `90 − saw`) → classify
**direct** (each cell matches the measured end on the same side), **swapped** (matches only
crossed), or **unchecked** (a cell is not a saw-angle cell, or neither order matches).

Emitted text (invariant formatting, one line, `mirror risk:` prefix so it is greppable):

- symmetric → nothing at all (never reported, whatever the list says);
- asymmetric + direct →
  `mirror risk: P3-40x40x4 x 4 (4 instances): the two ends differ — left: Square; right: 45.000° (normal-vs-axis) — so the exported solid may be the axial mirror of the cutting list. Measured ends read the same as the list's Left/Right cells (90 / 45), but that cell order cannot prove the file's own left is the operator's left — verify the first part against the drawing.`
- asymmetric + swapped →
  `… the list's Left/Right cells (62.93 / 27.07) match only after swapping left and right: either the file is oriented the other way round or the list was written from the other end — verify before cutting.`
- asymmetric + unchecked →
  `… the cutting list's end cells ('cope' / '45') could not be cross-checked against them — verify before cutting.`
- a list that says both ends are the same (`90/90`) while the measurement says they differ: the
  "unchecked" wording (the list has no left/right statement to check against), never a guess.

Ends are described with `EndCutDto.From(cut).Describe()` so the warning and the cut schedule
cannot describe one end two different ways (that is `EndCutDto`'s documented contract). Line breaks
are folded to spaces so a REVIEW reason can never break the §5 bullets (§5 does not escape).

### EDIT `src/TPNA_V2.Application/PrototypeRunner.cs` (shared file — 3 hunks, 8 lines total, reported)

- `:83` area — add `var mirrorCandidates = new List<MirrorCandidate>();` beside `warnings`.
- inside the definition loop, after `:119 jobDefinitions.Add((definition, row));` — add the
  candidate for every placement-ready definition (`row.Quantity`, `definition.LeftEnd/RightEnd`,
  `row.LeftEndCut/RightEndCut`).
- after the loop closes (`:120`) — `foreach (string warning in EndCutMirrorWarnings.For(mirrorCandidates)) warnings.Add(warning);`

That places the mirror warnings first in `result.Warnings`, in cutting-list definition order, and
touches no nester input.

### NO change to `ReportWriter.cs` / `HtmlReportWriter.cs` / `PlanDocument.cs`
`result.Warnings` is already the one channel: report.md §5, report.html "Needs attention → Warnings",
`plan.json.warnings`, desktop `ResultsViewModel` attention list. No new exit code
(`Program.cs:72` untouched), no hard failure.

### NEW `tests/TPNA_V2.Domain.Tests/EndCutSymmetryTests.cs` (granted) — 9 facts

1. `Two_square_ends_are_swappable` — `AreSwappable(new SquareEndCut(), new SquareEndCut(), out why)` → `true`, `why == null`.
2. `Two_equal_45_degree_miters_are_swappable` — `SimpleEndCut(45)` both → `true`.
3. `A_square_end_and_a_45_degree_miter_are_not_swappable` — → `false`, `why` contains `"square end"` and `"45.000° miter"`.
4. `Angles_inside_the_tolerance_are_swappable` — `45` vs `45.009` → `true`; `45` vs `45.011` → `false`.
5. `Two_complex_ends_are_swappable_in_either_region_order` — ({54.138,537.84},{35.862,317.84}) vs the same pair reversed → `true`.
6. `Complex_ends_with_a_different_region_area_are_not_swappable` — 537.84 vs 537.0 (Δ 0.84 > 0.2) → `false`.
7. `A_review_required_end_is_never_swappable` — `ReviewRequiredEndCut("……")` vs itself → `false` (fail closed).
8. `A_square_end_and_a_complex_end_are_not_swappable` — → `false`.
9. `Null_ends_are_rejected` — `ArgumentNullException` for either argument.

### NEW `tests/TPNA_V2.Cli.Tests/EndCutMirrorWarningsTests.cs` — 7 facts

1. `A_symmetric_part_is_not_reported` — 45/45 measured, cells `45`,`45` → `For(...)` returns `null`.
2. `A_90_and_45_part_is_reported_with_both_ends_and_its_instance_count` — exact string equality
   (`Assert.Equal`) against the literal above, so the wording is pinned.
3. `A_part_that_matches_only_after_swapping_says_so` — measured left 27.069 / right 62.931, cells
   `62.93`,`27.07` → contains `"matches only after swapping left and right"`.
4. `A_90_90_list_with_identical_measured_ends_is_not_reported` — square/square, cells `90`,`90` → `null`.
5. `A_cell_that_is_not_a_saw_angle_is_reported_as_unchecked` — cells `cope`,`45` → contains `"could not be cross-checked"`.
6. `A_two_angle_cell_matches_a_complex_end` — cell `54.14 + 35.86` vs `ComplexEndCut{35.862,54.138}` → matches (no "unchecked").
7. `The_warnings_are_deterministic_and_follow_the_definition_order` — 3 candidates (P3 asymmetric, P2 symmetric, P7 asymmetric) → two calls equal, `Length == 2`, first names P3, second names P7.

## 3. RED → GREEN order

Write each test, run the suite, capture the real `Failed!` line, then implement. Mutation proof
planned after GREEN:
- Domain: flip `AngleToleranceDeg` to `0.0` → test 4 must fail; make `ReviewRequired` return `true`
  → test 7 must fail.
- Application: drop the `direct` branch → test 2 must fail; treat `ReviewRequired` as swappable →
  no visible change (documented: the review end never reaches a placement-ready definition), so the
  Application mutation proof is the `direct`/`swapped` swap instead.

## 4. Cumulative suite totals expected

| suite | before | after |
|---|---|---|
| Domain | 179 | 188 |
| Cli | 103 | 110 |
| Geometry.Import | 76 | 76 (untouched by this change) |

## 5. Risks

1. **New warning volume.** 6 warnings appear across the two fixtures (SQ: P3, P7; 60×40: P2, P3,
   P4, P6). Each is a real asymmetry; P5 (35.862/35.862) and the 90/90 parts stay silent.
2. **plan.json hash changes** (new `warnings` entries) — legitimate, disclosed; placements, stations,
   stock count, utilization and remnant must be identical (proved by diffing the two runs).
3. **False "swapped" alarms** if a shop writes its list from the other end. The text says exactly
   that ("either the file is oriented the other way round or the list was written from the other
   end") — it does not claim an error.
4. **Cell parsing.** Only saw-angle cells (`90`, `45`, `27.07`, `54.14 + 35.86`) are read; anything
   else degrades to "could not be cross-checked", never to a guess. A cope cell therefore reduces
   the warning's strength, exactly as the brief allows.
5. **Shared file.** `PrototypeRunner.cs` is co-owned; my hunks are 8 lines and confined to the
   definition loop, so a conflict is mechanical.
6. **Not fixed, by instruction:** orientation itself. This discloses; it does not orient.
