# Sub-plan — 3D preview of the nest result (F)

**Author:** preview-3d subagent, 2026-11-15. **Branch:** `feat/occtsharp` at `0550d0c`.
**Brief:** `.hermes/plans/briefs/preview-3d.md` (read; TODO.md §F is the same text with the reasoning).
**Status:** plan written before any edit, per the standing rule.

---

## 1. What exists today (measured, not assumed)

| Fact | Evidence |
|---|---|
| No 3D in the desktop | `grep -rn "Viewport3D\|Model3D\|MeshGeometry3D\|PerspectiveCamera\|HelixToolkit" src/TPNA_V2.Desktop` → no hits |
| Desktop has zero `PackageReference` | `src/TPNA_V2.Desktop/TPNA_V2.Desktop.csproj` — one `ProjectReference` (Application) |
| Desktop never references Geometry/OCCT | same csproj; Application → Domain + Recognition.Isolation only |
| 2D palette is **one** part colour `#4F7CAC` + cut red `#C62828` | `Controls/StockBarItem.cs:32`, `Views/ResultsView.xaml:63,83`, `Controls/StockBar.xaml:86` |
| OCCT tessellation is already available in the child | `Shape.CreateMesh(double deflection, double angle) → MeshSnapshot { Vertices(IReadOnlyList<MeshVertex X,Y,Z,NormalX/Y/Z>), Indices(IReadOnlyList<int>), TriangleCount }` — verified by reflection probe against `OcctSharp 8.0.1-preview.85` |
| The mesh is a triangle soup | probe: `P3-40x40x4 x 4.step` → 356 triangles, 1068 vertices, `Indices` = `0,1,2,3,…`; `TriangleCount*3 == Vertices.Count == Indices.Count` |
| `CreateMesh` honours the shape's location | probe: translate the solid by (1000,5000,0) → node X range moves from `-20..20` to `980..1020`. So meshing the **placed** shape gives stock-local mm directly |
| Triangle cost is small | probe at deflection 0.5 mm / 0.35 rad: 320–392 triangles per 40×40×4 fixture, 2–3 ms each |
| `Viewport3D` renders through `RenderTargetBitmap` | probe: 400×300 offscreen render of one triangle → 23 014 non-white pixels, colour read back as the palette blue-grey. This is what makes `--selftest` and the render test possible |

Baseline suites (measured this session, `out/preview-baseline-*.log`, generated before any edit):

| Suite | Result |
|---|---|
| TPNA_V2.Desktop.Tests | **48 passed** |
| TPNA_V2.Cli.Tests | 116 passed (first run failed only because the worker was not built; passes after `dotnet build TPNA_V2.sln`) |
| TPNA_V2.Domain.Tests | 188 passed |
| TPNA_V2.Recognition.Isolation.Tests | 68 passed |
| TPNA_V2.Geometry.ImportTests | 76 passed (31 s) |
| **cumulative, excluding Geometry.IntegrationTests** | **496 passed, 0 failed** |

---

## 2. Architecture (forced by the two hard constraints)

```
worker (has OCCT)                                 desktop (has WPF, no OCCT)
PartExporter.WriteStock(..., emitMesh: true)      PreviewViewModel.Refresh()
  └ per placed body: shape.CreateMesh()             └ PreviewMeshJson.Read(<out>/preview.json)
      → PreviewBodyMesh (floats + ints)                 → PreviewSceneBuilder (floats → scene)
  └ worker writes <out>/preview.json atomically          → NestViewport (MeshGeometry3D only)
```

* The desktop's only input is JSON of numbers. It never opens a STEP file, never sees a `Shape`.
* The flag travels on the existing export wire (`ExportRequest.EmitPreviewMesh`), because the worker
  has no settings file. Default **false**, so `--smoke`, the bench and every existing job pay nothing.
* `ExportService` deletes a stale `preview.json` before the exchange, exactly as it already deletes a
  stale `export.json` (`ExportService.cs:43`), so a failed export can never leave an old mesh behind
  claiming to be this run's.

### Deviation from the brief's file ownership (stated up front)

The brief suggests `src/TPNA_V2.Application/PreviewMesh.cs`. The DTOs cannot live there: the
**child** produces them and `TPNA_V2.Geometry` does not reference `TPNA_V2.Application`
(Geometry → Domain + Recognition.Isolation). `TPNA_V2.Recognition.Isolation` is the only assembly
both halves already share, and it is OCCT-free by its own dependency rule. So:

