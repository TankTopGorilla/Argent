# Job Setup Redesign — Import Dialog, Part List, Per-Part 3D Preview

> **For Hermes:** planning only. This document is the deliverable; no code has been written.
> When approved, execute with `subagent-driven-development`, one subagent per phase.

**Goal:** Replace the directory+CSV job setup with an **Import** button that opens a modal window
holding a per-part list (with editable quantities) and a 3D preview of the selected part — so a shop
never needs a `PartTable.csv` to nest.

**Architecture:** A new modal `ImportPartsWindow` owned by setup. Parts arrive from a multi-select file
dialog, each recognised by the existing isolated worker, and a **per-part preview mesh** is produced by
the same worker (a new `--preview` verb) so the desktop still draws floats and never references OCCT.
Quantities live in a desktop-side row model and feed `PartRequest` directly, bypassing `CuttingList`.

**Tech stack:** .NET 10 / WPF (`net10.0-windows`), `System.Windows.Media.Media3D` only — the Desktop
project still has **zero** `PackageReference`. OCCT work stays in the worker.

---

## 1. Current context — verified at `file:line` (HEAD `536b5d0`)

| Fact | Evidence |
|---|---|
| Setup is one `SetupView.xaml` + `SetupViewModel.cs` (586 lines), 289 lines of XAML, all colours inline hex | `src/TPNA_V2.Desktop/Views/SetupView.xaml` |
| **No theme resource dictionary exists.** `App.xaml` has no `ResourceDictionary`; colours are per-view literals (`Background="#E5E7EB"` etc.) | `src/TPNA_V2.Desktop/App.xaml` (7 lines total) |
| Parts are discovered **from CSV rows**, not from the directory | `PrototypeRunner.cs:42` `CuttingList.Load(options.CuttingListPath…)`, then `:48-54` builds `inputs` from `rows` |
| `CuttingListPath` is a **required positional** on `PrototypeOptions` | `PrototypeOptions.cs:9` |
| Quantity comes **only** from the CSV row | `PrototypeRunner.cs:198` `new PartRequest(d, row.Quantity)` |
| `definition.LengthMm` is **MEASURED**, not from CSV | `DomainMapper.cs:89` / `:193` pass `observation.LengthMm` |
| The CSV length is used only as a **warning comparison**, and a null is already tolerated | `BindingRuleChain.cs:97` `else if (facts.CuttingListLengthMm is > 0)` |
| CSV `LeftEndCut`/`RightEndCut` are **display-only** — read at `PrototypeRunner.cs:132-133`, never used in geometry | grep across `src/` |
| Strategies are a real typed enum with 3 members | `NestingOptions.cs:9-19` `FirstFitDecreasing`, `BestFitDecreasing`, `RandomizedBestFit` (+ `RandomAttempts`, `Seed`) |
| Existing 3D preview is a reusable WPF control with no third-party renderer | `Controls/NestViewport.cs:24,52,82` (`Viewport3D`, `ModelVisual3D`) |
| Tessellation exists but **only for placed solids inside export** | `PartExporter.cs:952 BuildMeshBodies` → `CreateMesh(0.5, 0.35)` |
| The worker has **two** verbs only: `--request/--response` (recognise) and `--export` (export) | `Recognition.Worker/Program.cs:60-66` |
| `--selftest` asserts exact counts (4 bars / 19 rects / 4 tracks / 1 shared mark / 3 bodies / 76 triangles) | `SelfTest.cs:91-101` |

**Nothing is currently modified** (tracked tree clean), so a branch can start from this base.

### 1.1 The finding that shapes the plan

**"Eliminate the CSV" is genuinely viable and does not require touching the domain.**
`PartRequest(definition, quantity)` (`Parts.cs:110-118`) is the only thing nesting needs, and
`definition.LengthMm` is already measured. The CSV supplies exactly three things:

1. **the list of part files** → replaced by the file dialog;
2. **quantity** → replaced by the editable per-row quantity;
3. **a length cross-check (a warning only)** → becomes `null`, which the rule chain already handles.

So the CSV becomes an *optional* input rather than a required one. This is the single most important
design fact in the plan: no domain change, no binding-rule change, no report-format change.

### 1.2 What "more vibrant colours" actually costs

