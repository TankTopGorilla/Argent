# TODO — to a workshop-ready prototype

**Branch:** `feat/occtsharp` @ `56ab4ed` · **master** @ `a6f8511` (fallback, untouched)
**Status:** `docs/occtsharp-migration-status.md` · **History:** `HANDBOOK.md` §11

**Definition of done for this list:** you can hand someone the published folder, they point it at a
real job's STEP folder + cutting list, it nests, and it tells them **what to cut, at what angle, in
what order** — without opening a console or reading a `.json`.

---

## What is DONE (2026-11-14, five gaps, each independently verified)

| Gap | Commit | What it delivers |
|---|---|---|
| **1** Cut angles | `192737c` | `report.md` §3 cut schedule + `report.html`; every end angle reaches the operator; all 12 angles on the 60×40 job reproduce the cutting list to 2 dp |
| **4** Export hang | `029bfbe` | square/rect export **300 s timeout → 1.64 s**; `SectionProfileAngle` is the one rule both paths share |
| **2** Cutting lists | `d31ccd4` | EN+TR header aliases, `;` detection, decimal commas, optional Profile, **all** bad rows in one pass |
| **3** Stock inventory | `d237556` | multi-length finite rack, shortest-bar-first, named shortage, remnant vs waste |
| **5** Unseen shapes | `56ab4ed` | hexagon/oval/bent **refused by name** instead of silently mis-measured; bevel, 0.5 mm wall, cross-hole correctly handled |

Measured state at `56ab4ed`: Domain **170**, Import **76**, Cli **89**, Isolation **68**, Desktop **37**,
Geometry.Integration **114/115** (only the known pre-existing `ProseJunkStep…`), gate **39 s**.
Published artifact: `--selftest` PASS, SQ 4 stocks/19 solids in **2.0 s**, four-fixture matrix all
`written == stocks`, PIPE **5 solids / worst pairwise common volume 0 mm³**.

---

## Still required before calling the prototype complete

### A. ~~Desktop cannot edit a multi-length rack~~ — DONE (`41c57ea`)

The Setup screen now edits a real rack: repeatable rows with length + count, an Unlimited checkbox,
add/remove, and a Remnant minimum field. `AppSettings` persists both, and a legacy settings file with no
`stockBatches` key loads and round-trips unchanged. Verified: SQ `plan.json` byte-identical to the
pre-change baseline, `--selftest` PASS with `setup.png` inspected.

**One item from the original list was NOT done here** — proving it through the *published* copy rather
than the build tree. That belongs with the release steps now (see F).

### A2. ~~Start-gap + clamp validated against the longest bar only~~ — DONE (`c00e065`)

Verified working 2026-11-15: `JobSettings` now iterates **every** bar (`Jobs.cs:95`,
`foreach (StockBatch bar in Inventory.ByLength)`) and rejects a rack containing an unusable one before
any recognition runs. Re-measured through the CLI:

```
nest --stock-batch 12000x1 --stock-batch 6000x1 --clamp 6000
  -> exit 2 in 1053 ms, no output directory created
  error: a 6000 mm bar cannot be used: start gap 0 mm + right clamp 6000 mm leave 0 mm of usable
  length (stock inventory: 1 × 6000 mm, 1 × 12000 mm). Every bar on the rack must leave a positive
  usable span after the start gap and the right clamp deadzone. (Parameter 'inventory')
```

The one item still open from that phase: `SetupViewModel.Validate` checks only the reference length, so
the desktop's Run button can look green for a bad rack although the run then fails fast in the domain.
That is a UI pre-check, not a rule divergence — the domain is the authority and it refuses.
- [ ] Desktop pre-check: mirror `JobSettings.TryGetUsableLength` in `SetupViewModel.Validate` so the
      button is disabled instead of failing after the click. Cosmetic; the domain already refuses.

### B. A real customer job has never been run

