# Sub-plan — Job Setup Phase 3: one palette, every view converted

Parent brief: `.hermes/plans/briefs/jobsetup-p3.md` (read in full).
Parent plan: `.hermes/plans/2026-11-22_110700-job-setup-import-dialog.md` §Phase 3.
Branch `feat/occtsharp`, HEAD **`aa9e188`** (tracked tree clean apart from untracked docs/plans).
Written **before** any edit to `src/` or `tests/`. Supersedes an abandoned draft of this file whose
palette numbers were never measured; the draft is archived at `out/p3-subplan-superseded-draft.md` and
nothing from it is reused.

---

## 0. Where the brief is wrong, measured at `aa9e188`

| Brief claim | Reality | Evidence |
|---|---|---|
| "HEAD `53bcf4d`" | `aa9e188` — the brief's own docs commit. Only the brief moved, so its line numbers hold. | `git log` |
| §3.3 / §2: "`Controls/NestViewport.cs` … **sets material colours there**", "convert to reference keys" | `NestViewport.cs` has **no colour literal**. All five materials come from `PreviewPalette` (`Recognition.Isolation/Export/PreviewPalette.cs`), a WPF-free `0xAARRGGBB` table: `CutArgb` L307, `SeamArgb` L319, `ArgbAt` L330, `WasteArgb` L352, `TrackArgb` L370. The file the brief never names is the one that actually holds the 3D colours. | read of both files |
| §3: "Convert the 5 views + `Controls/StockBar.xaml`" | `MainWindow.xaml` carries **4** more literals (rail `#111827`, rail text `#E5E7EB`, rail muted `#9CA3AF`, window `#F3F4F6`), and `Controls/StockBarItem.cs:30` builds a 5th in code (`#92400E`). Convert only the listed files and the screenshot shows the old grey rail beside new content — the exact half-themed result this phase exists to prevent. | grep + read |
| §4.1: "A typo in a `DynamicResource` key fails silently at runtime" | True only if the views use `DynamicResource`. They must use `{StaticResource}`: `Desktop.Tests` constructs `new SetupView()` with **no `Application`**, so an unresolved `StaticResource` throws a named load error — loud, not silent. I use `StaticResource` throughout and merge the palette into each view so a view is self-contained. The brief's test is kept as the second line of defence. | `SetupViewRenderTests.cs:48`, `PreviewViewRenderTests.cs:44` |
| §2: "`--selftest` asserts derived counts (`SelfTest.cs:91-101`)" | Those are the **report lines**; the assertions are `SelfTest.cs:77-81`. Immaterial, noted for accuracy. | read |
| (not in the brief) | `App.xaml` **cannot** gain resources on its own: `Program.Main` calls `app.Run(new MainWindow())` and **never** `InitializeComponent()`, because today's `App.g.cs` has nothing to initialise. Adding a merged dictionary without adding that call leaves `Application.Resources` empty. | `App.g.cs:40-52`, `Program.cs:19-23` |
| (not in the brief) | The **old** semantic set is not merely dull, it is broken: `Review` and `Warning` are the **literal same colour** `#F59E0B` (dE 0.00), and all four state edges sit at **1.93–2.41:1** against their own wash — below the 3.0 non-text floor. | `out/p3-old-vs-new.log` |

**The brief's central claim** (that the seven `--selftest` counts are shape-derived) is traced in §5 and
re-measured after the change.

---

## 1. Design

### 1.1 One palette file, merged twice on purpose

`src/TPNA_V2.Desktop/Themes/Palette.xaml` — a `ResourceDictionary` of
`<SolidColorBrush x:Key="…Brush" Color="#RRGGBB" po:Freeze="True"/>`, one uniform shape so a test can
parse it with `XDocument` without loading WPF.

- Merged in `App.xaml` (the brief's requirement; covers `MainWindow` chrome and the future
  `ImportPartsWindow`).