There is **no central palette**. Retheming means introducing a resource dictionary and converting the
per-view literals. That is a mechanical but wide edit (5 views + 2 controls), and it collides with
`--selftest`'s pixel-count assertions if any threshold depends on background contrast. It is scoped as
its own phase for that reason, and it must land **after** the layout work so it does not have to be
redone.

---

## 2. Design decisions to confirm before Phase 1

These change the shape of the work; please answer before implementation starts.

- **D-A: Where do quantities live?** **LOCKED 2026-11-22: in the import dialog only.** The dialog is the
  editor of record and writes a `PartImportRow` model that setup passes to the runner. Setup shows a
  read-only summary ("12 parts · 47 pieces").
- **D-B: Does the CSV stay supported?** **LOCKED 2026-11-22: NO — the CSV is removed.** The user's words:
  *"CSV does not stay. we dont get csv files from solidworks output. I had to prepare them with ai."*
  So the CSV reader, the required `CuttingListPath`, the CLI `--cutting-list` flag and the
  cutting-list-length binding fact all go. **No CSV input path may remain.** This also retires the
  byte-identical `plan.json` gate for the tube fixtures — see §5.1 for the replacement gate.
- **D-C: Double-click-to-edit quantity.** As asked. `Enter`/focus-loss commits, `Esc` cancels, invalid
  input reverts.
- **D-D: Max quantity semantics.** "Max quantity" == pieces to nest. No stock-derived ceiling; the nester
  already reports `unplaced` honestly. Sanity bound 0..9999.
- **D-E: Preview source for an un-nested part.** **LOCKED 2026-11-22: yes, preview per part at import
  time.** Phase 3 (the `--preview` worker verb) is therefore mandatory, not optional.
- **D-F: `0` quantity semantics.** **LOCKED 2026-11-22: `0` means SKIP** — the row stays visible and is
  excluded from the nest. Rows are **also removable** by an explicit action. Two distinct affordances:
  skip is reversible and non-destructive; remove deletes the row.

---

## 3. Phases

Ordered by dependency. Each ends with a gate; nothing proceeds on a red gate.
**D-B and D-E are locked, so Phase 1 (CSV removal) and Phase 2 (`--preview`) are mandatory, not optional.**

### Phase 1 — Remove the cutting list from the product

**Scope.** Delete the CSV as an input path everywhere: the reader, the required option, the CLI flag, the
binding fact that compares against it, and the two test files that exist to test its format.

**Measured blast radius (verified, not estimated):** 81 references across **18 files**.
`grep -rln "CuttingListPath\|CuttingList.Load\|CuttingListRow"` →
`AppSettings.cs`, `CuttingList.cs`, `PrototypeOptions.cs`, `PrototypeRunner.cs`, `Cli/Program.cs`,
`Desktop/SmokeRun.cs`, `Desktop/ViewModels/SetupViewModel.cs`, plus 4 Cli test files
(`AppSettingsStoreTests`, `CuttingListFormatTests`, `CuttingListTests`, `OpenProfileBindingTests`),
`PrototypeRunnerTests`, and 6 Desktop test files. Only **two** files are actually *about* CSV format
(`CuttingListTests.cs`, `CuttingListFormatTests.cs`) — those are deleted with the feature. The rest
merely pass a path and are migrated.

**Replacement input contract (the CLI must stay usable as the dev/test harness):**
- `--parts <dir>` — discover `*.step;*.stp` (or IGES with `--format IGES`) in that directory.
  Every discovered file defaults to **quantity 1**.
- `--qty <stem>=<n>` — repeatable override, e.g. `--qty "P1-C channel 80 X 8 x 860=6"`. `0` = skip.
- No CSV flag remains. Passing `--cutting-list` must fail as an **unknown option** naming it, so a stale
  script gets a clear error rather than silently nesting every part once.
- `PartFileResolver.Resolve` either becomes directory discovery or is deleted; do not leave a
  cutting-list-specific resolver behind.

**Domain untouched.** `PartRequest(definition, quantity)` already carries everything
(`Parts.cs:110-118`), and `definition.LengthMm` is measured (`DomainMapper.cs:89`). `BindingFacts` loses
its `CuttingListLengthMm` member and the rule arm at `BindingRuleChain.cs:97` with it — that arm is a
*warning* only, so no placement changes.

**Tests:** delete the two format-test files with the feature. Migrate every `--cutting-list` invocation
to `--parts` + `--qty`. Add: directory discovery returns the expected file count; `--qty` override applies;
`--qty 0` skips; unknown `--cutting-list` is rejected by name; a job with every quantity left at the
default 1 nests correctly.