Everything above is fixtures. All five shapes and all 44 files are ours.
- [ ] One non-fixture cutting list + STEP set from a real shop
- [ ] Record: recognition verdicts, wall clock, export solids, and anything that needed a workaround

### B2. Open profiles — UNP and ANGLE (Phase 0 measured, implementation not started)

Program skeleton at `.hermes/plans/2026-11-14_233311-open-section-nesting.md`, decisions locked
(D1 open face down, D2 mirror is a different part, D3 IPE out of scope, D4 CAM export deferred).

**Fixtures arrived 2026-11-15** in `TestFiles/`, each with STEP + IGES + `PartTable.csv`:

| folder | profile | parts | quantities |
|---|---|---|---|
| `U profile - 80x8` | C channel 80 × 8 | P1–P4 (`860/890/1590/1700`) | 6 / 2 / 2 / 1 |
| `L Profile` | L 110×110×9 | P1–P4 (`1700/1020/1720/1300`) | 1 / 2 / 2 / 6 |
| `I Profile` | HEA HE100A | P1–P4 (`900/1600/1693.23/1357.73`) | 2 / 2 / 1 / 6 |

**Phase 0 baseline measured on the current build** (`--stock 12000`, gap 3, kerf 0), clean run, no
harness kill except where stated:

| shape | before | after `aec743a` | outcome |
|---|---|---|---|
| I profile (HEA HE100A) | 9.0 s | **1.33 s** | named refusal, 11/11 review |
| L profile (L 110×110×9) | **440 s** | **1.21 s** | named refusal, 11/11 review |
| U profile (C 80×8) | **> 600 s** (timeout) | **1.55 s** | named refusal, 11/11 review |

**The recognition short-circuit landed (`aec743a`).** All three open shapes now refuse in about a
second instead of 7–10 minutes, with a reason a machinist can act on: `1 loop and no bore, and that
single outline is CONCAVE … an OPEN profile - a channel, an angle - not a closed tube`.

**Root cause, measured with a stage probe on one C channel part** — the whole story:

```
[phase] import done        61 ms
[phase] contour done      116 ms  ok=False      <- the fast reader ALREADY refuses in 0.12 s
[phase] scan-mid done  313394 ms  fine=103      <- then the ray scan spent 5.2 min to agree
```

The product knew the answer in 0.12 s and then spent 5.2 minutes re-deriving it.

**The correction that mattered, verified independently by controller probe.** The brief said one
concave loop at mid-span is terminal. That is wrong for the exact part the neighbouring recovery exists
to save:

| shape | mid-span | 40 % / 60 % |
|---|---|---|
| solid bar | 1 loop, **convex** (63 pts) | — |
| real C channel | 1 loop, **concave** (504 pts) | concave |
| **cross-hole pipe** | 1 loop, **concave** (128 pts) | **2 loops (bore returns)** |

A Ø32×2 pipe with a Ø12 radial hole loses its bore exactly where the mid-span cut is taken, so it is
concave at mid-span too. The verdict therefore requires concavity at mid-span **and both re-cut
stations**. The epsilon is measurement-driven: on real fixtures the reflex vertices are the
**tessellated fillet arcs** (2.152E-03 mm channel, 3.716E-03 mm angle), so a 1E-2 mm gate would call a
real channel convex; `ConvexityDepthToleranceMm = 1e-4` sits 21× under that.

- [x] Phase 0 fixtures obtained (user-supplied, real customer geometry — not synthetic)
- [x] Phase 0 baseline measured cleanly, with the stage that owned the wall clock identified
- [x] **Open sections refuse in ~1 s instead of 7–10 min** (`aec743a`), cross-hole recovery preserved
      and now covered by a test that did not exist before
- [x] **Solid bar refuses in 54 ms instead of 54 s** (`606c509`). Rule: `NoBore` at mid-span and both
      re-cut stations. Controller-verified with an independent probe: 54 ms cold, 13 ms warm.