* DTOs + serializer → `src/TPNA_V2.Recognition.Isolation/Export/PreviewMeshDtos.cs`
* the host-free palette + the synthetic scene → `src/TPNA_V2.Application/PreviewPalette.cs`,
  `PreviewMeshSynthetic.cs` (Application is what the desktop sees).

Everything else follows the brief's ownership list.

## 3. Payload schema (`preview.json`, schema 1)

Written by the worker into the export's output directory, compact JSON, UTF-8 no BOM, atomically
(`.tmp` + `File.Move`), best-effort (a preview failure never fails a STEP deliverable).

```jsonc
{
  "schema": 1,
  "kind": "tpna-preview-mesh",
  "unit": "mm",
  "axis": "x",                 // stations run along +X; the section is centred on Y = 0, Z = 0
  "up": "z",                   // camera up in the source CAD frame
  "handedness": "right",
  "stocks": [
    {
      "jobId": "40x40x4",
      "index": 1,
      "file": "40x40x4_001.step",
      "lengthMm": 6000.0,
      "bodies": [
        {
          "instanceId": "P3-40x40x4 x 4#1",
          "partId": "P3-40x40x4",
          "colourKey": 0,                       // index into PreviewPalette (the 2D table)
          "startMm": 1200.0,
          "lengthMm": 1320.0,
          "vertices": [x,y,z, x,y,z, ...],      // STOCK-LOCAL mm, 3 consecutive = 1 triangle
          "indices":  [0,1,2, 3,4,5, ...]       // triangle list into vertices
        }
      ]
    }
  ]
}
```

Rules the loader enforces (and reports as the honest message, never an exception):
`schema == 1`, `axis == "x"`, `unit == "mm"`, at least one stock, at least one body per stock,
`vertices.Length % 3 == 0`, `indices.Length % 3 == 0`, every index in `[0, vertexCount)`,
all coordinates finite. Vertex coordinates are written rounded to **2 decimals** (0.01 mm, twenty
times finer than the 0.5 mm display deflection), which is also what makes the payload small.

Not in the payload, on purpose: shared cuts (the desktop already knows them exactly — the same
`PlacedRow.CommonCutPartnerId` the 2D bar draws — so 2D and 3D cannot disagree), section extents
(derived from the vertices), normals (WPF derives flat normals from an unshared triangle soup).

## 4. v1 view scope

One stock at a time, selected from a list; orbit (left-drag), zoom (wheel), Reset; translucent stock
envelope (6 faces, 10 % opacity) plus 12 thin edge bars so the remnant reads as an empty end;
shared cuts as `#C62828` slabs at the same stations the 2D bars mark; parts in the 2D palette colour;
legend `part id → swatch`; stats line `bodies · triangles · loaded in N ms`; honest
`3D preview unavailable for this export` when the payload is absent, corrupt, stale or empty.
Out of scope exactly as the brief lists: no CSG cut animation, no picking, no section planes, no
nesting animation, no shaders, no GPU tessellation, no shadows, no measurement tools.

## 5. Exact changes (file : anchor)

### New

1. `src/TPNA_V2.Recognition.Isolation/Export/PreviewMeshDtos.cs`
   `PreviewMeshFile`, `PreviewStockMesh`, `PreviewBodyMesh`, `PreviewMeshFormat`
   (`FileName="preview.json"`, `Schema=1`, `Axis="x"`, `Unit="mm"`, `Kind="tpna-preview-mesh"`),
   `PreviewMeshJson` (`Serialize`, `WriteAtomic`, `Read` → `PreviewMeshLoad`),
   `PreviewMeshLoad { File?, IsAvailable, Message }` with
   `Message = "3D preview unavailable for this export"` (+ a parenthetical reason).
2. `src/TPNA_V2.Application/PreviewPalette.cs`
   `PartArgb = 0xFF4F7CAC` (the 2D bar fill), `CutArgb = 0xFFC62828`, `WasteArgb = 0xFFECEFF1`,
   `TrackArgb = 0xFFDDE3E8`, `PaletteSize = 1`, `ColourKeyFor(partId) => 0`.
3. `src/TPNA_V2.Application/PreviewMeshSynthetic.cs` — the in-code scene `--selftest` draws:
   a 120 mm box (12 tri) + two 40×40×4 square tubes (32 tri each: 8 side quads + 4 quads per end
   annulus) on a 600 mm stock, one shared cut at 300 mm. **76 triangles, 3 bodies.** Deterministic,
   no CAD, no file.
