# Sub-plan — Job Setup Phase 2: the `--preview` worker verb

Parent brief: `.hermes/plans/briefs/jobsetup-p2.md` (read in full).
Parent plan: `.hermes/plans/2026-11-22_110700-job-setup-import-dialog.md` §Phase 2.
Branch `feat/occtsharp`, HEAD `8a8f82b` (brief was written at `295373b`; that commit only added a
docs file, so all `src/` line numbers below are the current ones).

---

## 0. What the brief gets wrong (measured against source, not opinion)

| Brief claim | Reality | Evidence |
|---|---|---|
| "`PartExporter.cs:952 BuildMeshBodies`, … `:945-948`" | `BuildMeshBodies` is at **`:960`**; the two deflection constants are at **`:946`** and **`:949`** | read of `src/TPNA_V2.Geometry/Export/PartExporter.cs` |
| Parent plan §Phase 2: "new `Recognition.Isolation/Export/PartPreviewEntry.cs`" | **Cannot live there.** `TPNA_V2.Recognition.Isolation.csproj` references `TPNA_V2.Domain` only — no `PackageReference`, no Geometry, no OCCT — while the analogous export verb entry (`ExportEntry.cs`) lives in `TPNA_V2.Recognition.Worker`. An entry that tessellates must sit where OCCT is. | `src/TPNA_V2.Recognition.Isolation/TPNA_V2.Recognition.Isolation.csproj`; `src/TPNA_V2.Recognition.Worker/ExportEntry.cs` |
| "the U fixture's IGES twins are refused by recognition … report that as UNVERIFIED for IGES" | True for **recognition**, but `--preview` never runs the section/recognition path at all (import → rotate → mesh). The IGES twin may therefore preview **fine**. Reported as a measurement, not forced either way. | `CadImporter.TryImport` + `Shape.CreateMesh` need no section; `PartRecognizer.Observe` is the only caller of the contour classifier |

Nothing else in the brief contradicts the source.

---

## 1. Files

### Added

| File | Purpose | OCCT? |
|---|---|---|
| `src/TPNA_V2.Geometry/Export/PartPreviewMesher.cs` | Mesh ONE source part: import → axis → rotate/centre → `CreateMesh`. Returns `PreviewBodyMesh` or a named reason. | yes |
| `src/TPNA_V2.Recognition.Worker/PartPreviewEntry.cs` | The `--preview` verb: arg checks, payload assembly, atomic write, exit codes, stderr naming. | via Geometry only |
| `src/TPNA_V2.Recognition.Isolation/Export/IsolatedPartPreviewer.cs` | Parent-facing launcher (mirrors `IsolatedExporter`): spawn, drain, timeout, read+validate payload, return `PartPreviewOutcome`. | **no** — consumes JSON only |
| `tests/TPNA_V2.Geometry.IntegrationTests/PartPreviewWorkerRealTests.cs` | Real-worker tests 1–4 + cross-check + IGES observation. | no (launches the worker) |

### Changed (minimal, additive)

| File | Change | Risk |
|---|---|---|
| `src/TPNA_V2.Recognition.Worker/Program.cs` | Third verb branch **before** the `--request` arm, exactly as `--export` is branched. | `--request`/`--export` untouched (their branches are byte-identical) |
| `src/TPNA_V2.Recognition.Isolation/Export/PreviewMeshDtos.cs` | Add **one optional** field: `string Frame` on `PreviewMeshFile`, default `"stock"`; `PreviewMeshFormat.StockFrame`/`PartFrame` constants; `Validate` accepts both. | existing payloads omit it → deserialize as `"stock"`; export preview unchanged |

**No change to `PartExporter.cs`.** Its private `ToShapeTransform` matrix decomposition is not needed:
the preview rotation is built directly as axis+angle (see §2).

### Not created
`PartPreviewEntry.cs` in `Recognition.Isolation` (impossible, §0). `PreviewMeshDtos` gets no new
*reader* — the desktop already has `PreviewMeshJson.Parse`.

