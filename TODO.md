# TODO — to a workshop-ready prototype

**Branch:** `feat/occtsharp` @ `fe7f781` · **master** @ `a6f8511` (fallback)
**Status:** `docs/occtsharp-migration-status.md` · **History:** `HANDBOOK.md` §11

**Definition of done for this list:** you can hand someone the published folder, they point it at a
real job's STEP folder + cutting list, it nests, and it tells them **what to cut, at what angle, in
what order** — without opening a console or reading a `.json`.

Every gap below was verified in the code today; sizes are estimates.

---

## BLOCKER 0 — Publish and accept (hours, not days)

`publish/` on disk is dated **2026-11-10 22:07** — before every fix in the contour work. Its worker
carries the old `Geometry.dll` and the old `occt/x64` layout.

- [ ] `bash tools/publish-desktop.sh` → verify `TPNA_V2.Desktop.exe`, `worker/TPNA_V2.Recognition.Worker.exe`, `worker/occt/*.dll` (62), `worker/licenses/`
- [ ] Copy `publish/` to `%TEMP%`, run **from outside the repo**: `--selftest` (exit 0) + `--smoke` on SQ
- [ ] Four fixtures through the *published* copy: SQ 4/19, RECT 10/12, SQ45 1/4, PIPE 1/5
- [ ] PIPE stock re-reads as **5 solids, pairwise common volume 0.000000 mm³** (last proven at `d56df92`)
- [ ] Kerf + common-cuts run (4 stocks, 5 shared cuts)
- [ ] Tag `v0.6-contour-sections`, merge to master

---

## BLOCKER 1 — The operator cannot see the cut angles (biggest product gap)

**Verified:** `EndCut` is measured and stored on every definition (`Parts.cs:19–20`) and checked by
`PrototypeRunner`, but **it never reaches the plan, the report or the HTML**. `PlanDocument` and
`ReportWriter` drop it. `plan.json` definitions carry only
`id/name/quantity/sourcePath/measuredLengthMm/cuttingListLengthMm/placementReady/failures/warnings`.

The 60×40 stair job has cuts of **90°, 54.14°, 27.07°, 62.93° and a two-region 54.14 + 35.86°**, yet
the stock list says only "P1, 3460 mm, starts at 0". **An operator cannot cut that from what the tool
prints today.** This is the line between a nesting demo and a shop tool.

- [ ] Carry measured `LeftEnd`/`RightEnd` (kind + angle + regions) into `PlanDocument`
- [ ] Per-stock **cut schedule** in physical order left→right: seq no., instance id, length, left cut,
      right cut, cumulative station, remnant length at the bar end
- [ ] Render it in `report.md` and `report.html` as a table readable at the saw
- [ ] Show **common-cut** pairs explicitly ("these two share one cut at station X") — one cut, not two
- [ ] Test: every placement row carries its end angles, and they match the cutting list

## BLOCKER 2 — Real jobs will break on cutting-list variations (0.5–1 d)

`CuttingList.cs` requires exactly six headers, case-insensitive:
`File Name, Profile, Quantity, Part Length, Left End Cut, Right End Cut`. Anything else throws.

Real PartTables differ: `Qty`, `Length`, `Adet`/`Adedi` (Turkish shops), `Uzunluk`, `Kesim`,
semicolon separators, comma decimals (`54,14`), or no Profile column at all.

- [ ] Header **aliases** (EN + TR) with an error naming the missing/unknown column
- [ ] `;` delimiter detection and decimal-comma tolerance
- [ ] **Dry-run validation** listing every unbindable row *before* nesting, instead of failing the job
- [ ] Fixture: a deliberately messy cutting list that must be accepted

## BLOCKER 3 — Stock inventory and remnants (1 d)

`JobSettings` takes **one** `StockLengthMm`. No stock count, no mixed lengths, no remnant concept
(`grep Remnant|Offcut` → nothing).

A workshop has 6 m and 12 m bars, a finite rack, and offcuts worth reusing.

- [ ] Multiple stock lengths in one job (6 m + 12 m), each reported separately
- [ ] **Available stock count** — report "needs 4 bars, you have 3" instead of silently planning 4
- [ ] Carry the offcut as a named remnant in the report so it goes back on the rack
- [ ] Never plan a bar longer than the longest stock

## BLOCKER 4 — Export is unproven for a real machine (1 d)

Export writes one STEP per stock with the transformed original solids — proven by re-import and
boolean volume, but **never opened in the customer's CAM**.

**NEW, measured 2026-11-14 (controller): export of a SQUARE job does not finish.** A published
`--smoke` on the 40×40×4 SQ fixture nested in ~2 s (`stocks=4 unplaced=0 blocked=0 review=0`) and then
sat in the export worker's 360-ray scan — `rays=180/360 fine=0 elapsed=250248ms` — until killed at
300 s. Reproduced from the repo build too (`tpna export --plan …`), so it is **not** a stale publish.
Root cause: `PartExporter.ParametricRoundSection` (`src/TPNA_V2.Geometry/Export/PartExporter.cs:329-334`)
returns null unless `Family == "RoundPipe"`, and the `else` branch at line 312 runs
`SolidMeasurement.ScanSection` — the full 360-ray sweep — for every square/rect definition.
The round PIPE export at 1.9 s measured earlier succeeded precisely because it took the parametric path.

