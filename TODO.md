# TODO — next session

**Branch:** `feat/occtsharp` @ `7af40c2` · **master** untouched @ `a6f8511` (fallback)
**Status doc:** `docs/occtsharp-migration-status.md` · **Handbook:** `HANDBOOK.md` §11/§12

> **P0 (section-by-contour) is DONE** as of 2026-11-14, commits `ad58273` → `7af40c2`.
> Full gate now **1m 02s** (was 45+ min); IGES 45×45×2 job **1.5 s** (was a 120 s timeout);
> SQ `plan.json` still `6ee485e3…`. The P0 text below is kept as the record of *why* it was built;
> do not re-execute it.

---

## Next: publish and accept (P8 — the only thing between here and a merge)

Nothing has been built into a distributable folder since `8458130`'s predecessor. `publish/` on disk
is dated **2026-11-10 22:07**, i.e. **before every fix in this session** — its worker still carries
the old `Geometry.dll` and the old `occt/x64` layout.

1. **Publish** — `bash tools/publish-desktop.sh` (script was updated in `bf9c1bc` for the OcctSharp
   layout: `worker/occt/` + `worker/licenses/`, and it fails loudly if the notice bundle is missing).
   Verify: `publish/TPNA_V2.Desktop.exe`, `publish/worker/TPNA_V2.Recognition.Worker.exe`,
   `publish/worker/occt/*.dll` (62), `publish/worker/licenses/`.
2. **Accept the artifact the user receives**, not the build tree: copy `publish/` to `%TEMP%`, then
   run `--selftest` (renders every screen, exits 0) and `--smoke` on SQ.
3. **All four fixtures through the published copy**, from outside the repo:
   SQ (4 stocks / 19 parts), RECT (10 / 12), SQ45 (1 / 4), PIPE (1 / 5 — base 32×2 frame), and the
   kerf + common-cuts run. PIPE's stock must re-read as **5 solids with 0.000000 mm³** pairwise
   common volume (proven in a probe at `d56df92`, not re-proven since the contour work).
4. **Tag + merge** — only after 1–3 pass. Suggested tag `v0.6-contour-sections`.

---

## Then: the known remaining items

| Item | Why it matters | Size |
|---|---|---|
| **Miter/cope shared cuts** | `EndCut` has no handedness, so a miter pair cannot share one saw cut. Square/square shared cuts already work. This is the largest remaining *algorithm* gap. | 1.5–2 d |
| **`EndCut` handedness** | A part whose two ends differ cannot be oriented deterministically; it must either export correctly or be refused by name. Blocker for the item above. | 0.5 d |
| **Real shop jobs** | Everything so far is fixtures. The actual product proof is one non-fixture customer cutting list, and it will find things no fixture does. | unknown |
| **Disposal in export** | The intermediate pre-centring `Transformed()` handle is not disposed (one handle per placement). Unverified ownership, not a crash. | 0.5 d |
| **`ProseJunkStepIsHandledInsideTheChildProcessOnly`** | Pre-existing failure: expects `WorkerCrashed`, gets `LoadFailed`. Cosmetic but it is the only red test. | 0.25 d |

---

## Known limits (recorded so they are not rediscovered as bugs)

- **Contour path accepts 0 of 44 fixture files** after `b992c9c` fixed the census. It is a live safety
  net; its correctness rests on `ContourSectionTryReadTests`, not on production traffic.
- **`HasMultipleMaterialIntervals` is reached by no fixture.** Kept deliberately — last cheap refusal
  before two 360-ray sweeps.
- **Only 5 fixture shapes ever measured** (pipe, 40 square, 45 square, 60×40 rect, sigma). A hexagon,
  oval, open section or multi-cavity extrusion has never been through either reader.
- **Coped/mitered stations never section-probed** — the cut is taken at mid-span by design.

---

## P0 — Section-by-contour recognition ✅ EXECUTED (kept as record)


**Why.** The full CAD gate still takes 45+ min because **IGES square/rect fixtures** (18 faces,
flat sides stored as `BSplineSurface`, corners as revolution bands) are rejected by the parametric
reader and fall into the 360-ray scan: measured **28 s and 95 s in `centre-offset` alone**, then a
full sweep at up to 450 ms/ray.