---

## 2. The wire contract

```
TPNA_V2.Recognition.Worker.exe --preview <one-part-file> --response <out.json>
```

`--response` names a file that, on success, **IS a `PreviewMeshFile`** — the exact JSON
`PreviewMeshJson.Serialize` writes, so `PreviewMeshJson.Parse` on the desktop accepts it with zero
new parsing code. No envelope, no second format.

### Success payload (one synthetic "stock" entry that is NOT a stock)

```jsonc
{
  "schema": 1, "kind": "tpna-preview-mesh", "unit": "mm",
  "axis": "x", "up": "z", "handedness": "right",
  "frame": "part",                      // NEW optional field; omitted payloads mean "stock"
  "stocks": [{
    "jobId":  "<source file stem>",
    "index":  1,
    "file":   "<source file name>",
    "lengthMm": <measured span, mm>,
    "bodies": [{ "instanceId": "<stem>", "partId": "<stem>", "colourKey": 0,
                 "startMm": <Xmin>, "lengthMm": <measured span>,
                 "vertices": [...], "indices": [...] }]
  }]
}
```

`PreviewStockMesh` is reused as the transport because it is the type `PreviewMeshJson` already reads;
its `LengthMm` carries the **measured span** so the 2D capacity bar of a future caller shows no
fiction (used == length, remnant 0) and the `frame:"part"` discriminator says all of it is a part,
not a bar.

### Frame (the decision, and why)

**Part-local, millimetres, right-handed:**
1. the recognised part axis (`SolidMeasurement.DetectAxis`) maps to **+X**, so X is the part's long
   direction by construction;
2. a deterministic roll about X puts the **wider** of the two section extents on **+Z**;
3. the body is translated so its **X station midpoint is 0** and its **Y and Z extents are centred
   on 0** — i.e. the part spans `-L/2 … +L/2` and sits on the origin.

Why this and not the stock frame:
- The part is **un-placed**: there is no stock, no station, no start clearance and no remnant. Saying
  `frame:"part"` keeps a future caller from drawing a capacity track and an envelope around a bar
  that does not exist — this project's recurring failure is a plausible picture that lies.
- Why not reuse `StockFrameBuilder`? It needs `ProfileAngleDeg`, i.e. a measured **section**, which on
  a channel/angle only comes from `ContourSectionReader` (~116 ms measured) or `OpenProfileFacingRule`.
  That would make preview depend on **recognition**, so a part recognition legitimately refuses (the U
  IGES twins) could not be previewed although its geometry is perfectly meshable. Preview's job is
  "draw this file", not "bless this part".
- Why centre on the origin rather than keep authored coordinates? A SolidWorks export can sit tens of
  metres from the origin; a camera that has to fit an arbitrary offset is a per-caller problem this
  frame removes for free. Centring is explicit licence in the brief.
- Why the roll? Without it the roll about X is whatever `SectionBasis`'s `Orthonormal` happens to
  produce, so the same channel could read web-down on one file and web-up on the next. Wide-face-up is
  the PRD's placement convention (`StockFrameBuilder` remarks), so the preview reads like the bar view.
  This is **not** the stock thin-direction rule and the comment says so.

### Failure

- **No payload is written.** Any pre-existing file at the response path is **deleted** first, so a
  caller can never read a previous part's mesh under this part's name.
- `stderr` carries `preview failed: <named reason>` — a sentence, not a code.
- Exit codes: `0` meshed; `2` usage/contract (missing args, file missing, unsupported extension) —
  the meaning `--request`/`--export` already give 2; **`3` the part could not be tessellated** (import
  failed, degenerate span, `CreateMesh` threw or produced 0 triangles). A distinct code so the parent
  can tell "your file is junk" from "our previewer broke"; it is additive and touches no existing verb.