**Gate:** every suite green with **no CSV anywhere in the tree** (`grep -rn "CuttingList" src/ tests/`
returns nothing), and both real fixtures nest with their **known** quantities passed via `--qty`.
Note the `plan.json` byte-identical SQ gate is **retired** by this phase (removing a warning field changes
the JSON) — the replacement gate is: same stocks, same placements, same `commonCuts=5`, same
`remnantMm=4474`, only the settings/warnings block differs. Assert those numbers explicitly; do not assert
a hash that must change.

---

### Phase 2 — `--preview` worker verb for one part

**Scope:** tessellate **one source part** (not a placed solid) so the dialog can show it before nesting.
**Mandatory** (D-E locked). Disjoint files from Phase 1, so this may run in parallel with it.

**Files:** `Recognition.Worker/Program.cs` (third verb, `--preview <step> --response <json>`);
new `Recognition.Isolation/Export/PartPreviewEntry.cs`; `IsolatedPartPreviewer` in
`Recognition.Isolation/`. Reuse `PreviewBodyMesh` + `PreviewMeshJson` (`PreviewMeshDtos.cs`) so the
desktop consumes an already-tested format and adds no new parser.

**Tests:** mesh a real fixture part → triangle count > 0, every vertex finite; the response validator
refuses a malformed payload; `PreviewMeshJson.Parse` accepts the real output; a part that cannot be
meshed returns a **named** failure, never an empty mesh silently presented as "no geometry".

**Gate:** `--preview` on P1 of the U fixture returns a parseable mesh, and the measured time is reported
(that number decides whether the dialog previews lazily or in batch).

---

### Phase 3 — Palette and theme foundation

**Scope.** Introduce `Themes/Palette.xaml` (a `ResourceDictionary`) with named brushes and convert the
5 views + 2 controls to reference them. Vibrant, high-contrast values chosen for a workshop screen
(readable under glare; the nested/blocked/review states paired so they survive colour-vision deficiency).

**Files:** new `src/TPNA_V2.Desktop/Themes/Palette.xaml`; `App.xaml` (merge the dictionary);
`Views/{Setup,Run,Results,Preview,Export}View.xaml`; `Controls/StockBar.xaml`, `Controls/NestViewport.cs`.

**Tests:** a test asserts every brush key referenced by the views resolves in `Palette.xaml` (catches
`DynamicResource` typos); `Desktop.Tests` render tests stay green; `--selftest` numbers unchanged
(4 bars / 19 rects / 4 tracks / 1 shared mark / 3 bodies / 76 triangles — these are shape-derived, which
is to be **verified**, not assumed).

**Gate:** `--selftest` PASS with identical numbers, and both fixtures still nest.

---

### Phase 4 — Import dialog, part model, and strategy explanations

**Scope.** The mockup, on top of Phase 1's no-CSV runner and Phase 2's per-part preview.

```
┌──────────────────────────────────────────────────────────┐
│  [+]                                   Parts to nest   X │
│ ┌──────────────┬───────────────────────────────────────┐ │
│ │ Part - 1     │                                       │ │
│ │ 0 nested /10 │        3D preview of the              │ │
│ │ ─────────    │        selected part                  │ │
│ │ Part - 2     │                                       │ │
│ │ 0 nested /4  │                                       │ │
│ └──────────────┴───────────────────────────────────────┘ │
│                              [ Cancel ]      [ OK ]      │
└──────────────────────────────────────────────────────────┘
```

**Behaviour (all four locked):**
- `+` (top-left) → `OpenFileDialog`, `Multiselect = true`, filter `*.step;*.stp;*.iges;*.igs`.
- Each file becomes a row; recognition + preview fill label, measured length, and mesh.
- Clicking a row selects it and swaps the right-hand viewport to that part's mesh.
- **Double-click the quantity → inline edit.** `Enter`/focus-loss commits, `Esc` cancels, invalid reverts.
- **`0` = SKIP** (D-F): the row stays visible, greyed, excluded from the nest. **Separate remove action**
  deletes a row outright — two distinct affordances, because deleting by typing a number is a trap.
- A failed recognition stays visible **with its reason**; a part that silently vanishes is the failure
  mode this must not have.
- `OK` returns the rows; `Cancel` discards.
- Setup's primary action becomes **Import**; the parts-folder field and any CSV affordance are gone.