- [ ] **A keyway bar takes 132–151 s — the slowest part measured in this project.** Found by the
      controller's probe during `606c509`, not by any issue list. A bar with a keyway that ends before
      mid-span reads the mixed triple `(NoBore, OpenSection, NoBore)` and correctly keeps the
      established ray path, because it has a machined feature rather than one outline along its length
      — so neither short-circuit helps it. The honest options are to make the ray path cheaper for
      partially-featured bars, or to refuse a part with a machined interruption by name and quickly.
      **Measure a real shop part with a keyway before choosing** — none of the four fixture families
      has one, so this may be a synthetic-only cost.
- [x] ~~Phase 1 is the crux~~ — **DONE (`c84e1cc`)**: the width profile cannot distinguish a channel from
      its bounding solid rectangle (verified 0.000 mm), so identity moved to the contour polyline.
- [x] ~~Phase 2 recognise open profiles~~ — **DONE (`991302e`)**: a channel and an equal-leg angle are
      now measured from side occupancy, not refused. Both stop at the **Domain**, which cannot hold an
      open section yet — that is Phase 3, and it is the last blocker before an open profile can nest.
- [x] ~~Phase 3 — Domain model and wire protocol~~ — **DONE (`27d13ad` + `bbc1018`)**. An open section is
      measured, carried across the wire, past the validator and through the mapper, and refused **with its
      numbers**: `CHANNEL 80.000 x 45.000 mm, thickness 7.789, taper 6.070°, clear span 76.355` (1.6 s) and
      `ANGLE 110.000 x 110.000, thickness 9.000, clear span 101.000` (1.4 s). Closed tubes byte-identical.
- [x] ~~180° rotated channel/angle grouping~~ — **DONE (`e860faf`)**. The user ruled rot180 is the same part;
      the comparator now finds it (point-to-**segment** Hausdorff over the raw loop vertices,
      `min(direct, rot180)`), and both fixtures group into **ONE job each** (were 2), `review=0`, with
      `CoincidenceToleranceMm` unchanged at 0.1. The negative control still refuses: channel vs its own
      bounding rectangle measures 8.000 mm (synthetic) / 14.110 mm (real), >80× the rule.
      **A locked-rule contradiction was resolved explicitly:** a C-section's in-plane rot180 IS its
      mirror, so "rot180 = same part" and D2's "mirror = different part" cannot both hold for a channel.
      The user's newer decision wins; the chiral control moved to the ANGLE (mirror ≠ rot180, measured
      52.654028 mm) rather than being deleted.
- [x] ~~Cut-schedule cells repeat the angle convention~~ — **DONE (`e860faf`)**. `(normal-vs-axis)` went
      md 13→3 and html 25→3, all four measured angles retained; warning bullets keep the unit because
      they have no header above them (that split is what keeps the SQ `plan.json` byte-identical).
- [ ] **The published copy is stale.** `publish/` was built 2026-11-18 22:50, BEFORE Phase 3a. Confirmed
      by inspection: `publish/TPNA_V2.Domain.dll` contains **zero** occurrences of `OpenProfileFacingRule`
      and `OpenProfileDimensions`, so the shipped app cannot nest or export a channel or angle at all.
      Republish
      before any acceptance run — the worker carries its own `Geometry.dll`, so a stale publish reproduces
      the old behaviour.
- [ ] IPE stays out of scope (D3). Its fixtures are present and useful only as a later option.
- [x] ~~"The report should say recognition timed out rather than `WorkerCrashed … exit code 143`"~~ —
      **withdrawn 2026-11-15: that was my own measurement artifact, not a product defect.** The parent
      already classifies correctly (`IsolatedPartRecognizer.cs:212-243`): its own watchdog sets
      `WorkerTimeout` with `worker exceeded the Ns timeout`, and `WorkerCrashed` is reserved for a
      genuinely abnormal child exit. The `exit code 143` in that report came from **my** `timeout 600`
      shell wrapper sending SIGTERM to the CLI, which the child inherited — no product code was
      involved. Recorded here rather than deleted, because a phantom defect in this file is a trap the
      next session would "fix".