- **Also** merged in each of the 5 views + `StockBar.xaml` + `MainWindow.xaml`. Reason: the test
  project instantiates views with no `Application`, so an app-only merge makes every `StaticResource`
  throw there. A per-view merge is one line, keeps the single-*file* rule, and makes the failure mode
  "wrong in one place, loudly" rather than "colourless everywhere, silently". Cost: one extra frozen
  brush instance per view — not a performance fact.

### 1.2 `Themes/Palette.cs` — typed access for code-built colours

`public static class Palette` with `Color(key)` and `Brush(key)`, loading via
`pack://application:,,,/TPNA_V2.Desktop;component/Themes/Palette.xaml` (assembly-qualified, so it does
not depend on `Application.ResourceAssembly` — in the test host that is **not** the Desktop assembly).
`Brush` returns frozen instances; an unknown key **throws naming the key**.

### 1.3 The 3D colours stay in one table with the 2D colours

`PreviewPalette` (WPF-free, must stay WPF-free) keeps the ARGB integers; `Palette.xaml` holds the
brushes. Both move to the same values, and **T3 asserts they agree** — that is what keeps "a part
cannot be one colour in the bar and another in the viewport" true across a palette change.
`PreviewPalette.cs` is a colour table, not logic. It is consumed only as `ColourKeyFor(...)` by
`PartExporter`/`PartPreviewMesher` (an index, never the ARGB), so no payload byte moves.

### 1.4 The palette (49 keys)

Contrast = WCAG 2.1 relative luminance. Floor = **7.0** body text (glare costs contrast; AA is only
4.5), **4.5** muted, **3.0** semantic edge. CVD = Machado-2009 severity-1.0 simulation, CIE76 ΔE.
Every number is produced by `out/p3-palette-final.py` → `out/p3-palette-math.txt`; none hand-typed.