**Strategy explanations** (Phase 5 of the old draft, folded here because both touch the same two files).
Copy derived from the enum's own doc comments, not invented:
- *First fit decreasing* — longest parts first; each goes into the first bar with room. Fastest, most offcut.
- *Best fit decreasing* — longest first; each goes into the bar where it wastes least. Usually fewer bars.
- *Randomised best fit* — many seeded part orderings, best plan kept. Slowest, best yield; the same seed
  reproduces the plan.

A test asserts **every** `NestStrategy` member has a non-empty explanation, so a future member cannot ship
undocumented. That pins completeness, not wording.

**Files:** new `Views/ImportPartsWindow.xaml(.cs)`, new `ViewModels/ImportPartsViewModel.cs`, new
desktop `Models/PartImportRow.cs`; `Views/SetupView.xaml`, `ViewModels/SetupViewModel.cs`,
`Application/PrototypeOptions.cs` (an optional trailing imported-parts member), `Application/PrototypeRunner.cs`.

**Tests are ViewModel-level** (no fragile UI automation): 3 files → 3 rows in order; a failure row carries
a reason and is excluded from OK; commit/revert/`0`-skips; OK with quantities 3 and 1 yields the right
`PartImport[]`; Cancel changes nothing; remove deletes only that row.

**Gate:** a manual run nests a job built **entirely** from the dialog, **with no CSV on disk**, and the
report names every part with its quantity.

---

## 4. The one architectural question, answered

**The dialog must preview a part that has not been placed yet.** Every existing tessellation path
(`PartExporter.BuildMeshBodies:952`) works on *placed* solids inside an export run; there is no verb that
says "mesh this one source file". The Desktop cannot do it itself — it has zero `PackageReference` and must
never reference OCCT, which is exactly what forces WPF Media3D.

So Phase 2 adds a **third worker verb**, reusing the existing `PreviewBodyMesh` DTO and JSON so the desktop
side is already-tested code and no new parser is written. This is the one genuinely new capability, and it
is now mandatory (D-E locked) rather than optional.

---

## 5. Risks

| Risk | Mitigation |
|---|---|
| **Retheme breaks `--selftest` pixel counts** | Phase 3 runs `--selftest` before and after; the counts are shape-based, verified rather than assumed |
| **CSV removal touches 81 references in 18 files** | Phase 1 is its own phase with its own gate; only 2 files are about CSV *format*, the rest just pass a path |
| **The SQ byte-identical `plan.json` gate cannot survive Phase 1** | It is replaced by explicit value assertions (stocks 4, placements 19, `commonCuts=5`, `remnantMm=4474`). Asserting a hash that must change would be a false gate |
| **`PrototypeOptions` is a positional record with many call sites** | New member is an **optional trailing** parameter; grep the construction count and assert it in the task |
| **Editing a core record ripples into test fixtures** | Desktop keeps its own row model; the Application-side `PartImport` stays minimal and additive |
| **Per-part preview is slow on many parts** | Phase 2 measures it; the dialog then previews lazily on row select vs batch — decided by the measurement |
| **Double-click editing is unverifiable by unit test** | Test the ViewModel commands (commit/revert/skip/remove), not the mouse gesture; the gesture is one manual check in the gate |
| **A part silently vanishing on recognition failure** | Explicitly forbidden: the row stays with its reason visible |

## 6. Out of scope

- CAM-native export, IGES preview, IPE profiles (existing locked decisions).
- Changing the nesting kernel itself — part lists and quantities only.
- Multi-window/tabbed shell redesign; the dialog is modal to setup.

## 7. Resolved decisions

All six are locked (see §2). One consequence worth stating plainly, since it changes a long-standing
gate: **removing the cutting list retires the byte-identical `plan.json` check for the tube fixtures.**
The CSV length was a warning fact stored in the plan, so its removal necessarily changes the JSON. The
replacement gate asserts the *numbers that matter* (4 stocks, 19 placements, 5 common cuts, 4474 mm
remnant) instead of a hash — asserting a hash that must change would be a false gate, and silently
loosening it without saying so would be worse.

One open question remains, and it is cosmetic: **should the row show "0 nested" at all before a run?**
The mockup shows it. Since the dialog closes on OK, a live nested count is not meaningful there, so the
plan reads it as a pre-run state ("0 of 10 requested"). Say if you want it to mean something else.