- [ ] The CLI's default worker timeout is **900 s** (`Program.cs:257`), which is far longer than a
      workshop will tolerate and longer than the redundant scan needs. Once the short-circuit lands,
      consider whether the default should drop — but only after measuring real jobs, and never as a
      substitute for making recognition fast.
- [ ] IPE stays out of scope (D3). Its fixtures are present and useful only as a later option.

### C. Miter/cope shared cuts and `EndCut` handedness (unchanged, largest algorithm gap)

Square/square shared cuts work. A miter pair cannot share one saw cut, and `EndCut` has no handedness,
so a part whose two ends differ may export axially mirrored. `StockFrame.cs:18` says so explicitly.
- [ ] `EndCut` handedness (prerequisite)
- [ ] Miter/cope shared cuts

### D. Export is proven only by our own reader

The stock STEP re-imports correctly (`5 solids`, `common volume 0`), but OCCT agrees with itself by
construction. **No third-party CAM has opened one of these files.**
- [ ] Open a stock STEP in the customer's CAM / a neutral viewer
- [ ] Confirm the frame a tube-laser expects (axis along X, stock start at 0) — currently asserted by
      our own `StockFrameBuilder`, not by a machine

### E. Small known items

- [ ] `ProseJunkStepIsHandledInsideTheChildProcessOnly` — only red test; expects `WorkerCrashed`, gets
      `LoadFailed`. Pre-existing, assertion untouched.
- [ ] Export handle disposal — intermediate `Transformed()` handle not disposed, one per placement
- [ ] Cut-schedule cells repeat `(normal-vs-axis)` and wrap; the header already states the convention.
      **Not cosmetic-only:** the suffix is asserted in 4 tests (`EndCutDtoTests.cs:36`,
      `HtmlReportWriterTests.cs:139-140`, `ReportWriterTests.cs:203-208`), so shortening it changes a
      documented contract in both writers at once.
- [ ] Desktop exe has no icon or version stamp; no installer
- [x] ~~cp1254/ANSI cutting lists~~ — **DONE (`a7cac31`)**: decode by detection, scored against the alias
      table. A Turkish Excel CSV now loads. Known bound: an ASCII header with cp1254-only bytes in the
      *body* still decodes as the system codepage.
- [ ] Quoted embedded newlines in a cutting list remain unsupported

### F. 3D view of the nest result — DONE 2026-11-15 (`2aa4ea2`, view fix `b8f1639`)

Reviewed and committed by the controller: Desktop 78, `--selftest` PASS on 5 screens from a fresh
publish, SQ 19-part job 2.0 s with 4/4 stocks and **no** `preview.json` while the flag is off.
Two things worth knowing before touching it:

- **The opening view was changed after looking at the render, not at the tests.** It used to open on a
  320 mm station window for any bar above 40:1, which drew the full 1840 mm first part spilling out of
  the viewport — no end face, no remnant, reading as a rendering bug. It now opens on the whole bar;
  `FitDetail` ("Zoom to parts") is one button away. The suite was 78/78 green while the default screen
  looked broken.
- **One part colour is deliberate** (`PreviewPalette` has a single entry, `#4F7CAC`, the 2D bar fill).
  An alternating palette reads as an unexplained second category and a lone special colour reads as a
  shared-cut signal. The `colourKey` is carried in the payload, so a multi-colour table is a data
  change in one file. **Measured consequence:** with one colour and 3 mm gaps on a 6 m bar, individual
  parts are hard to tell apart at overview zoom. Thin separator lines at each body boundary would fix
  that without inventing a palette — not built yet.

Measured on the 19-part SQ job: `preview.json` **426 759 bytes**, 4 stocks, 19 bodies, **6 656
triangles**, 64.1 B/tri, desktop load + scene build 82.6 ms.