4. `src/TPNA_V2.Desktop/ViewModels/PreviewViewModel.cs`
   `PreviewSceneView` (stock length, section half-extents, bodies with `float[]`/`int[]`, cut
   stations, totals), `PreviewSceneBuilder.Build(PreviewStockMesh, IReadOnlyList<double>)` (pure),
   `PreviewStockOption`, `PreviewLegendItem`, `PreviewViewModel` with
   `Refresh()`, `Stocks`, `SelectedStock`, `Scene`, `HasScene`, `UnavailableMessage`, `Legend`,
   `Stats`, `ResetViewRequested`, `ReloadCommand`.
5. `src/TPNA_V2.Desktop/Controls/NestViewport.cs` — `Grid` subclass holding one `Viewport3D`;
   `Scene` DP; `BodyCount`/`CutCount`/`TriangleCount` invariants; orbit/zoom/reset; ambient + two
   directional lights; palette materials; translucent stock envelope; `#C62828` cut slabs.
6. `src/TPNA_V2.Desktop/Views/PreviewView.xaml` + `.cs` — layout only, `Scene="{Binding Scene}"`.
7. `tests/TPNA_V2.Desktop.Tests/PreviewViewModelTests.cs`, `PreviewViewRenderTests.cs`,
   `PreviewPaletteTests.cs`.

### Touched

| File | Change at | Why |
|---|---|---|
| `src/TPNA_V2.Geometry/Export/PartExporter.cs` | `WriteStock` signature `:131` (+ optional `bool emitMesh = false`); after the STEP proof `:242` build `PreviewBodyMesh` per `outcomes[i].Shape`; `ExportStockOutcome` `:35` gains `ImmutableArray<PreviewBodyMesh> MeshBodies`; `Fail()` `:721` passes empty | mesh emission beside the STEP write, in the process that owns the shape |
| `src/TPNA_V2.Recognition.Worker/ExportEntry.cs` | `RunStocks` `:86-120`: pass `request.EmitPreviewMesh`, collect bodies, one atomic `preview.json` write after the loop | the worker is the only writer of the payload |
| `src/TPNA_V2.Recognition.Isolation/Export/ExportDtos.cs` | `ProtocolVersion` `:17` → `tpna-export-v2`; `ExportRequest` `:43` + `bool EmitPreviewMesh` (last, defaulted) | the flag has to cross the process boundary |
| `src/TPNA_V2.Application/ExportService.cs` | `RunAsync` `:34` + `bool emitPreviewMesh = false`; `DeleteStaleRecord` `:43` also deletes `PreviewMeshFormat.FileName`; `BuildRequest` `:69` sets it; `PreviewFileName` const | staleness + flag plumbing |
| `src/TPNA_V2.Application/AppSettings.cs` | record `:30-43` + `bool PreviewMesh = false` (last); `Equals` `:76`; `GetHashCode` `:92` | persisted flag, off by default |
| `src/TPNA_V2.Cli/ExportCommand.cs` | `KnownOptions` `:22`, switch parse, usage text, pass through | measurement route + a shop's CLI route |
| `src/TPNA_V2.Desktop/ViewModels/SetupViewModel.cs` | `AllowCommonCuts` `:235`, `Snapshot` `:430` | the checkbox |
| `src/TPNA_V2.Desktop/Views/SetupView.xaml` | new row 11 after `:163` | the checkbox |
| `src/TPNA_V2.Desktop/SelfTest.cs` | `Run` `:32-97`, fixture `:160` | fifth screen from the synthetic mesh |
| `src/TPNA_V2.Desktop/ShellViewModel.cs` | ctor `:34-43`, `OnRunCompleted` `:97`, export delegate `:140`, `CreateExport` `:153` | nav + flag + refresh after export |
| `src/TPNA_V2.Desktop/MainWindow.xaml` | templates `:14-25`, buttons `:57-65` | Preview screen |
| `src/TPNA_V2.Desktop/Controls/StockBarItem.cs` | `PartFill` `:32` | read the shared palette instead of a private literal |
| `src/TPNA_V2.Desktop/ViewModels/ExportViewModel.cs` | `Apply` `:148` + `Exported` event | preview reloads when an export lands |
| `TODO.md` | §F | tick + measured numbers |

