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
| `0fe5d33` | Resume — worker resolved at `net10.0-windows` (test + fix) |
| `bfdcec3` | Resume — plane points in millimetres; bounded multi-interval sigma probe |

`git diff a6f8511..HEAD` = 40 files, +2751/−949. Tracked tree clean.

## Verified on the branch

- `dotnet build TPNA_V2.sln -c Release` → **Build succeeded, 0 errors**.
- `TPNA_V2.Geometry.ImportTests` → **9/9**.
- P1 45° miter profile test → **1/1** (profiles `0…32` / `−32…0`, span 682.000).
- P3 coped pipe test → **1/1** (axis `(0, 0.569, 0.822)`, extent 790.569, no ray scan).
- `ExportWorkerRealTests` → **4/4** (SQ, P1 miter, P3 cope, failed-stock).
- `rg "Occt.NET|NativeLoader" src tests` → **comments only** (dependency-rule notes and one
  historical 7.9 note); no code or package reference.

## Resume fixes (2026-11-12)

- **Square/rect parametric regression fixed.** `ParametricSection.MidEvaluation` unit-normalized
  the evaluated POINT as well as the normal, so every plane offset became a unit-vector dot
  product (0.36 instead of 20.000). The square tube then failed `TryPlaneBody` and fell back to
  the 360-ray scan (29 s/part). Removing the point normalization restores
  `sectionSource=parametric`; the 19-part SQ job nests in **1.7 s** and `plan.json` is
  byte-identical to the Occt.NET baseline (`6ee485e3…`).
- **Sigma bounded.** A 24-ray multi-interval probe rejects a section as soon as one ray shows
  more than two material transitions (a single-interval tube cannot). Sigma now fails with
  `section is not a closed single-interval tube` in **~45 s** instead of timing out at 240 s;
  all **6/6** `ParametricPipeTests` pass.
- **Worker path.** `WorkerPathResolver` finds the `net10.0-windows` worker;
  `WorkerPathResolverTests` pins it.

## Not done / known broken on this branch

1. **Full 105-test Geometry suite** — started on the branch; record the exact `Passed!/Failed!`
   line here when it lands. Pre-resume branch gates: Import 9/9, P1 1/1, P3 1/1, Export 4/4,
   ParametricPipe 6/6.
2. **P8 acceptance not run yet:** `bash tools/publish-desktop.sh`, temp-copy `--selftest` /
   `--smoke`, and the four fixtures through the published app. PIPE's stock must re-read as
   5 solids with zero pairwise common volume.
3. **Merge/tag pending** until 1 and 2 pass; `master` stays at `a6f8511`.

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

1. Read the full Geometry gate result (background run started 2026-11-12 20:03).
2. If green: `bash tools/publish-desktop.sh`; copy `publish/` to `%TEMP%` and run
   `--selftest`, `--smoke` on SQ, then the four fixtures; check PIPE's 5 solids.
3. Re-run fast suites once (Domain 151, CLI 51+, Isolation 68, Desktop 37, Import 9).
4. Update this status doc with exact counts; tag the branch (`v0.6-occtsharp`).
5. Do NOT merge to `master` until all of the above is green.