The Results screen is a **2D stock-bar strip** (`ResultsView.xaml`, an `ItemsControl` over `Stocks`
— coloured rectangles on a bar line). Before this work there was no 3D anywhere in the desktop: a
grep for `Viewport3D|Model3D|MeshGeometry3D|PerspectiveCamera|HelixToolkit` over
`src/TPNA_V2.Desktop/` returned nothing. It is now one control (`Controls/NestViewport.cs`, built on
WPF's own `Media3D`) and one screen (`Views/PreviewView.xaml`) — still no third-party renderer, still
zero `PackageReference` in the desktop, still no UI→OCCT edge.

**Why it is worth doing:** the whole product claim is true geometry, but the only place an operator
can *check* that claim is in third-party CAD after export. A 3D view makes the claim visible on
screen — a channel that looks like a channel, a cope that looks coped — and it is the single most
persuasive thing for a shop deciding whether to trust the tool.

**Two hard constraints that decide the design:**

1. **The desktop has zero `PackageReference`** (standing constraint; hand-rolled MVVM, no NuGet in UI).
   So no HelixToolkit / no third-party 3D library. This is not a blocker: WPF ships
   `System.Windows.Media.Media3D` — `Viewport3D`, `MeshGeometry3D`, `PerspectiveCamera`,
   `AxisAngleRotation3D` — in `PresentationCore`/`WindowsBase`, already referenced. A software-rendered
   viewer with orbit/zoom is ~300–500 lines.
2. **The desktop must not reference OCCT.** `Geometry`/OcctSharp live in the recognition worker and
   the worker carries its own `Geometry.dll`; that isolation is why a bad STEP cannot take the UI down.
   So the UI must never load a STEP file itself.

**Chosen approach — the worker tessellates, the UI only draws.** The export worker already reads every
solid, so it can emit a display mesh beside the STEP: per stock, a list of bodies, each with
`vertices` (float3), `indices` (int3), a flat colour key, and the part id. The desktop builds
`MeshGeometry3D` from that with no CAD code at all. Rough payload: a 40×40×4 tube with copes at ~2 k
triangles; a 19-part job ≈ 40 k triangles ≈ 1–2 MB of JSON, or far less as a compact
`preview.bin` + tiny index. Keep it optional behind a checkbox so bench runs pay nothing.

**Scope for the first version (do not gold-plate):**

- [x] Mesh payload from the worker: `preview.json` per export, feature-flagged (`Setup → 3D preview`,
      persisted in `AppSettings.PreviewMesh`, default **off**; `tpna export --preview-mesh` for the CLI).
      Payload: schema 1, stock-local mm, axis `x`, up `z`, per body vertices + triangle indices +
      colour key + part id. Emitted from `PartExporter.WriteStock(..., emitMesh: true)` — the same
      centred solid that was written to STEP — and published atomically by the worker.
      **Measured on the 19-part SQ fixture: 426 857 bytes (416.9 KB), 4 stocks, 19 bodies,
      6 656 triangles, worst deviation of a body's X range from its planned station 0.000 mm,
      worst section-centre offset 0.000 mm, desktop load + scene build 82.6 ms.**
- [x] New `PreviewView`: one stock at a time, orbit + wheel zoom + whole-bar/detail framing, parts in
      the same palette as the Results bars (`PreviewPalette`, now the single table both screens read)
- [x] Stock outline drawn as an outline box (12 edge bars) plus a pale leaf over the remnant. **Not**
      a translucent volume: a 10 % surface over the parts makes the parts invisible in WPF's
      painter-sorted 3D (measured, see the sub-plan §13.1), and an outline reads better anyway
- [x] Shared cuts marked in the 3D view in the same red `#C62828`, at the stations the 2D bar marks
      (read from `PlacedRow.CommonCutPartnerId`, so the two screens cannot disagree)
- [x] `--selftest` renders the 3D screen from an in-code mesh
      (`PreviewMeshSynthetic`: a box + two square tubes = 3 bodies / **76 triangles** / 1 shared cut)
      and asserts `preview-bodies: 3 (expected 3)`, `preview-triangles: 76 (expected 76)`,
      `preview-shared-cuts: 1 (expected 1)`
- [x] Degrades honestly: missing, unreadable, wrong-schema, empty, or written-for-another-run payloads
      all show `3D preview unavailable for this export` — never a blank viewport, never a throw

**Testing (the part that gets skipped):** 30 new tests in `TPNA_V2.Desktop.Tests` (48 → **78**).
The payload→scene seam and the scene→viewport seam are both covered, and both are proven by
mutation: emptying the scene assignment fails 8 tests; deleting the `Scene` binding leaves every
view-model test green and fails exactly the offscreen render test (`Expected: 3, Actual: 0`).
Full sub-plan and measurements: `.hermes/plans/briefs/preview-3d-subplan.md`.

**Explicitly out of scope for v1:** boolean/CSG preview of the saw cut, per-face picking, section
planes, animation of the nesting order, and any ray-traced or GPU-shader path. All optional later.

**Known bounds of the v1 preview:** a cut mark needs the run that produced the export to still be in
memory (a payload opened in a later session draws no red marks); a bar over 40:1 opens on its parts
rather than the whole bar, because a 6 m bar at 40 mm section is a 150:1 hairline; and the payload is
one file for the whole run, so a 40-stock job would be ~9 MB and is capped at 32 MB by
`PreviewMeshFormat.MaxPayloadBytes` (the worker drops the mesh with a stderr note rather than fill a
disk).

**Risk to size before committing:** triangle count and memory on a 40-stock job. The 19-part SQ job is
the reference; if a full rack exceeds ~500 k triangles, decimate per-body or load one stock at a time.

### G. Release steps

- [x] ~~Republish and accept from the published copy~~ — **DONE 2026-11-15** at `19351f2`: `publish/`
      rebuilt from scratch (62 OCCT DLLs, 9 licence files), copied to `%TEMP%` and run from outside the
      repo. `--selftest` PASS (4 screens, 19 part rects, 4 bars, exit 0); SQ 19-part job **2.2 s**
      end-to-end with `stocks=4 written=4 failed=0`; exported stocks re-read as 4 solids each with
      **worst pairwise common volume 0 mm³**.
- [ ] **A unit-mismatch guard was LOST with the CSV and can be restored.** Removing the cutting list
      deleted `BindingRule.LengthUnitSuspect` (a *failure*, not a warning — my own brief had that wrong),
      which caught a measured length disagreeing with a listed one by **25.4×** (inches) or **1000×**
      (metres). A 1000 mm part entered as inches nests as 39 mm. It cannot survive without an external
      reference to compare against, and the surviving `LengthKnown` rule only checks `length > 0`, so it
      cannot see a unit error. **Recovery path:** the import dialog (Phase 4) can carry an optional
      user-stated nominal length per part, and the same ratio test reinstates the guard without a CSV.
      Commit `2ab942c`.
- [ ] **The mirror-disclosure warning lost its list cross-check (`2ab942c`).** HD-1 used to report a
      three-way result — the list agreed with the measured end order, agreed only after a swap, or
      matched neither. With no second opinion to compare against it now states only that the export may
      be axially mirrored and tells the operator to verify the first part against the drawing. Not a
      bug; a real reduction, recorded so it is not mistaken for one later.
- [ ] **The SQ `plan.json` byte-identical gate is retired.** `definition.cuttingListLengthMm` left the
      JSON, so the hash necessarily changed. Replacement (re-measured, not copied): `stocks=4`,
      `placements=19`, `commonCuts=5`, `remnantMm=4474`, and the **full placement map** must match.
      Never re-introduce a hash assertion for this job without saying why the JSON is stable again.
- [ ] Tag `v0.6-workshop-prototype`, merge to `master` (currently `a6f8511`)
- [x] ~~Re-run the acceptance matrix after any further Geometry change~~ — **DONE 2026-11-21** at
      `fcc2750`: `publish/` removed and rebuilt from scratch (`137M`, 62 OCCT DLLs, 9 licence files,
      **zero** `Occt.NET.dll`). `--selftest` PASS (4 bars, 19 part rects, 4 track rects, 1 shared-cut
      mark, 3 preview bodies / 76 triangles, exit 0).
- [x] ~~Accept open sections through the published copy~~ — **DONE 2026-11-21**, through the real
      isolated worker from `publish/`, not from a project build:
      - `publish/TPNA_V2.Domain.dll` now contains `OpenProfileFacingRule`, `OpenProfileDimensions` and
        `OverlayMm` (all were **absent** before this republish), and the worker's `Geometry.dll` carries
        `OpenSectionMeasurement` — the code really shipped, verified by symbol scan rather than assumed.
      - **U channel** — `--smoke` exit 0, **1.7 s**, `stocks=1 unplaced=0 blocked=0 review=0`,
        `export: written=1 failed=0`, one STEP (298 011 B), **one job** (`Channel 80x45x7.789w5.5`).
      - **L angle** — exit 0, `stocks=2 review=0`, `export: written=2 failed=0`.
      - **SQ closed tube** — exit 0, `stocks=4 written=4 failed=0`, `plan.json` **byte-identical** to the
        baseline (`f342c1a058d10e70`).
      - GUI launches with a real main window.
      Note the headless path is `--smoke <parts> <csv> <out> <stock> <gap> <kerf> <commonCuts>` (exactly
      7 args); the Desktop exe is a WinExe, so a bare `nest` invocation just opens the window and
      timeouts. `--smoke` results go to `smoke/smoke.txt`.

---

## Deliberately refused, do not "fix"

- **Sigma profiles** (257 faces) — cannot be laser cut; refused in ~1 s by the face-count screen.
- **Hexagon / oval / bent / tapered** — refused by name since gap 5. Not a limitation to remove
  without a machine that can cut them.
- **Open channel, solid bar, two-bore** — refused, but **slowly** (153 s / 74 s / 5 s) because they fall
  through to the ray path. Making them terminal would change sigma's review reason, which
  `ContourSectionIntegrationTests` pins to the face-count screen.

---

## Limits recorded so they are not rediscovered as bugs

- **Square sections are 4-fold degenerate**: the axial angle is ambiguous (parametric picks sample 0,
  the old ray path picked 90 by float noise). Harmless — a 90° roll maps a square onto itself.
  Rectangles have a unique minimum and are pinned absolutely (verified Y=60/Z=40).
- **Contour path accepts 0 of 44 fixtures** after `b992c9c`. Live safety net, pinned by
  `ContourSectionTryReadTests`.
- **`HasMultipleMaterialIntervals` reached by no fixture.** Kept — last cheap refusal before
  two 360-ray sweeps.
- **The 45 min → 62 s contour win came from two bug fixes** the work exposed, not from the
  architecture, which fires on zero fixtures.
- **Fixture-derived knowledge** is now 5 real shapes + 9 synthetic. Real customer CAD may still surprise
  us — see item B.

---

## Suggested order

**B2 → B → C → D → F → E → G.**

**B2 (open sections) first**, because the Phase 0 measurement just changed the picture: a U channel
does not get refused, it burns >240 s and a 123 s angle run produced no report at all. That is a
*timeout in front of a customer*, which outranks every remaining polish item. It is also the last
structural gap between this tool and the profiles a real fabricator actually buys.

**B** (a real customer job) stays second because it is the only test that can invalidate everything
above it.

**C and D** are the remaining engineering: shared miter cuts are the largest algorithm gap, and export
is still only proven by our own reader.

**F (3D preview) sits before E** deliberately. It is not polish — it is the only way an operator can
see that the true-geometry claim is real, and it is what makes the tool demonstrable. It is
independent of B2/C/D, so it can run in parallel on the UI side with no file overlap.

**E and G** last: small known items, then tag and merge.