This makes gap 4 the **highest-priority code gap**, not a documentation task:

- [ ] **Fix square/rect export cost** — the recognition path already classifies square (parametric
      census, 659 ms); export must reuse it instead of the ray sweep
- [ ] Re-prove PIPE's 5 solids / 0.000000 mm³ after the contour change
- [ ] Verify a stock STEP opens in a **third-party** reader (OCCT is our own reader and agrees with
      itself by construction)
- [ ] Confirm the exported frame matches what a tube-laser CAM expects (axis along X, stock start at 0)
      and document it
- [ ] File names let the operator match each STEP to its report row (stock index + profile + length)

## BLOCKER 5 — Robustness on input we have never seen (1–2 d)

Every conclusion so far rests on **5 shapes** (Ø32 pipe, 40 square, 45 square, 60×40 rect, sigma) and
**44 files**.

- [ ] Hexagon / oval / open section / multi-cavity: measure, then accept-or-refuse **by name**
- [ ] A part with a **weld bevel or groove** — TubesT's `TGeCompositeCurve3D` bevel path suggests it matters
- [ ] A **bent** or non-prismatic tube must be refused by name, not mis-measured
- [ ] Multi-solid, wrong-unit and inch-IGES inputs: confirm still refused/coerced correctly
- [ ] Batch of ~50 parts: correctness and wall clock (current: 19 parts / 2 s)

## KNOWN SMALL ITEMS

- [ ] **`EndCut` handedness** (0.5 d) — prerequisite for miter/cope shared cuts
- [ ] **Miter/cope shared cuts** (1.5–2 d) — square/square works; miter pairs cannot share one saw cut
- [ ] **Export handle disposal** (0.5 d) — intermediate `Transformed()` handle not disposed, one per placement
- [ ] **`ProseJunkStepIsHandledInsideTheChildProcessOnly`** — only red test; expects `WorkerCrashed`, gets `LoadFailed`
- [ ] Desktop exe has **no icon or version stamp**
- [ ] No installer — a folder copy works, but operators expect an Add/Remove Programs entry

## NOT AT PROTOTYPE SCOPE (explicitly out)

- Sigma profiles — cannot be laser cut (product decision; refused in ~1 s)
- Real-time nesting, 3D preview
- Nesting different profiles on one bar (physically meaningless)
- Licensing, telemetry, auto-update

---

## Known limits (recorded so they are not rediscovered as bugs)

- **Contour path accepts 0 of 44 fixtures** after `b992c9c` fixed the census. Live safety net; its
  correctness rests on `ContourSectionTryReadTests`, not on production traffic.
- **`HasMultipleMaterialIntervals` reached by no fixture.** Kept — last cheap refusal before two
  360-ray sweeps at ≤450 ms/ray.
- **Only 5 fixture shapes ever measured.** The classifier's rules are calibrated on those and nothing else.
- **Coped/mitered stations never section-probed** — the cut is taken at mid-span by design.
- **The 45 min → 62 s win came from fixing two bugs** (50× IGES section error, float-noise rejection),
  not from the contour architecture, which now fires on zero fixtures.

---

## Suggested order

**0 → 1 → first half of 4 (re-prove PIPE) → 3 → 5 → small items.**

A published build you can hold; then the thing that makes it a shop tool (cut angles); then the input
formats real customers send; then stock reality. The rest is polish.

---

## Appendix — section-by-contour refactor (EXECUTED 2026-11-14, `ad58273` → `7af40c2`)

Kept only as the record of *why*, so the reasoning is not re-derived. Do not re-execute.

Face-census recognition was format-dependent: the same Ø32 pipe is `Cylinder`+`Plane` in STEP and
`SurfaceOfRevolution`+`BSplineSurface` in IGES, so every IGES part fell to the 360-ray scan (up to
450 ms/ray, 28–95 s in `centre-offset` alone). TubesT reads a 2D contour polyline and never asks what
surface a face is (`TubesT_Extraction/RECOGNITION.md` §5.1, adoption item A7).

Delivered: `SectionContourMath` (stitch/orient/resample, package-free), `ContourSectionReader`
(cut → loops → classify), wired as the second attempt after the census. Result: gate **45 min → 62 s**;
IGES 45×45×2 job **1.5 s** (was a 120 s timeout); SQ hash byte-identical.

**The speed win came from two bug fixes the work exposed**, not from the contour path itself:
`b992c9c` (flat-fit offset sign mismatch reported a 40×40 tube as 2036×4636 mm) and `05b15fe`
(sub-micron profile residue rejected valid 3 mm gaps). The contour path now fires on **0** fixtures —
it is a live safety net, pinned by `ContourSectionTryReadTests`.

Other settled facts:

- **Sigma is out of scope** — cannot be laser cut; refused in ~1 s.
- **Cope ends** are measured from patch surfaces (`ProfileKind=BOUNDARY`), never a fitted plane.
- **Never gate logic on `SurfaceGeometryType`** — it is format-dependent.
- **Never pipe the full gate** through `grep`/`tail` — it buffers until exit. Redirect to a file.
- **`dotnet test --no-build` can run a stale DLL.** Rebuild the test project *and* the worker, then
  check the timestamp.
- `InspectRadius()` casts to `Geom_Circle` and throws on revolution surfaces — measure the radius
  geometrically.
