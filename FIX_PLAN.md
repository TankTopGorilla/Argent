# FIX_PLAN — prototype hardening

> **STATUS: EXECUTED 2026-11-08 — 12/12 items fixed, commits `5df7fea`…`3ae4fdb`. Do not re-run.**

**Created:** 2026-11-08 · **Baseline:** `master` @ `274c240` (tag `v0.2-step-export`)
**Source of items:** two fresh-context adversarial audits of the shipped prototype, every item
re-verified in source by the controller before it entered this file.

## Ground rules (binding)

1. **Strict phase order.** Critical → trust boundary → plan gate → reporting/CLI. One commit per
   item, message given per item. Do not bundle unrelated items.
2. **Verify before fixing.** Re-read the cited lines. If the code has drifted, stop and report —
   do not improvise.
3. **Minimal fixes.** No refactors, renames, formatting sweeps, or new packages.
4. **TDD.** Each item's test must fail first for the stated reason, then pass. If an item cannot
   have an honest failing test, say so explicitly in the commit message and the report.
5. **Never weaken a tolerance or an existing assertion** to make a fixture pass.
6. **Do not touch** `TestFiles/`, `src/TPNA_V2.Geometry/Recognition/` (unless an item says so),
   or any file outside the item's scope. Do not run `git clean`/`git reset`.
7. **Build only what you need.** A running recognition worker locks its DLLs; if a build reports
   `MSB3021`/`MSB3027`, wait 60 s and retry once — never kill a process.

**Phase gates:** `dotnet test tests/TPNA_V2.Domain.Tests`, `tests/TPNA_V2.Cli.Tests`,
`tests/TPNA_V2.Recognition.Isolation.Tests` — all green after every phase. Phase 2 additionally
runs `tests/TPNA_V2.Geometry.IntegrationTests --filter "FullyQualifiedName~Export"`.
Report the printed `Passed! / Failed!` lines verbatim; do not summarize a suite you did not run.

**Baseline totals:** Domain 111, CLI 12, Isolation 59, Geometry 92.

---

## Phase 1 — Critical: the export failure path never reports

### F1 — A failed stock's NaN bbox makes `export.json` throw, turning a partial batch into exit 2 with no reasons

**Evidence (verified):**
- `src/TPNA_V2.Geometry/Export/PartExporter.cs:365-368` — `Fail(...)` returns
  `0, 0, double.NaN ×6`.
- `src/TPNA_V2.Cli/ExportCommand.cs:29-33` — `RecordOptions` sets `WriteIndented` and
  `PropertyNamingPolicy` only; default `NumberHandling` **refuses NaN**.
- `src/TPNA_V2.Cli/ExportCommand.cs:130` — `JsonSerializer.Serialize(response, RecordOptions)`.
- `src/TPNA_V2.Cli/ExportCommand.cs:84` — the surrounding `catch (Exception)` returns 2, so the
  documented `1 = a stock failed, reason printed` contract is unreachable on any partial failure.
- `src/TPNA_V2.Recognition.Isolation/Protocol/RecognitionProtocol.cs:67` — the *wire* options do
  allow named floats, which is why the worker's response is fine and only the record write breaks.

**Fix (three parts):**
1. Project the response for the record instead of serializing it raw. In `ExportCommand.cs` add:
   ```csharp
   private sealed record RecordStock(
       int Index, string JobId, string Status, string? FailureReason, string? Path,
       int PlacedCount, int SolidCount,
       double? BBoxXMin, double? BBoxXMax, double? BBoxYMin,
       double? BBoxYMax, double? BBoxZMin, double? BBoxZMax,
       string[] Warnings);

   internal static string BuildRecordJson(ExportResponse response)
   {
       var stocks = response.Results.Select(r => new RecordStock(
           r.Index, r.JobId, r.Status, r.FailureReason, r.Path,
           r.PlacedCount, r.SolidCount,
           r.Status == "Written" ? r.BBoxXMin : null,
           r.Status == "Written" ? r.BBoxXMax : null,
           r.Status == "Written" ? r.BBoxYMin : null,
           r.Status == "Written" ? r.BBoxYMax : null,
           r.Status == "Written" ? r.BBoxZMin : null,
           r.Status == "Written" ? r.BBoxZMax : null,
           r.Warnings)).ToArray();
       return JsonSerializer.Serialize(
           new { protocolVersion = response.ProtocolVersion,
                 correlationId = response.CorrelationId,
                 results = stocks },
           RecordOptions);
   }
   ```
   `export.json` keeps its exact existing shape (`protocolVersion`, `correlationId`, `results`) but
   emits `null` bboxes for non-written stocks.