**Never touched:** anything in `src/TPNA_V2.Domain/`, `TestFiles/`, `TPNA_V2.Desktop.csproj`
(no `PackageReference` may appear), `SmokeRun.cs` (`--smoke`'s 7-argument contract and its cost stay
exactly as they are).

## 6. RED tests, with the literal expectations

Written before the code they test; each line is the assertion that must fail first.

| # | Test | Literal expectation |
|---|---|---|
| 1 | `PreviewMeshJson_Builds_and_reloads_a_stock_of_three_triangles` | `Schema == 1`, `Axis == "x"`, `Unit == "mm"`, `Stocks.Length == 1`, `Vertices.Length == 9`, `Indices.Length == 9`, `TriangleCount == 3` |
| 2 | `PreviewMeshJson_rounds_vertices_to_two_decimals` | written `12.977939563284068` → reloaded `12.98` |
| 3 | `PreviewMeshJson_rejects_an_index_outside_the_vertex_list` | `IsAvailable == false`, `Message` starts `"3D preview unavailable for this export"`, does not throw |
| 4 | `PreviewMeshJson_reports_the_honest_message_for_a_missing_file` | `IsAvailable == false`, same message |
| 5 | `PreviewMeshJson_rejects_a_payload_from_an_unknown_schema` | `schema = 2` → unavailable, message contains `"schema"` |
| 6 | `Preview_view_model_loads_the_payload_file_into_the_scene` (SEAM) | `Scene.Bodies.Length == 2`, `Scene.TotalTriangles == 3`, `HasScene`, `UnavailableMessage == ""` |
| 7 | `Preview_view_model_reports_unavailable_rather_than_a_blank_scene` | `Scene is null`, `HasScene == false`, `UnavailableMessage == "3D preview unavailable for this export"` |
| 8 | `Preview_view_model_marks_the_same_cut_stations_as_the_2d_bar` | `Scene.SharedCutsXmm` sequence-equal `[1000.0]` for the fixture whose shared cut starts at 1000 mm |
| 9 | `Preview_view_model_selects_a_stock_and_rebuilds_the_scene` | stock 2 of 2 → `Scene.Bodies.Length == 1` |
| 10 | `Preview_palette_part_colour_is_the_2d_bar_fill` | `((SolidColorBrush)StockBarItem.PartFill).Color == Color.FromArgb(0xFF,0x4F,0x7C,0xAC)` |
| 11 | `Preview_palette_cut_colour_is_the_2d_bars_red` | `PreviewPalette.CutArgb == unchecked((int)0xFFC62828)` |
| 12 | `Preview_view_renders_the_payload_bodies_onto_the_viewport` (SEAM, offscreen) | `NestViewport.BodyCount == 3`, `TriangleCount == 76`, `CutCount == 1`, non-white pixels > 5000 |
| 13 | `Preview_view_shows_the_unavailable_message_and_no_bodies` | `BodyCount == 0`, the message text is in the visual tree, non-white > 0 (the message itself is drawn) |

## 7. Mutation proof (the HD-1 lesson)

After green, mutate and require RED, then restore:

* **M1** — in `PreviewViewModel.Refresh()`, replace `Scene = PreviewSceneBuilder.Build(...)` with
  `Scene = null;`. Required: test 6 and test 12 fail (scene empty → no bodies, viewport blank).
* **M2** — in `PreviewView.xaml`, delete `Scene="{Binding Scene}"` from the `NestViewport`. Required:
  test 12 fails (payload loaded, nothing drawn) while tests 6 stays green — proving the render test
  covers the view seam the view-model test cannot see.
* **M3** — in `ExportService.BuildRequest`, hard-code `EmitPreviewMesh: false`. Required: the new
  `ExportRequest` test fails. (The worker/desktop seam is also exercised for real by the 19-part
  measurement run in §9: a `preview.json` of ~0 bytes would fail the measurement.)

## 8. `--selftest` contract extension

`SelfTest.Run` renders a **fifth** screen, `PreviewView` over `PreviewMeshSynthetic.Create()`:
`selftest: PASS` additionally requires `preview.png` non-blank **and**
`preview-bodies: 3 (expected 3)`, `preview-shared-cuts: 1 (expected 1)` **and** `preview-triangles: 76 (expected 76)` — printed whether it
passes or not. Existing lines (`results-stock-bars: 4`, `results-part-rects: 19`,
`results-track-rects: 4`, `results-shared-cut-marks: 1`) are unchanged.

## 9. Measurement plan (deliverable 5 — real numbers, not estimates)