- **Never an empty mesh.** `PreviewMeshJson.Validate` already rejects `Stocks.Length == 0` and a body
  with no indices, so an empty payload could not be parsed as valid anyway; the mesher refuses before
  writing, so the failure mode "blank panel that looks like a fine part" cannot arise.

---

## 3. RED tests (observed failing before the production change)

`tests/TPNA_V2.Geometry.IntegrationTests/PartPreviewWorkerRealTests.cs`:

| # | Test | Asserts |
|---|---|---|
| R1 | `The_worker_previews_the_real_channel_fixture_as_a_parseable_mesh` | exit 0; `PreviewMeshJson.Parse` accepts the file; `BodyCount == 1`; `TriangleCount > 0`; every vertex finite |
| R2 | `The_preview_mesh_extent_agrees_with_the_recognised_length` | X extent of the mesh vs `PartRecognitionResult.LengthMm` from the real `--request` path on the same file, **tolerance 1.0 mm** (= the exporter's own `LengthHardToleranceMm`); also `|Xmin + Xmax| <= 1.0` (centred) and `frame == "part"` |
| R3 | `An_unmeshable_file_returns_a_named_reason_and_no_payload` | junk file written to `out/`; exit code `3`; stderr contains `preview failed:` and a reason; **no response file exists**; a stale response file placed beforehand is gone |
| R4 | `The_parent_launcher_returns_a_named_failure_rather_than_an_empty_mesh` | `IsolatedPartPreviewer.PreviewAsync` on the junk file → `IsAvailable == false`, `Reason` non-empty and contains the worker's sentence |
| R5 | `The_preview_of_the_IGES_twin_is_reported_honestly` | IGES twin: either a valid mesh whose extent agrees within 1.0 mm, **or** a named failure — never an empty payload. (Expected: succeeds; reported either way, §7) |
| R6 | `The_parent_launcher_returns_the_real_fixture_mesh` | `IsolatedPartPreviewer` on the real STEP → `IsAvailable`, `TriangleCount > 0` — the wiring test for the parent half |

R2 is the one that stops "a mesh of the wrong solid": a triangle count passes for any solid.

## 4. Mutations

| # | Mutation | Expected catcher |
|---|---|---|
| M1 | `PartPreviewMesher`: force the produced body's `Vertices`/`Indices` to empty arrays (the "empty mesh" mutation the brief names) | R1 (`TriangleCount > 0`) — and, if it still writes, `PreviewMeshJson.Parse` rejects it, so R1 fails at the parse assertion too |
| M2 | **Wiring**: `PartPreviewEntry` never calls `PartPreviewMesher` — publish a hand-built empty `PreviewMeshFile` with one body of zero triangles | R1/R6 red; proves the entry point is live |
| M3 | `PartPreviewMesher`: skip the axis rotation (mesh the authored orientation) | R2 red (X extent ≠ recognised length for a part not authored along X; if the fixture happens to be X-aligned, R2's centring assertion `|Xmin+Xmax| ≤ 1` still catches a missing translation) |
| M4 | `PreviewMeshJson.Validate`: accept `Stocks.Length == 0` | R1's parse step would then swallow an empty payload — R1 red via `BodyCount == 1` |

Each mutation is applied alone, the affected test re-run, the `Failed! - Failed: N, Passed: M` line
recorded, then reverted with `git checkout`/patch-undo and the green run re-confirmed.

## 5. Definition of done

- [ ] Sub-plan on disk (this file) before any `src/`/`tests/` edit — **done**
- [ ] RED observed and recorded verbatim for R1–R6
- [ ] GREEN: `Failed: 0` for `TPNA_V2.Geometry.IntegrationTests` (the whole suite, not just the new file), and no regression in `TPNA_V2.Recognition.Isolation.Tests` / `TPNA_V2.Geometry.ImportTests`
- [ ] `--request` and `--export` behaviour unchanged: the export real-worker tests still pass, and `git diff` touches neither branch in `Program.cs`
- [ ] M1–M4 each observed red with the exact line, then reverted
- [ ] Worker **rebuilt** (`Geometry.dll` copied into the worker output) before every measurement
- [ ] Per-part wall clock measured cold and warm, recommendation stated
- [ ] IGES reported as measured, or UNVERIFIED
- [ ] Explicit-path staging, **no commit**

## 6. Method notes (the traps this project already paid for)

- Rebuild `TPNA_V2.Recognition.Worker` before measuring — it carries its own copy of
  `TPNA_V2.Geometry.dll`; a stale copy once produced a phantom 348 s scan.
- Long test output redirected to `out/*.log`; never piped through `grep`/`tail`.
- No whole-solution build while a worker runs.
- `TestFiles/` read-only; junk files land in `out/preview-junk/`.
- The pre-existing red `IsolatedWorkerRealTests.ProseJunkStepIsHandledInsideTheChildProcessOnly` is
  out of scope; it will be named, not fixed.

## 7. Findings filled in by measurement

| Question | Answer |
|---|---|
| Per-part wall clock | **cold 270 ms, warm 261–268 ms (mean 265)**, own process each time. Startup floor 51 ms, so CAD work ≈ **214 ms/part**. Batch of 8: **260 ms/part serial**, **79 ms/part at 4-way**, **50 ms/part at 8-way**. |
| Batch or lazy? | **Batch is fine.** 265 ms serial is under the 0.3 s threshold; with 4-way concurrency it is 79 ms/part. Recommendation: preview in batch, 4 workers, no lazy gate. |
| Mesh X extent vs recognised length | **860.000 mm both** — deviation 0.000 mm, against a 1.0 mm tolerance. |
| IGES twin | **PREVIEWS SUCCESSFULLY** — 628 triangles, 860.000 mm, exit 0. The brief's expectation ("refused, mark UNVERIFIED") is wrong *for preview*: recognition refuses the U IGES twins, but preview never runs the section readers. Not UNVERIFIED — measured. |
| **Roll defect found and fixed** | My first implementation put the WIDE face vertical (Z = 80). The export puts the THIN one vertical (Z = 45), per `StockFrameBuilder`'s PRD rule. Caught by cross-checking preview against the export mesh for the same part: identical signed volume (884508.76 mm³, 0.000 % apart) but Z extent 80 vs 45. Fixed; test `The_preview_roll_matches_the_export_frame_for_the_same_part` pins it, and mutation M5 reproduces the bug (`Actual: 45`, `Range: (79 - 81)`). |

## 8. Final gate numbers

| Suite | Result |
|---|---|
| `TPNA_V2.Geometry.IntegrationTests` (incl. the 9 new preview tests) | `Failed: 1, Passed: 123, Total: 124` — the one red is `IsolatedWorkerRealTests.ProseJunkStepIsHandledInsideTheChildProcessOnly` (pre-existing, `WorkerCrashed` expected / `LoadFailed` actual) |
| `TPNA_V2.Geometry.ImportTests` | `Failed: 0, Passed: 118` |
| `TPNA_V2.Desktop.Tests` | `Failed: 0, Passed: 81` (3 new `frame` tests) |
| `TPNA_V2.Recognition.Isolation.Tests` | `Failed: 0, Passed: 90` |
| `TPNA_V2.Domain.Tests` | `Failed: 0, Passed: 246` |
| `TPNA_V2.Cli.Tests` | `Failed: 0, Passed: 123` |
| Solution build | `0 Error(s), 33 Warning(s)`, **none** in any added/changed file (baseline 30–32 in test sources) |

Mutations: M1 (empty body via the frame guard) → 3 red; M1b (body of zero triangles still written) → 3 red, caught twice (mesher guard + entry read-back); M2 (wiring — entry never calls the mesher) → 4 red; M3 (skip the axis rotation) → 3 red via the extent cross-check; M4 (stale payload not deleted) → 1 red; M5 (inverted roll, the bug I actually shipped) → 1 red; M6 (`Frame` default flipped to `part`) → 1 red.