2. Wrap the record write in its own `try`/`catch` that prints `warning: could not write export.json:
   <message>` and **does not** change the exit code.
3. Delete a stale `export.json` in the output directory **before** starting the exchange.

**Tests (`tests/TPNA_V2.Cli.Tests/ExportRecordTests.cs`):**
- `A_failed_stock_record_serialises_with_null_bounds` — build an `ExportResponse` with one
  `Failed` result carrying `double.NaN` bounds; assert `BuildRecordJson` does not throw, contains
  `"bBoxXMin": null`, and contains no `NaN`.
- `A_written_stock_record_keeps_its_bounds` — assert the real numbers survive.
- `The_record_honours_the_camel_case_contract` — assert `protocolVersion`, `correlationId`, `results`.

`BuildRecordJson` is `internal`; add `[assembly: InternalsVisibleTo("TPNA_V2.Cli.Tests")]` in
`src/TPNA_V2.Cli/Program.cs` (or a new `AssemblyInfo.cs`).

**Commit:** `fix(export): failed stocks no longer break the export record (F1)`

---

## Phase 2 — Export trust boundary

### F2 — A `Written` result is never checked on disk

**Evidence:** `src/TPNA_V2.Recognition.Isolation/Export/ExportValidator.cs:218-257` checks only
path containment, counts and a bbox interval. No `File.Exists`, no length, no duplicate-path check.
`PartExporter.cs:155-156` sets `PlacedCount = items.Count`, so the count check re-compares the
request with itself.

**Fix** in `ValidateWrittenResult`:
- require `File.Exists(result.Path)` and `new FileInfo(result.Path).Length > 0`;
- collect written paths in a `HashSet<string>(StringComparer.OrdinalIgnoreCase)` passed into the
  per-stock validation and reject a path seen twice;
- replace `PlacedCount != expectedItems` with `PlacedCount < 1 || PlacedCount > expectedItems`
  (it remains a sanity check, not the solid proof — F5 is the proof).

**Tests (`tests/TPNA_V2.Recognition.Isolation.Tests/ExportValidatorFileTests.cs`):**
missing file → violation; zero-byte file → violation; same path twice → violation; a real non-empty
temp file → no violation.

**Commit:** `fix(export): validate that written stocks exist on disk and are unique (F2)`

### F3 — Export never checks the stock length or placement overlap; the length gate is 1 mm against a 1e-6 plan

**Evidence:** `ExportStockDto.StockLengthMm` (`ExportDtos.cs:50`) never reaches
`PartExporter.WriteStock`; `PartExporter.cs:233-238` only compares measured vs planned length with a
1.0 mm gate (0.5 mm warning); nothing compares the placed interval with the stock or with a
neighbour.

**Fix:** add a pure helper, `src/TPNA_V2.Geometry/Export/ExportStationCheck.cs`:
```csharp
public static class ExportStationCheck
{
    public const double EpsilonMm = 1e-6;

    /// <summary>Absolute-station checks against a stock, after measurement.</summary>
    public static string[] Validate(
        IReadOnlyList<(string InstanceId, double StartMm, double MeasuredLengthMm)> items,
        double stockLengthMm)
    {
        var errors = new List<string>();
        var spans = new List<(string Id, double Start, double End)>();
        foreach (var item in items)
        {
            double end = item.StartMm + item.MeasuredLengthMm;
            if (item.StartMm < -EpsilonMm)
                errors.Add($"{item.InstanceId}: start {item.StartMm:F3} mm is before the stock origin");
            if (end > stockLengthMm + EpsilonMm)
                errors.Add($"{item.InstanceId}: ends at {end:F3} mm beyond the {stockLengthMm:F3} mm stock");
            spans.Add((item.InstanceId, item.StartMm, end));
        }
        var ordered = spans.OrderBy(s => s.Start).ToArray();
        for (int i = 1; i < ordered.Length; i++)
            if (ordered[i].Start < ordered[i - 1].End - EpsilonMm)
                errors.Add($"{ordered[i].Id} overlaps {ordered[i - 1].Id} " +
                           $"({ordered[i].Start:F3} < {ordered[i - 1].End:F3})");
        return errors.ToArray();
    }
}
```
`WriteStock(int index, string jobId, string path, IReadOnlyList<ExportPartInput> items, double stockLengthMm)`
calls it with the **measured** spans after framing; any error ⇒ `Failed`, no file. `ExportEntry`
passes `stock.StockLengthMm`.