1. `tpna nest --parts TestFiles/40x40x4SquareTubeWorkbenchChasisParts/naming/STEP
   --cutting-list ".../naming/PartTable 40x40x4.csv" --stock 6000 --common-cuts true --kerf 4
   --out out/preview-sq` (the same arguments the SQ acceptance run uses).
2. `tpna export --plan out/preview-sq/plan.json --out out/preview-sq --preview-mesh`.
3. Report, from the file itself: bytes of `preview.json`, stock count, body count, total triangles
   (sum of `indices.Length/3`), and the desktop's load time (measured by the view model's own
   `LoadMilliseconds`, printed by `--selftest`-adjacent probe or a one-off measurement test).

## 10. Risks

| Risk | Mitigation |
|---|---|
| `RenderTargetBitmap` might not capture `Viewport3D` | **already disproved** with a probe (23 014 non-white pixels) |
| A `CreateMesh` location bug mirrors/park parts in the wrong frame | probe proves the location is applied; plus the payload's X range must equal `[startMm, startMm+lengthMm]`, asserted in a Geometry test |
| Payload size on a big rack | measured, not guessed (§9). Guard: the worker drops the payload (and says so on stderr) above 32 MB rather than filling a disk |
| Protocol bump breaks the worker/parent pair | both sides take the version from the single `ExportProtocol.ProtocolVersion` const; the validator pins it; a stale published `publish/` copy is the only exposure and it fails closed (validator rejects the request) |
| Concurrent edit by the Domain subagent breaks a build | wait 60–90 s, retry once, then report; never edit `src/TPNA_V2.Domain/` |
| WPF `MeshGeometry3D` needs `Freeze()` to render fast offscreen | freeze geometry, materials and brushes |
| Rounding to 2 dp makes a cut face look faceted | 0.01 mm ≈ 1/50 of the deflection; visually nil |

## 11. Rollback point

`git stash` / `git diff` is not needed for a rollback — nothing is committed. The exact revert is:
`git checkout -- src tests TODO.md` plus deleting the seven new files in §5. The single risky edit
is the protocol bump; if it has to be withdrawn, revert `ExportDtos.cs` and
`ExportRequest.EmitPreviewMesh` together (they are the only two places that name the version).

## 12. Order of work

1. Payload DTOs + serializer, with RED tests 1–5. 2. Palette + tests 10–11.
3. PartExporter emission + worker write + protocol flag + stale delete (import suite must stay green).
4. Desktop VM + builder, RED tests 6–9. 5. NestViewport + PreviewView, RED tests 12–13.
6. Shell/nav, Setup checkbox, AppSettings, ExportService plumbing, self-test.
7. Mutation proofs M1–M3. 8. Measurement (§9). 9. TODO §F.

---

## 13. AS BUILT — deviations, measurements, mutation results

Written after the implementation, from real runs (logs under `out/preview-*.log`).

### 13.1 Deviations from the plan above, and why

| Planned | Built | Why |
|---|---|---|
| palette in `TPNA_V2.Application` | `TPNA_V2.Recognition.Isolation/Export/PreviewPalette.cs` | the CHILD stamps `colourKey` from the part id, and `Geometry` does not reference `Application`; Isolation is the one OCCT-free assembly both halves share |
| synthetic scene 60 triangles | **76** (box 12 + 2 × tube 32) | a square tube that actually looks hollow needs 8 side quads plus a 4-quad annulus at each end |
| translucent stock volume | **outline box** (12 edge bars) + a pale leaf and 4 bars over the remnant only | measured: the 10 % translucent box made the bodies invisible in WPF's painter-sorted 3D (`probe-with-envelope.png` vs `probe-without-envelope.png`). An outline reads better anyway — the empty tail inside it *is* the remnant |
| one opening view | opening view depends on the bar: whole bar for short bars, **the parts for a bar over 40:1** | measured on the real 6000 mm SQ stock: a whole-bar view is a 150:1 hairline, and every bit of the true-geometry claim is invisible there. "Whole bar" stays one button away |
| — | dark seam (part colour at 75 %) at every part joint | with one palette colour a packed bar read as one continuous member; this is the 3D form of the 2D bar's white hairline, not a second palette |
| `PreviewStockMesh` had no cut data | cuts still come from the in-memory result, **not** the payload | the 2D bar and the 3D view then cannot disagree about a station; documented limitation: an export opened in a later session shows no red marks |

