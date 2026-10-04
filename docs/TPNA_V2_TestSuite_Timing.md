# TPNA_V2 — Test-suite wall-clock profile (2026-10-03)

One TRX-instrumented full run (`dotnet test TPNA_V2.sln -c Release --logger "trx"`,
all green: 202/202) provides the per-test durations below. Method note: the TRX logger
with a fixed `LogFileName` is overwritten by each test project, so only the last project's
file (the Geometry suite) survives — use the default logger name (or a per-project
`LogFileName`) when all three suites' per-test data are wanted. Domain (56 tests, 0.7 s)
and Isolation (59 tests, 7 s) are already negligible; the Geometry suite is 43 m 31 s of
the 43 m 40 s total.

## The five largest contributors

| # | test | duration | what the time actually is |
|---|---|---|---|
| 1 | `FailClosedTests.Unproven_contour_maps_to_an_explicit_review_reason` | **1577 s (26.3 min)** | **Not the test.** It is the first test in run order to touch `RealFixtures.All`, the `Lazy` in-process batch that recognizes all 26 approved fixtures once per process — it absorbs the whole batch cost. The test's own logic is milliseconds. |
| 2 | `NewFixtureRealTests.SigmaIgesBehavesIdenticallyToStep` | 128 s | One real measurement of the 1.8 MB sigma IGES (multi-interval rays, ~4.5 transitions/ray). Runs to ~53 % of its 240 s harness allowance — the only test near a budget. The 240 s figure is the test harness allowance; the product default `IsolatedRecognitionOptions.Timeout` is 120 s (`IsolatedPartRecognizer.cs:22`), below this measurement. This is a configuration question for a later phase; it was not reproduced under the product default and no timeout was changed. |
| 3 | `IsolatedWorkerRealTests.RectP6ComplexEndSurvivesIsolationAsTwoRegions` | 113 s | One RECT P6 STEP measurement through the worker. Cost attribution (import vs. section scan) was not measured. |
| 4 | `IsolatedWorkerRealTests.SquareIgesThroughProductionWorker` | 76 s | One old square IGES measurement through the worker. |
| 5 | `CorrectionPassTests.PipeStepAndIgesAgreeOnExtentAndEnds` | 63 s | Two pipe worker launches (P1 STEP + IGES). |

Per-class totals (Geometry suite, 87 tests, 43.5 min):