**Tests (`tests/TPNA_V2.Geometry.IntegrationTests/ExportStationCheckTests.cs`, pure, no CAD):**
exact fit on the last station passes; 0.6 mm of growth that overlaps the next part fails; a part
ending at stock + 0.5 mm fails; two parts touching inside 1e-6 pass.

**Commit:** `fix(export): enforce stock bounds and placement overlap with the plan epsilon (F3)`

### F4 — STEP files are written straight to their final name and survive a failed run

**Evidence:** `PartExporter.cs:131-153` writes `STEPControl_Writer.Write(path)` directly; the only
catch is `IOException`/`UnauthorizedAccessException`, and a native fault leaves a truncated file
under the final name. `out/` also keeps a previous `export.json` (F1 part 3 deletes it at start).

**Fix:** write to `path + ".tmp"`; on success `File.Move(tmp, path, overwrite: true)`; on any
failure delete both the tmp and the final path (`DeleteQuietly` may still swallow, but log to
`Console.Error.WriteLine`). Keep the final `File.Exists` → replace with the readback in F5.

**Tests:** extend the existing export integration test — a stock whose planned length is 5 mm off
(so the item fails) must leave **no** `*.step` and **no** `*.tmp` in the output directory.

**Commit:** `fix(export): write stock STEP files atomically (F4)`

### F5 — The solid-count guarantee is asserted before the write, never on the written file

**Evidence:** `PartExporter.cs:121-145` counts solids on the in-memory compound, writes, then checks
only `File.Exists`. The class doc claims a post-write count.

**Fix:** after `Write`, re-open with the reader that already exists in the build:
```csharp
var reader = new STEPControl_Reader();
if (reader.ReadFile(path) != IFSelect_ReturnStatus.IFSelect_RetDone)
    return Fail(... "written STEP could not be re-read");
reader.TransferRoots();
int readBack = CountSolids(reader.OneShape());
if (readBack != items.Count) { File.Delete(path); return Fail(...); }
```
`CountSolids` = the existing `TopExp_Explorer` counter over `TopAbs_SOLID`.

**Test:** the normal export test still reports `Written` with `SolidCount == 2` (the readback path is
now the source of that number). A forced mismatch has no honest repro — state that in the commit
and the report: implemented, verified only on the normal path.

**Commit:** `fix(export): verify the written STEP by re-reading its solid count (F5)`

---

## Phase 3 — Plan gate

### F6 — One job with zero stocks makes the whole plan unexportable

**Evidence:** `src/TPNA_V2.Cli/PlanDocument.cs:163-164` throws when any job's `stocks` array is
empty. A zero-stock job is a normal outcome (all parts too long → unplaced), and
`ReportWriter` writes `"stocks": []`.

**Fix:** skip empty jobs with a warning (`Console.Error.WriteLine("warning: job '<id>' has no stocks;
skipped")`), keep the plan-level check that at least one job has stocks (line ~93).

**Tests (`tests/TPNA_V2.Cli.Tests/PlanDocumentTests.cs`):** a plan with one populated and one empty
job loads and yields only the populated stocks; a plan where every job is empty still throws.

**Commit:** `fix(plan): skip zero-stock jobs instead of failing the export (F6)`

### F7 — The plan reader never re-checks the usable window, the inter-part gap, or overlap