**The insight (already proven by our own RE, no new RE needed).**
`TubesT_Extraction/RECOGNITION.md` §5.1: TubesT extracts the cross-section as a **2D contour
polyline** (`TRawContour`, `PolylineListToTRawContour`, `FContour2DIsCCW`, `TPolyInterProfile`) and
never asks "is this face a cylinder?". `RECOMMENDATIONS.md` already ranked this **A7 "YES
(candidate #1)"** and we never adopted it. Our face-type census is the design defect: it is
format-dependent, so STEP passes and IGES does not.

**Spike first (≈15 min, do this before writing production code).**
`OcctSharp.TechnicalDrawing` already exposes:

```csharp
static Shape CreateSection(Shape shape, GpPlane plane, Boolean approximate = true)
static IReadOnlyList<DrawingPolyline> CopyPolylines(Shape shape, Int32 samplesPerCurve = 24)
// DrawingPolyline(IReadOnlyList<GpPoint> Points, Boolean Closed)
```

Spike target: cut `P1-45x45x2.igs` (SQ45) perpendicular to its axis, `CopyPolylines`, and check the
polygon reproduces **45.000 / 41.000 mm** walls to **≤ 0.1 mm**, and the Ø32 pipe reproduces
**32 / 28**. Try `approximate: false` and a larger `samplesPerCurve` if the coarse polygon misses.

**If the spike passes**, replace the gate:

1. `SectionContour` — cut with `CreateSection`, `CopyPolylines` → loops, **normalise CCW**, resample
   into the existing 360-sample θ basis.
2. Classify from the **contour** (outer + inner loop): ROUND / SQUARE / RECT / multi-interval.
   Multi-interval (sigma) then becomes a natural verdict, not a face-count special case.
3. Keep the face census as a **fast path only**, never the gate.
4. Delete or demote `MaxSectionFaces` — it becomes redundant once classification is contour-based.

**Acceptance**
- IGES SQ45 + IGES Ø32 pipe: `Observed`, correct family, walls within 0.1 mm, **< 1 s each**.
- IGES and STEP twins agree on section and length (existing test `Step_and_iges_twins_agree_on_every_measurement`).
- SQ `plan.json` **still** `6ee485e3…` (byte-identical).
- `ExtentIdentityTests` 5/5, `ParametricPipeTests` 6/6 stay green.
- **Full Geometry gate completes** — that is the real proof.

**Then:** finish P8 (publish + temp-copy `--selftest`/`--smoke`, four fixtures through the
published app, PIPE stock re-reads as 5 solids with 0 common volume), update `§11`, tag, merge.

---

## P1 — smaller, known items

| Item | Note |
|---|---|
| Miter/cope **shared cuts** | needs `EndCut` handedness; square/square already works |
| `EndCut` handedness | part whose ends differ must export correctly or be refused by name |
| Publish layout re-verify | script now copies `worker/occt/` + `worker/licenses/`; not yet run on this branch |
| Real shop jobs | first non-fixture customer files; the actual product proof |

---

## Not to redo (settled this session)

- **Sigma is out of scope** — cannot be laser cut. Refused in ~1 s by the topology screen.
- **Cope ends** are measured from patch surfaces (`ProfileKind=BOUNDARY`), never a fitted plane.
  Verified: extent `790.5694` = span exactly; exported PIPE stock = 5 solids, common volume `0.000000 mm³`.
- **Surface-type enums are not portable** (STEP `Cylinder`/`Plane` vs IGES
  `SurfaceOfRevolution`/`BSplineSurface` for identical geometry). Never gate logic on the enum.
- **Do not run the full gate with piped output** — `| grep`/`| tail` buffers until exit and hides
  progress. Redirect to a file (`> out/gate.log 2>&1`) and tail it.
- `InspectRadius()` casts to `Geom_Circle` and throws on revolution surfaces — measure radius
  geometrically (distance from point to axis line).