Extra beyond the plan: a **stale guard** — when the session still holds the run, a payload whose
`(jobId, index)` pairs are not stocks of that run is reported as
`3D preview unavailable for this export (the mesh in this folder was written for a different run)`.

### 13.2 Measured payload — the 19-part SQ fixture (`TestFiles/40x40x4SquareTubeWorkbenchChasisParts/naming`)

Command (real files, real worker, real CLI):

```
tpna nest   --parts .../naming/STEP --cutting-list .../naming/PartTable 40x40x4.csv \
            --stock 6000 --gap 3 --kerf 2 --common-cuts true --out out/preview-sq
            → stocks=4 unplaced=0 blocked=0 review=0
tpna export --plan out/preview-sq/plan.json --out out/preview-sq --worker <Debug worker> --preview-mesh
            → stocks=4 written=4 failed=0
```

| Figure | Measured |
|---|---|
| `preview.json` size | **426 857 bytes (416.9 KB)** |
| stocks | 4 |
| bodies | **19** |
| triangles | **6 656** (stock 1: 1 460 over 4 bodies, stock 2: 1 780 / 5, stock 3: 2 064 / 6, stock 4: 1 352 / 4) |
| vertices | 19 968 (unshared triangle soup) |
| bytes per triangle | 64.1 |
| per-body triangle range | 320 – 392 |
| worst deviation between a body's X range and its planned `startMm..startMm+lengthMm` | **0.000 mm** |
| worst deviation of the section centre from Y = Z = 0 | **0.000 mm** |
| index lists | **not** the identity for 19 of 19 bodies (OCCT shares nodes per face), so the `indices` array is load-bearing |
| desktop load + scene build (`PreviewViewModel.Refresh` on the whole 417 KB payload) | **82.6 ms** |
| first offscreen render of a 6-body stock | 126 ms (then 52–58 ms per stock) |

Extrapolation for the size guard: 6 656 triangles / 19 bodies ≈ 350 tri/body, so the 500 k-triangle
threshold in the brief is reached at ~1 400 parts — and the 32 MB payload cap in
`PreviewMeshFormat.MaxPayloadBytes` trips long before that, with the worker dropping the mesh and
saying so on stderr rather than filling a disk.

### 13.3 Mutation results (the HD-1 proof, real output)

| Mutation | Result |
|---|---|
| **M1** `Scene = PreviewSceneBuilder.Build(...)` → `Scene = null` in `RebuildScene` | **8 failures** of 73 (at the time of the mutation): `Preview_view_model_loads_the_payload_file_into_the_scene`, `..._marks_the_same_cut_stations_as_the_2d_bar`, `..._selects_a_stock_and_rebuilds_the_scene`, `..._lists_one_legend_row_per_part_id`, `..._keeps_the_old_state_out_of_a_failed_reload`, `..._marks_no_cut_on_a_stock_the_result_calls_cut_free`, `Synthetic_result_marks_the_cut_where_the_two_tubes_meet`, `Preview_view_renders_the_payload_bodies_onto_the_viewport` |
| **M2** delete `Scene="{Binding Scene}"` from `PreviewView.xaml` | **exactly 1 failure of 73**, and it is the render test: `Expected: 3, Actual: 0` for `BodyCount`. Every view-model test stays green — this is precisely the seam the previous subagent left untested |
| **M3** `ExportService.BuildRequest` hard-codes `false` for `EmitPreviewMesh` | 1 failure: `Export_request_carries_the_preview_mesh_switch_and_the_v2_protocol`, `Assert.True` on `EmitPreviewMesh` |
| M4 (not applied) the worker's `emitMesh:` argument | covered by the real 19-part run: `preview.json` exists with 19 bodies, so the argument cannot be dead |

### 13.4 Suite totals after the work

| Suite | Before | After |
|---|---|---|
| TPNA_V2.Desktop.Tests | 48 | **78** |
| TPNA_V2.Cli.Tests | 116 | 116 |
| TPNA_V2.Domain.Tests | 188 | 200 (the concurrent OpenContourIdentity work added 12; none of mine) |
| TPNA_V2.Recognition.Isolation.Tests | 68 | 68 |
| TPNA_V2.Geometry.ImportTests | 76 | 76 |
| **cumulative (excl. IntegrationTests)** | 496 | **538** (526 excluding the other subagent's 12) |

Plus `--selftest` PASS on five screens and `--smoke` PASS end-to-end
(`stocks=4 written=4 failed=0`, no `preview.json` written — the flag is off, so a bench run pays
nothing).