**Evidence:** `PlanDocument.cs:261-266` (`SettingsDto` has only `strategy`, `format`,
`stockLengthMm`) and `:226-244` (`ReadPlacement` checks only `start >= 0` and
`start + length <= stockLength + 1e-6`). `ReportWriter.cs:129-131` already writes all three gaps.

**Fix:**
- add `StartGapMm`, `InterPartGapMm`, `RightClampDeadzoneMm` (`double?`, default 0) to
  `SettingsDto` and `ExportPlan`;
- in `ReadPlacement`: `start >= StartGapMm - 1e-6`;
  `start + length <= StockLengthMm - RightClampDeadzoneMm + 1e-6`;
- in `ReadJobs`, per stock: reject duplicate `instanceId`; sort by `startMm` and reject
  `start < previousEnd + InterPartGapMm - 1e-6`.

**Tests:** four new `PlanDocumentTests` — start inside the start gap throws; end inside the clamp
throws; overlapping placements throw; a 0.5 mm gap where 3 mm is required throws; the valid fixture
still loads.

**Commit:** `fix(plan): re-check the usable window and inter-part gaps when loading a plan (F7)`

**Deferred (not in this pass):** per-job definition binding. A hand-edited plan can point a 40×40
stock at a 60×40 definition's source path; closing it needs a new `definitionIds` field on every
job in the writer. It is unreachable from `tpna nest` output and costs a schema change — record it
in `HANDBOOK.md` §12 instead.

---

## Phase 4 — Reporting and CLI

### F8 — Review is counted in definitions while every other bucket counts instances; the report says "None." beside unresolved parts

**Evidence:** `PrototypeResult.cs:56` (`TotalReview => Definitions.Count(!PlacementReady)`) vs
`:58` (`TotalBlocked => Blocked.Sum(b => b.Quantity)`); `PrototypeRunner.cs:96-97` adds binding
failures only to `Definitions`; `ReportWriter.cs:29-32, 77-81`. Observed in
`out/sigma/report.md`: header reports 4 review, §3 prints "_None._".

**Fix:**
- add `int TotalPlaced => Jobs.Sum(j => j.Stocks.Sum(s => s.Placements.Length));`
- add `int TotalReviewQuantity => Definitions.Where(d => !d.PlacementReady).Sum(d => d.Quantity);`
- header prints `placed: N`, `unplaced instances: N`, `blocked instances: N`,
  `review instances: N (M definitions not placement-ready)`.
- §3 lists every non-placement-ready definition as `- **<id>** × <qty> — <first failure>`; if there
  are none, keep `_None._`.
- add a test asserting `TotalPlaced + TotalUnplaced + TotalBlocked + TotalReviewQuantity ==
  Σ Definitions.Quantity` for a report containing one placed definition, one unplaced instance and
  one review definition.
- **Disjointness check (verified):** `Blocked` entries today come from definitions whose binding
  succeeded (`PlacementReady == true` — grouping reviews), while review-quantity definitions are
  `PlacementReady == false`, so the two sets do not overlap. Assert the sum; if a future change makes
  a blocked definition non-ready, subtract blocked ids before summing.

**Commit:** `fix(report): reconcile review quantities with the cutting list (F8)`

### F9 — Multi-line worker text breaks the Markdown tables

**Evidence:** `ReportWriter.cs:204` escapes only `|`; `out/pipe-p3/report.md:13-20` shows raw
stderr lines terminating a table row.

**Fix:** `Escape` normalises newlines before escaping:
```csharp
private static string Escape(string value) =>
    value.Replace("\r\n", "\n", StringComparison.Ordinal)
         .Replace("\n", "<br>", StringComparison.Ordinal)
         .Replace("|", "\\|", StringComparison.Ordinal);
```
**Test:** a definition failure containing `"line1\nline2|pipe"` produces one table row containing
`line1<br>line2\|pipe`.

**Commit:** `fix(report): keep multi-line failures inside their table cell (F9)`

### F10 — `tpna nest --help` is a usage error

**Evidence:** `Program.cs:8-12` (`KnownOptions` has no `--help`) and `:16` (help handled only when
it is `args[0]`). `export --help` works.

