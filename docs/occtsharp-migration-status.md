# OcctSharp migration — branch status (session stopped 2026-11-11)

**Branch:** `feat/occtsharp` — **master is untouched** at `a6f8511` (the working Occt.NET build).
**Plan:** `.hermes/plans/2026-11-10_231600-occtsharp-migration.md`
**API map:** `docs/occtsharp-api-map.md` · **skills:** `occtsharp-binding`, `tube-nesting`

## Commits

| Commit | Purpose |
|---|---|
| `124bcdf` | P0 — feasibility + API map (docs only) |
| `19efe54` | P1 — solution retargeted to .NET 10 (14 csproj + `global.json`) |
| `a523993` | P2 step 0 — committed inch and two-solid fixtures |
| `0d058bc` | P2 — test worker path resolved at `net10.0-windows` |
| `7f1b3c7` | P2 — Geometry + worker + import tests ported to OcctSharp |

`git diff a6f8511..HEAD` = 37 files, +2605/−946. Tracked tree clean.

## Verified on the branch

- `dotnet build TPNA_V2.sln -c Release` → **Build succeeded, 0 errors**.
- `TPNA_V2.Geometry.ImportTests` → **9/9**.
- P1 45° miter profile test → **1/1** (profiles `0…32` / `−32…0`, span 682.000).
- P3 coped pipe test → **1/1** (axis `(0, 0.569, 0.822)`, extent 790.569, no ray scan).
- `ExportWorkerRealTests` → **4/4** (SQ, P1 miter, P3 cope, failed-stock).
- `rg "Occt.NET|NativeLoader" src tests` → **comments only** (dependency-rule notes and one
  historical 7.9 note); no code or package reference.

## Not done / known broken on this branch

1. **`src/TPNA_V2.Application/WorkerPathResolver.cs:44`** still looks for
   `bin/<config>/net8.0-windows7.0/TPNA_V2.Recognition.Worker.exe`. On the branch the worker is
   `net10.0-windows`, so `dotnet run`/desktop selftest cannot find it. One-line fix; do it before
   any UI/publish work.
2. **Full 105-test Geometry suite not run** after the port (P2 gate used the 6 filtered tests).
3. **Publish layout not updated**: `tools/publish-desktop.sh` still expects `worker/occt/x64` with
   104 DLLs; the new layout is `worker/occt` with 62. `publish/` is stale.
4. **Fast suites not re-run after P2** (Domain/CLI/Isolation/Desktop). Domain/Isolation are untouched;
   CLI/Desktop should be re-run once the resolver is fixed.
5. **Licensing/docs not updated** (MIT LICENSE, THIRD-PARTY notices, handbook) — P7.
6. **P3–P8 of the migration plan remain** (measurement polish, parametric verification, export
   verification, full gate, publish, acceptance).

## Findings to carry into the remaining phases

- **Cylinder axis point:** `p − r·n` is only on the axis for an outward normal; an inward band lands
  `2r` away. Use the circumcentre of three `EvaluateFace` points (implemented).
- **No vertex-point accessor:** `vertex.GetBoundingBox()` midpoint reproduces P1's vertex-only 650.000.
- **No 12-coefficient transform setter:** the frame is decomposed to axis + angle for
  `ShapeTransform`; verified through `ToGpTrsf().Value(r,c)` before transforming.
- **`SurfaceType == Plane` is a behaviour change:** the 7.9 `DownCast` treated every cut face as
  planar. The port keeps the fit-based admission and carries the true surface type + residual as
  evidence; P3's cope must stay `Observed`, not `REVIEW_REQUIRED`.
- **Classifier cost:** ~0.12 ms/call on a bored solid (P0 measured 0.02 on a box), so a full 360-ray
  scan is 15–60 s. Round pipes take the parametric path, so current gates pass; budget for it in P3/P6.
- **IGES ladder:** `2e-4 → 5e-4 → 1e-3`, accept only `closed && valid && |V| > 1`.
- **Disposal:** `ImportedSolid`/`ExportPartOutcome` own roots and dispose once; the intermediate
  pre-centring `Transformed()` handle is currently not disposed (ownership unverified — one handle per
  placement).

## Resume order

1. Fix `WorkerPathResolver` TFM (`net10.0-windows`), run the desktop `--selftest`.
2. Run the fast suites (Domain 151, CLI 51, Isolation 68, Desktop 37, Import 9).
3. Run the full Geometry suite (background, ~30–45 min).
4. Update the publish script + license/docs (P7), then the published fixture matrix (P8).
5. Do NOT merge to `master` until all of the above is green and the PIPE stock re-reads as 5 solids
   with zero pairwise common volume.