| Key | Hex | Purpose | Measured |
|---|---|---|---|
| `SurfaceBrush` | `#E9EEF9` | screen background | 16.38 with primary text |
| `PanelBrush` | `#FFFFFF` | cards, input wells | — |
| `PanelSunkenBrush` | `#F2F6FE` | rack well, alternating grid rows | — |
| `RailBrush` | `#080F1E` | nav rail | 16.43 with rail text |
| `RailRaisedBrush` | `#18223D` | rail hover | 14.20 |
| `HairlineBrush` | `#C6D2E8` | decorative borders | 1.52 (carries no text) |
| `HairlineStrongBrush` | `#7487A8` | borders that must read | **3.64** |
| `GridLineBrush` | `#DCE5F5` | data-grid rules | decorative |
| `TextPrimaryBrush` | `#07101F` | headings, values | **19.04** panel / 16.38 surface |
| `TextSecondaryBrush` | `#2E3C56` | field labels | **11.07** / 9.52 |
| `TextMutedBrush` | `#4F5A72` | captions, hints | **6.91** / 5.95 |
| `TextOnAccentBrush` | `#FFFFFF` | label on accent / danger | **7.64** / 6.90 |
| `RailTextBrush` | `#EBF1FC` | rail items | **16.43** |
| `RailMutedBrush` | `#A3B6D8` | rail subtitle | **9.08** |
| `DisabledSurfaceBrush` | `#DDE4F2` | disabled fill | — |
| `DisabledBorderBrush` | `#B9C6DE` | disabled edge | — |
| `DisabledTextBrush` | `#3E4A60` | disabled label | **6.99** (old pair was 4.7) |
| `ControlBrush` | `#E4EAF7` | secondary button (Browse / Back / Remove / Reload) | label 9.18, edge 3.02 |
| `AccentBrush` | `#1B3FD8` | primary action | 7.64 with white; C\* 92.6 |
| `AccentHoverBrush` | `#1533AE` | hover | — |
| `AccentPressedBrush` | `#102582` | pressed | — |
| `AccentSoftBrush` | `#D3DEFF` | accent tint | — |
| `FocusRingBrush` | `#2A66F0` | focus outline | **4.93** |
| `DangerBrush` | `#B3122E` | cancel / destructive | 6.90 with white |
| `NestedFillBrush` | `#1D63D8` | nested part: 2D bar fill **and** 3D body | **4.58** on waste |
| `NestedSeamBrush` | `#04102A` | in-fill part edge; 3D seam | **3.44** on fill |
| `NestedSurfaceBrush` | `#D8E4FF` | nested wash | — |
| `NestedBorderBrush` | `#1D63D8` | nested edge (= the fill: one concept, one colour) | **4.30** on its wash |
| `NestedTextBrush` | `#05122E` | nested text | **14.54** |
| `WasteFillBrush` | `#E4EBF7` | unused length / capacity track | — |
| `TrackStrokeBrush` | `#B4C4DF` | track hairline | 1.47 (decorative) |
| `CutMarkBrush` | `#D32F2F` | shared-cut mark | **4.98** panel / 4.16 waste |
| `SeparatorBrush` | `#FFFFFF` | hairline between two parts | **5.49** on fill |
| `EnvelopeBrush` | `#4A5B78` | 3D stock envelope outline (where the bar ends) | **6.87** on a card |
| `NoticeSurfaceBrush` | `#DEE7F6` | cancelled-run banner wash | — |
| `NoticeBorderBrush` | `#31547E` | notice edge | **6.25** |
| `NoticeTextBrush` | `#08111F` | notice text | **15.19** |
| `BlockedSurfaceBrush` | `#FFD9E8` | blocked wash | — |
| `BlockedBorderBrush` | `#5E004E` | blocked edge | **10.30** |
| `BlockedTextBrush` | `#3E0322` | blocked text | **13.17** |
| `ReviewSurfaceBrush` | `#FBEFC8` | review wash | — |
| `ReviewBorderBrush` | `#BA7000` | review edge | **3.38** |
| `ReviewTextBrush` | `#312704` | review text | **12.85** |
| `WarningSurfaceBrush` | `#FBD5CC` | warning wash | — |
| `WarningBorderBrush` | `#8A0000` | warning edge | **7.45** |
| `WarningTextBrush` | `#350A02` | warning text | **12.96** |
| `OkSurfaceBrush` | `#D2FAEC` | ok wash | — |
| `OkBorderBrush` | `#007E68` | ok edge | **4.45** |
| `OkTextBrush` | `#02352A` | ok text | **12.05** |

### 1.5 Why these five semantic hues — and why hue is not the only signal

The search was run five times; each attempt rejected something, all logs kept in `out/`:

1. **Unconstrained max chroma** (`p3-optimize.log`) → pure blue `#0000FF` for all four states. Chroma
   alone cannot distinguish; hue is a design decision.
2. **Max chroma per hue band at one lightness** (`p3-hue2.log`) → worst deutan pair dE **10.03**.
   Saturated red/pink/gold/green all simulate to olive. **Lightness is the only channel no CVD removes.**
3. **dL\* ≥ 4 as a constraint over chroma-sorted pools** (`p3-joint.log`) → infeasible.
4. **Tiered search with a 7.0 contrast ceiling** (`p3-tiers.log`) → infeasible (feasible band 5 tiers).
5. **Tiered, no ceiling** → a set, but `Warning`/`Ok` collided at **20.99**. Re-searched `Ok` alone with
   a CVD-minimax objective (`p3-fix-ok.log`) → `#007E68`, lifting that pair to **35.47** at chroma 35.5.

Final CVD results over the four outcome states (floors: dE ≥ 22, dL\* ≥ 6, normal dE ≥ 25):

| | deutan | protan | tritan | L\* gap | normal |
|---|---:|---:|---:|---:|---:|
| worst pair | **35.47** (Warning/Ok) | **35.53** | **24.58** (Review/Warning) | **7.19** (Review/Ok) | **43.30** |

`Nested`'s edge is the part-fill blue **on purpose** (`p3-nested.log`): a nested part *is* the bar fill,
so making its badge green would give one concept two colours — the exact defect `PreviewPalette` exists
to prevent. Measured, it is also the safest: ≥56 dE normal and ≥47 deutan from every other state.

