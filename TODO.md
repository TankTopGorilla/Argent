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

### A. Desktop cannot edit a multi-length rack (deferred from gap 3)

The domain, CLI (`--stock-batch 6000x2 --stock-batch 12000x1`) and report all support a real rack, but
`SetupViewModel` still edits **one** stock length — an unlimited supply of it. A workshop operator
cannot enter "3 bars of 6 m and 2 of 12 m" by clicking.
`TODO(gap-3)` is marked in `src/TPNA_V2.Application/AppSettings.cs:20` and
`src/TPNA_V2.Desktop/ViewModels/SetupViewModel.cs:106`.

- [ ] Repeatable stock rows in Setup (length + count, add/remove)
- [ ] Remnant threshold field
- [ ] Persist both in `AppSettings`; `--selftest` renders the new screen
- [ ] Prove end-to-end via the published copy, not the build tree

### B. A real customer job has never been run

Everything above is fixtures. All five shapes and all 44 files are ours.
- [ ] One non-fixture cutting list + STEP set from a real shop
- [ ] Record: recognition verdicts, wall clock, export solids, and anything that needed a workaround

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
- [ ] Cut-schedule cells repeat `(normal-vs-axis)` and wrap; the header already states the convention
- [ ] Desktop exe has no icon or version stamp; no installer
- [ ] cp1254/ANSI cutting lists (Excel's default "CSV" on Turkish Windows) decode as U+FFFD and miss
      every alias (gap 2 finding)
- [ ] Quoted embedded newlines in a cutting list remain unsupported

### F. Release steps

- [ ] Tag `v0.6-workshop-prototype`, merge to `master` (currently `a6f8511`)
- [ ] Re-run the acceptance matrix after any further Geometry change — the published worker carries
      its **own** `Geometry.dll`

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

**A → B → C → D → E → F.**

A makes the published tool configurable by the person who owns the rack. B is the only test that
matters. C and D are the remaining engineering. E and F are polish and release.