| class | tests | total | note |
|---|---|---|---|
| FailClosedTests | 5 | 26.3 min | one test carries the shared 26-fixture batch (see #1) |
| NewFixtureRealTests | 12 | 7.8 min | 19 worker launches |
| CorrectionPassTests | 8 | 4.1 min | 9 worker launches |
| IsolatedWorkerRealTests | 9 | 3.8 min | 13 worker launches |
| CrossBatchIdentityTests | 6 | 1.5 min | 11 in-process recognitions (own Lazy scenarios) |
| ContourIdentityTests | 5 | 0.1 min | shares the warm batch |
| RealFixtureTests | 42 | ~0.0 min | shares the warm batch — **the sharing pattern works** |

## Recognition counts and timeout waits

- **82 real CAD file measurements per full geometry run**:
  - in-process: 26 (the `RealFixtures.All` batch) + 11 (`CrossBatchIdentityTests` Lazy
    scenarios: 4 singles + 7 batch recognitions) = **37**;
  - through the production worker: **45 files across 41 process launches**
    (IsolatedWorkerRealTests 13, NewFixtureRealTests 19, CorrectionPassTests 9).
    Counts as reported by the timing run, not independently reproduced: a static recount found
    10 `RecognizeBatchAsync` call sites in IsolatedWorkerRealTests (6 on real fixtures, 4 on
    missing or junk inputs) across 9 tests, which does not reproduce 13 launches; an
    instrumented recount is pending.
- **Timeout waits: none in the Geometry suite.** No test asserts a worker timeout (the
  coped PIPE P3 is deliberately not in any test, so there are no 180 s timeout waits);
  the sigma IGES measurement is the only one near a budget (128 s of its 240 s allowance).
  The 240 s figure is the test harness allowance; the product default
  `IsolatedRecognitionOptions.Timeout` is 120 s (`IsolatedPartRecognizer.cs:22`), below this
  measurement. This is a configuration question for a later phase; it was not reproduced
  under the product default and no timeout was changed.
  The synthetic launcher suite (`Recognition.Isolation.Tests`) consumes its hang/kill
  budgets in ~7 s total for all 59 tests.

## Reusable measured-fixture data vs genuinely fresh recognition

Reusable (pure-observation assertions; deterministic measurement, no lifecycle semantics):
- `Square45DetectsFromGeometry…`, `RoundPipe32DetectsFromGeometry…`,
  `RoundPipeEndsAreProvenPlanarMiters…`, `SigmaIsReviewRejected…`,
  `Square45VersusSigma_Topology…`, `Square45PartsGroup…`,
  `Square45StaysSeparateFromOldSquare40Job`, `RoundPipeP2Length…`, `SigmaIges…`;
- `CorrectionPassTests`: the four `PipeMiterEnds…` theory cases, the two
  `PipeP1Length…` theory cases, `PipeP2LengthStillMatchesCuttingList`.
- Model to copy: `RealFixtures` — a `Lazy` batch recognized once per process, shared by
  47 tests at ~0 s marginal cost (proven by the table above).

Genuinely fresh (must keep launching its own worker / its own call):
- `Pipe_SeparateCallsThenGroup_ReversedOrder_ThenAddedLater` — separate calls ARE the
  subject under test;
- `Square45_StepAndIgesAlternatives…` / `Pipe_StepAndIgesAlternatives…` — distinct request
  IDs within one call (already a single launch each);
- every `IsolatedWorkerRealTests` test — crash recovery, missing file, prose junk,
  valid-after-failure, same-recognizer reuse: process-boundary and lifecycle semantics;
- `CrossBatchIdentityTests` scenarios — each call shape (alone / order A-B / order B-A /
  A-B-C) is the subject; the recognitions are already `Lazy` (once each per process).

## Where safe duplication can be removed (report only — nothing changed)

1. **`NewFixtureRealTests` (16 of its 19 launches)** → one shared `Lazy` batch of the
   nine distinct files it observes, mirroring `RealFixtures`; keep the cross-batch
   mechanics and the alternatives tests fresh. Saves ~12–14 launches (≈1.5–3 min).
2. **`CorrectionPassTests` (9 launches)** → three batches instead of nine single calls:
   one 4-file batch for the miter-end theory (assertions stay per-file, IDs stay
   distinct), one 2-file batch for the STEP/IGES parity test, one 2-file batch for the
   P1-length theory. Saves ~6 launches (≈1.5–2 min).
3. **No duplication is removable from the 26-fixture batch itself** — each fixture is
   recognized exactly once, and all 26 are required by the manifest-wide tests
   (`RealFixtureTests`, `ContourIdentityTests`, `FailClosedTests`). Its cost is
   concentrated in the old IGES imports (worker-side spot checks: RECT P6 113 s,
   square IGES 76 s); reducing it is product-side import/measurement work, not
   test-structure work.
4. **Keep the in-process-batch vs worker overlap** (e.g. SQ P3 / RECT P6 measured both
   in the batch and through the worker): the worker copies are the process-boundary
   evidence and are explicitly not removable.

Estimated total saving if 1 + 2 are applied: **≈3–5 min of 43.5 min (~7–11 %)**, with
no assertion weakened, no timeout increased, no parallelism enabled, and no
process-boundary test removed.

## Iteration workflow (use this instead of full runs)

```bash
# fast loop (seconds) — domain + protocol/launcher rules, no CAD recognition
dotnet test tests/TPNA_V2.Domain.Tests -c Release
dotnet test tests/TPNA_V2.Recognition.Isolation.Tests -c Release

# targeted real-CAD (minutes) — pick by change area
dotnet test tests/TPNA_V2.Geometry.IntegrationTests -c Release \
  --filter "FullyQualifiedName~RealFixtureTests"            # old-fixture guard (batch cost ~26 min paid once per run)
dotnet test tests/TPNA_V2.Geometry.IntegrationTests -c Release \
  --filter "DisplayName~PipeP1Length|DisplayName~PipeMiterEnds"   # pipe length/end changes
dotnet test tests/TPNA_V2.Geometry.IntegrationTests -c Release \
  --filter "FullyQualifiedName~Square45DetectsFromGeometry|FullyQualifiedName~Square45PartsGroup"
dotnet test tests/TPNA_V2.Geometry.IntegrationTests -c Release \
  --filter "FullyQualifiedName~IsolatedWorkerRealTests"     # process-boundary changes

# full acceptance (once, at the final acceptance point)
dotnet test TPNA_V2.sln -c Release
```

Change-area → subset map: measurement/axis/ends → the specific fixture tests + the
old-fixture guard; protocol/launcher → Isolation.Tests + IsolatedWorkerRealTests;
grouping/domain → Domain.Tests + CrossBatchIdentityTests + ContourIdentityTests.
Note the batch cost: any Geometry-suite run that touches `RealFixtures` pays ~26 min
once; prefer filters that avoid it for quick iterations (e.g. pipe/square-only filters
still pay it only if those tests reference the shared batch).

## Full per-test table (Geometry suite, 43.5 min)

| duration | outcome | test |
|---|---|---|
|   1577.5 s | Passed | TPNA_V2.Geometry.IntegrationTests.FailClosedTests.Unproven_contour_maps_to_an_explicit_review_reason |
|    128.1 s | Passed | TPNA_V2.Geometry.IntegrationTests.NewFixtureRealTests.SigmaIgesBehavesIdenticallyToStep |
|    112.7 s | Passed | TPNA_V2.Geometry.IntegrationTests.IsolatedWorkerRealTests.RectP6ComplexEndSurvivesIsolationAsTwoRegions |
|     75.7 s | Passed | TPNA_V2.Geometry.IntegrationTests.IsolatedWorkerRealTests.SquareIgesThroughProductionWorker |
|     63.3 s | Passed | TPNA_V2.Geometry.IntegrationTests.CorrectionPassTests.PipeStepAndIgesAgreeOnExtentAndEnds |
|     63.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.NewFixtureRealTests.Pipe_StepAndIgesAlternatives_VerifiedUnderDistinctIds |
|     55.2 s | Passed | TPNA_V2.Geometry.IntegrationTests.NewFixtureRealTests.Pipe_SeparateCallsThenGroup_ReversedOrder_ThenAddedLater |
|     54.6 s | Passed | TPNA_V2.Geometry.IntegrationTests.NewFixtureRealTests.Square45_StepAndIgesAlternatives_VerifiedUnderDistinctIds |
|     50.6 s | Passed | TPNA_V2.Geometry.IntegrationTests.CorrectionPassTests.PipeP1LengthMatchesCuttingList_BothFormats(format: "IGES") |
|     50.3 s | Passed | TPNA_V2.Geometry.IntegrationTests.CorrectionPassTests.PipeMiterEndsAreProvenPlanarAt45Degrees_BothFormats(part: "P1", format: "IGES") |
|     46.3 s | Passed | TPNA_V2.Geometry.IntegrationTests.CorrectionPassTests.PipeMiterEndsAreProvenPlanarAt45Degrees_BothFormats(part: "P2", format: "IGES") |
|     45.5 s | Passed | TPNA_V2.Geometry.IntegrationTests.NewFixtureRealTests.Square45VersusSigma_TopologyEvidenceDistinguishesThem |
|     43.7 s | Passed | TPNA_V2.Geometry.IntegrationTests.NewFixtureRealTests.SigmaIsReviewRejected_NotSilentlyAcceptedAsTube |
|     40.6 s | Passed | TPNA_V2.Geometry.IntegrationTests.CrossBatchIdentityTests.Step_and_iges_equivalents_are_the_same_section |
|     29.5 s | Passed | TPNA_V2.Geometry.IntegrationTests.CrossBatchIdentityTests.Import_order_never_changes_the_grouping |
|     18.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.CrossBatchIdentityTests.A_genuinely_different_section_is_never_merged |
|     17.7 s | Passed | TPNA_V2.Geometry.IntegrationTests.NewFixtureRealTests.RoundPipeP2LengthMatchesCuttingList_AndPipesGroupRegardlessOfLength |
|     14.1 s | Passed | TPNA_V2.Geometry.IntegrationTests.NewFixtureRealTests.Square45StaysSeparateFromOldSquare40Job |
|     13.4 s | Passed | TPNA_V2.Geometry.IntegrationTests.IsolatedWorkerRealTests.SameProfileSquaresAreContourEquivalentThroughIsolation |
|     12.7 s | Passed | TPNA_V2.Geometry.IntegrationTests.NewFixtureRealTests.Square45PartsGroup_SameStockProfileAcrossDifferentLengths |
|     12.5 s | Passed | TPNA_V2.Geometry.IntegrationTests.NewFixtureRealTests.RoundPipe32DetectsFromGeometry_MatchesFolderNominal |
|     12.4 s | Passed | TPNA_V2.Geometry.IntegrationTests.CorrectionPassTests.PipeP1LengthMatchesCuttingList_BothFormats(format: "STEP") |
|     12.3 s | Passed | TPNA_V2.Geometry.IntegrationTests.CorrectionPassTests.PipeMiterEndsAreProvenPlanarAt45Degrees_BothFormats(part: "P1", format: "STEP") |
|     12.2 s | Passed | TPNA_V2.Geometry.IntegrationTests.NewFixtureRealTests.RoundPipeEndsAreProvenPlanarMiters_BothEnds |
|      8.8 s | Passed | TPNA_V2.Geometry.IntegrationTests.IsolatedWorkerRealTests.NativeCrashInChildThenValidRequestOnSameRecognizerSucceeds |
|      8.5 s | Passed | TPNA_V2.Geometry.IntegrationTests.IsolatedWorkerRealTests.ValidRealRequestSucceedsAfterAFailedRealRequest |
|      8.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.IsolatedWorkerRealTests.SquareStepThroughProductionWorker |
|      6.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.ContourIdentityTests.Identity_is_geometric_not_derived_from_the_file_name_or_location |
|      5.7 s | Passed | TPNA_V2.Geometry.IntegrationTests.NewFixtureRealTests.Square45DetectsFromGeometry_MatchesFolderNominal |
|      5.6 s | Passed | TPNA_V2.Geometry.IntegrationTests.CorrectionPassTests.PipeMiterEndsAreProvenPlanarAt45Degrees_BothFormats(part: "P2", format: "STEP") |
|      5.6 s | Passed | TPNA_V2.Geometry.IntegrationTests.CorrectionPassTests.PipeP2LengthStillMatchesCuttingList |
|      0.3 s | Passed | TPNA_V2.Geometry.IntegrationTests.IsolatedWorkerRealTests.ProseJunkStepIsHandledInsideTheChildProcessOnly |
|      0.2 s | Passed | TPNA_V2.Geometry.IntegrationTests.IsolatedWorkerRealTests.MissingFileReportsLoadFailureThroughWorkerNotInvalidGeometry |
|      0.1 s | Passed | TPNA_V2.Geometry.IntegrationTests.ContourIdentityTests.The_whole_approved_set_yields_exactly_the_two_real_sections |
|      0.1 s | Passed | TPNA_V2.Geometry.IntegrationTests.ContourIdentityTests.All_square_fixtures_form_one_cross_section_group |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.ContourIdentityTests.All_rectangular_fixtures_form_one_cross_section_group |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.FailClosedTests.A_corrected_measurement_requires_revalidation_before_grouping |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.FailClosedTests.Garbage_step_content_is_a_load_failure_never_verified |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.CrossBatchIdentityTests.One_batch_and_separate_calls_group_identically |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.CrossBatchIdentityTests.Adding_a_part_later_matches_importing_everything_together |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.Step_and_iges_twins_agree_on_every_measurement(group: "SQ", part: "P7") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.Measured_section_matches_the_cutting_list_profile(group: "SQ", part: "P1") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.End_kinds_and_angles_match_the_cutting_list(group: "RECT", part: "P6") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.CrossBatchIdentityTests.Identity_value_is_stable_across_batch_composition |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.P6_complex_end_keeps_two_regions_and_never_becomes_one_angle |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.Length_evidence_is_recorded_but_stays_out_of_the_domain |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.FailClosedTests.Missing_file_is_a_load_failure |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.ContourIdentityTests.Square_and_rectangular_contours_are_different_sections |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.All_26_approved_fixtures_load_and_measure_without_review |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.FailClosedTests.Non_cad_files_are_rejected_as_unsupported_format |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.End_kinds_and_angles_match_the_cutting_list(group: "RECT", part: "P5") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.Measured_section_matches_the_cutting_list_profile(group: "SQ", part: "P7") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.Step_and_iges_twins_agree_on_every_measurement(group: "SQ", part: "P4") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.IsolatedWorkerRealTests.ProductionWorkerExecutableExists |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.End_kinds_and_angles_match_the_cutting_list(group: "SQ", part: "P6") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.Measured_section_matches_the_cutting_list_profile(group: "RECT", part: "P2") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.End_kinds_and_angles_match_the_cutting_list(group: "SQ", part: "P4") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.End_kinds_and_angles_match_the_cutting_list(group: "SQ", part: "P2") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.Measured_section_matches_the_cutting_list_profile(group: "RECT", part: "P6") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.Measured_section_matches_the_cutting_list_profile(group: "RECT", part: "P5") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.Measured_section_matches_the_cutting_list_profile(group: "RECT", part: "P3") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.End_kinds_and_angles_match_the_cutting_list(group: "RECT", part: "P4") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.Measured_section_matches_the_cutting_list_profile(group: "RECT", part: "P4") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.Measured_section_matches_the_cutting_list_profile(group: "RECT", part: "P1") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.Measured_section_matches_the_cutting_list_profile(group: "SQ", part: "P3") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.Measured_section_matches_the_cutting_list_profile(group: "SQ", part: "P6") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.End_kinds_and_angles_match_the_cutting_list(group: "RECT", part: "P2") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.Measured_section_matches_the_cutting_list_profile(group: "SQ", part: "P5") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.Measured_section_matches_the_cutting_list_profile(group: "SQ", part: "P4") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.End_kinds_and_angles_match_the_cutting_list(group: "SQ", part: "P1") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.Measured_section_matches_the_cutting_list_profile(group: "SQ", part: "P2") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.End_kinds_and_angles_match_the_cutting_list(group: "RECT", part: "P3") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.End_kinds_and_angles_match_the_cutting_list(group: "SQ", part: "P7") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.End_kinds_and_angles_match_the_cutting_list(group: "RECT", part: "P1") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.End_kinds_and_angles_match_the_cutting_list(group: "SQ", part: "P3") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.End_kinds_and_angles_match_the_cutting_list(group: "SQ", part: "P5") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.Step_and_iges_twins_agree_on_every_measurement(group: "RECT", part: "P6") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.Step_and_iges_twins_agree_on_every_measurement(group: "SQ", part: "P2") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.Step_and_iges_twins_agree_on_every_measurement(group: "RECT", part: "P4") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.Step_and_iges_twins_agree_on_every_measurement(group: "SQ", part: "P6") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.Step_and_iges_twins_agree_on_every_measurement(group: "RECT", part: "P2") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.Step_and_iges_twins_agree_on_every_measurement(group: "RECT", part: "P5") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.Step_and_iges_twins_agree_on_every_measurement(group: "RECT", part: "P3") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.Step_and_iges_twins_agree_on_every_measurement(group: "RECT", part: "P1") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.Step_and_iges_twins_agree_on_every_measurement(group: "SQ", part: "P5") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.Step_and_iges_twins_agree_on_every_measurement(group: "SQ", part: "P3") |
|      0.0 s | Passed | TPNA_V2.Geometry.IntegrationTests.RealFixtureTests.Step_and_iges_twins_agree_on_every_measurement(group: "SQ", part: "P1") |