**Fix:** after the command word, if any remaining argument is `-h`/`--help`, print the matching usage
block and return 0. Do it in `Main` before dispatching to the parser. `Main` is currently
`private static async Task<int>` — change it to `internal static` (no behaviour change) so the test
can call it; do not use reflection.

**Tests:** `InternalsVisibleTo` already added in F1 — `Program.Main(new[]{"nest","--help"})` returns
0 and writes the nest usage; `new[]{"export","--help"}` likewise; `new[]{"nest","--bogus"}` still
returns 2.

**Commit:** `fix(cli): accept --help after the subcommand (F10)`

### F11 — Run settings are validated only after the whole recognition batch

**Evidence:** `PrototypeRunner.cs:31-49` — `RecognizeBatchAsync` at `:37-38` runs before
`JobSettings` is constructed at `:44-49`. `--stock 0` therefore burns the full recognition run
(~4 min on SQ) before failing.

**Fix:** construct and validate `JobSettings` at the top of `RunAsync`, before resolving files or
calling the recognizer. No behaviour change otherwise.

**Test:** call `PrototypeRunner.RunAsync(new PrototypeOptions(partsDirectory: "<does-not-exist>",
cuttingListPath: "<does-not-exist>", stockLengthMm: 0, …), ct)` and assert the thrown/returned error
names the **stock length**, not the missing cutting list or parts directory — that ordering is the
proof. Build the options with the other members at any valid values; `WorkerPath` may point at a
non-existent file because the settings check must run before any worker resolution.

**Commit:** `fix(cli): reject invalid run settings before recognition (F11)`

### F12 — The plan validator never ties the nominal transform to the station

**Evidence:** `NestPlanValidator.cs:104-130` checks orthonormality and `det > 0` only;
`PlacementTransform.cs:14-19` defines the nominal transform as identity + `Tx = start`.

**Fix:** in `ValidateTransform`, require `Math.Abs(t.TxMm - placement.StartXMm) <= 1e-6` and
`Math.Abs(t.TyMm) <= 1e-6 && Math.Abs(t.TzMm) <= 1e-6`, adding a violation naming both values.
Update any test that constructs `RigidTransform3D.Identity` for a non-zero station to use
`PlacementTransform.StockFrame(start)`.

**Tests:** `NestPlanValidatorTests` gains one case: identity transform with start 3000 → violation;
`PlacementTransform.StockFrame(3000)` → no violation.

**Commit:** `fix(domain): require the nominal placement transform to match its station (F12)`

---

## Out of scope (recorded, not fixed here)

- **Handedness / axial mirroring** — needs a product decision about Left/Right cut ends; belongs in
  the next feature slice, not a defect pass.
- **Kerf / cut-plane mating** — feature, unchanged.
- **Shared process harness** (`IsolatedExporter` vs `IsolatedPartRecognizer`) — a refactor with no
  behavioural defect; do it when a third child is added.
- **Lexical-only path containment** (`ExportValidator.IsInsideDirectory`) — only reachable by our
  own worker misbehaving; revisit when the worker is not ours.
- **Per-job definition binding** — see F7 deferred note.

## Final gate

```bash
dotnet build TPNA_V2.sln -c Release
dotnet test tests/TPNA_V2.Domain.Tests -c Release
dotnet test tests/TPNA_V2.Cli.Tests -c Release
dotnet test tests/TPNA_V2.Recognition.Isolation.Tests -c Release
dotnet test tests/TPNA_V2.Geometry.IntegrationTests -c Release --filter "FullyQualifiedName~Export"
```

Expected: build 0 errors; Domain 111 + F12 (≈112); CLI 12 + F1 (3) + F6 (2) + F7 (5) + F8 (1) +
F9 (1) + F10 (3) + F11 (1) (≈28); Isolation 59 + F2 (4) (≈63); export integration 1 + F4/F5
cases. Then re-run the real export on `out/sq/plan.json` (regenerate it) and confirm
`stocks=4 written=4 failed=0`, and a deliberately failed stock exits **1** with a reason and a valid
`export.json`.

## Report format

Per item: `item → status (fixed / skipped+reason) → commit → files touched → tests before/after`.
Flag anything not verified by execution.