**Colour is never the only signal**, and this phase does not invent that pairing — it already exists:
`AttentionItem.Kind` is printed as text (`ResultsView.xaml:180`), the run failure is titled "The run
failed", the export badge reads "Written" / its failure text, and the preview block prints a sentence.
So the app is legible in greyscale today; the palette adds a redundant second channel. That is the
honest answer to "do not rely on hue alone": the redundant channel is a word, and it is already there.
The `Nested` state's word is "part", which the bar legend already prints.

**Text reasoning.** Body text sits at 11.1–19.0:1, muted at 6.9:1 — far above the 4.5 AA floor —
because a workshop screen is read off-axis under glare, which costs contrast. Nothing that carries text
falls below 5.9:1.

### 1.6 "Vibrant", measured

CIE Lab chroma, old → new: `NestedFill` 30.2 → **69.7**, `Accent` 80.1 → **92.6**, `Surface` 1.1 → 5.9
(the old surface was almost literally neutral grey), `BlockedBorder` 57.6 → 63.8, `CutMark` 72.5 → 74.4.
Two edges lose chroma — `Review` 78.8 → 65.3 and `Ok` 55.1 → 35.5 — and that is deliberate: their chroma
was bought with contrast failures (1.93–2.41 against their own wash) and, for `Ok`, a deutan collision
with `Blocked` at dE 15.40. It was traded for legibility, and the trade is stated rather than hidden.

---

## 2. Files

### Added
| File | Purpose |
|---|---|
| `src/TPNA_V2.Desktop/Themes/Palette.xaml` | the one colour table, 49 keys |
| `src/TPNA_V2.Desktop/Themes/Palette.cs` | `Palette.Color/Brush(key)` for code-built colours |
| `tests/TPNA_V2.Desktop.Tests/ThemePaletteTests.cs` | T1–T6 |

### Changed (colours only — no layout, no arrangement, no sizes, no wording)
`App.xaml` (merge) · `MainWindow.xaml` · `Views/{Setup,Run,Results,Preview,Export}View.xaml` ·
`Controls/StockBar.xaml` · `Controls/NestViewport.cs` (materials → `Palette.Color`) ·
`Controls/StockBarItem.cs` (`PartFill`, `SharedCutStroke` → `Palette`) · `Program.cs`
(`app.InitializeComponent()`) · `Recognition.Isolation/Export/PreviewPalette.cs` (values only) ·
`tests/TPNA_V2.Desktop.Tests/{StockBarItemTests,PreviewPaletteTests}.cs` (literal expectations follow
the colour).

### Explicitly NOT changed
- `HtmlReportWriter.PartFills` (`#4f7cac`, …) — the HTML report is a separate deliverable with its own
  table; changing it would move fixture report bytes for a colour nobody asked about in this phase.
- The lighting ARGBs in `NestViewport.Rebuild` (`0x66/0xCC/0x55` white) — illumination parameters with
  alpha, tuned against the materials, not chrome. This is the brief's "alpha-composited overlay"
  exception, named rather than hidden.
- `TestFiles/` (read-only), all layout, all sizes, all margins, all wording.
- `out/wip-ThemePaletteTests.cs` — not read, not reused, not restored.

---

## 3. RED list (observed before the production change)

Every test reads `Palette.xaml` **as text** (`XDocument`), so each fails on an **assertion**, not a
compile error, and the rest of the suite stays runnable throughout.

1. `T1 Every_resource_key_a_view_references_resolves_in_the_palette` — parse palette keys + per-file
   local `x:Key`s, require every `{StaticResource K}` / `{DynamicResource K}` in every Desktop `.xaml`
   to be in the union; also assert each palette entry is a `SolidColorBrush` carrying a `Color`.
   **RED:** `Palette.xaml` absent.
2. `T2 No_desktop_xaml_outside_the_palette_contains_a_hex_colour_literal` — **RED:** 101 literals
   (measured per file: Export 28, Results 27, Setup 24, Preview 21, Run 18, MainWindow 4, StockBar 3).
3. `T3 Palette_agrees_with_the_shared_preview_colour_table` — `NestedFill` / `NestedSeam` / `WasteFill`
   / `TrackStroke` / `CutMark` vs `PreviewPalette.*Argb`. **RED:** palette absent.
4. `T4 Body_text_and_semantic_pairs_meet_the_contrast_floors` — **RED:** palette absent.
5. `T5 The_four_outcome_states_stay_apart_under_three_colour_deficiencies` — **RED:** palette absent.
6. `T6 Every_view_loads_and_paints_itself_with_the_palette` — STA-load each view, read the root
   `Background`, require it to equal `SurfaceBrush`. **RED:** today the root is `#F3F4F6`.

No compile-RED is needed.

---

## 4. Mutations

| # | Mutation | Must be caught by |
|---|---|---|
| M1 | delete `OkBorderBrush` from `Palette.xaml` | T1 (unresolved key) + T6 (ExportView throws on load) |
| M2 | rename one view reference `OkBorderBrush` → `OkBrdrBrush` | T1 |
| M3 | re-add `Background="#F3F4F6"` to `SetupView.xaml` | T2 |
| M4 | `TextMutedBrush` → `#B9C3D6` (washes out) | T4 |
| M5 | `BlockedBorderBrush` → `#0C8F72` (collides with Ok under deutan) | T5 |
| M6 | `PreviewPalette.PartArgb` back to `0xFF4F7CAC` | T3 + `PreviewPaletteTests` |
| M7 | drop the palette merge from `SetupView.xaml` only | T6; T1 still passes — which is exactly why T6 exists |

---

## 5. How the `--selftest` counts are proven shape-derived (not assumed)

Each of the seven asserted values, traced to source:

- `stockBars` = `Descendants<StockBar>(resultsView).Count()` — one `StockBar` per `StockRow` in the
  fixture, 4 rows. Independent of any brush.
- `partRects` / `trackRects` / `sharedCutMarks` = `CountTagged<Rectangle>(bar, "part"|"track"|
  "cut-mark")` — `Tag` **string** comparisons over the visual tree, fed by `StockBarItem.FromSegments`,
  which yields one item per `StockBarSegment`. No `Brush` is read.
- `previewBodies` / `previewTriangles` = `NestViewport.BodyCount` / `.TriangleCount` — incremented once
  per `scene.Bodies` entry and by `body.TriangleCount` inside `Rebuild()`. Materials are **assigned**
  there but never counted.
- `previewCuts` = `CutCount`, incremented per `scene.SharedCutsXmm` station. Same reasoning.
- The only colour-sensitive value is `non-white-pixels`, which `AddArtifact` **reports** and `pass`
  never reads.

So a retheme cannot move the gate. Re-run after the change and diff literally against
`out/p3-pre/selftest.txt`.

---

## 6. Definition of done

1. T1–T6 green; `TPNA_V2.Desktop.Tests` green apart from the documented pre-existing red
   (`IsolatedWorkerRealTests.ProseJunkStepIsHandledInsideTheChildProcessOnly`, untouched).
2. All five suites green with unchanged counts: Domain 246 · Cli 123 · Desktop 81 (+6 new) ·
   Isolation 90 · Import 118.
3. `--selftest` **PASS** with the identical seven numbers, compared line-by-line against the pre-change
   capture in `out/p3-pre/selftest.txt`.
4. `grep -rn '#[0-9A-Fa-f]\{3,8\}'` over Desktop `.xaml` hits only `Themes/Palette.xaml`.
5. Both CLI fixtures still nest with the same numbers (the theme must not touch logic).
6. GUI launched on the local display; the setup screen screenshotted and **looked at**.
7. Each of M1–M7 red, then restored green.
8. Explicit paths staged; **no commit**.
