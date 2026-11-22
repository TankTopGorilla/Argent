# Brief — Job Setup Phase 3: palette + vibrant theme foundation

**Repo** `C:/Users/Berke/Desktop/TPNA_V2`, branch `feat/occtsharp`, HEAD `53bcf4d`.
Parent plan: `.hermes/plans/2026-11-22_110700-job-setup-import-dialog.md` §Phase 3.
**You own this phase.** Write `.hermes/plans/briefs/jobsetup-p3-subplan.md` BEFORE any edit.

---

## 1. Goal

The user asked for *"the color choices to be better and more vibrant."* Today there is **no theme at
all**: `App.xaml` is 7 lines with no `ResourceDictionary`, and every view hardcodes hex literals. So this
is not a tweak — it is introducing a single palette and converting the views to use it.

The end state: one `Palette.xaml` with named brushes, every view referencing keys, and a look that reads
clearly on a workshop screen.

## 2. Verified starting point

- `src/TPNA_V2.Desktop/App.xaml` — 7 lines, `<Application …>` with **no** `ResourceDictionary`, no
  `StartupUri` (Program.Main owns entry so `--selftest` is seen before any window).
- Colours are inline literals per view, e.g. `Background="#E5E7EB"`, `BorderBrush="#E5E7EB"` in
  `SetupView.xaml`. Same pattern in `RunView`, `ResultsView`, `PreviewView`, `ExportView`,
  `Controls/StockBar.xaml`.
- `--selftest` asserts derived counts (`SelfTest.cs:91-101`): 4 stock bars, 19 part rects, 4 track rects,
  1 shared-cut mark, 3 preview bodies, 76 preview triangles. **These are shape-derived, not colour-derived**
  — verify that, do not assume it.
- `Controls/NestViewport.cs` builds `Viewport3D` in code and sets material colours there.

## 3. Scope

1. New `src/TPNA_V2.Desktop/Themes/Palette.xaml` — a `ResourceDictionary` of **named** `SolidColorBrush`
   (and a few `Color`) keys: surface/panel/rail backgrounds, text primary/secondary, accent, and the
   semantic set (nested / blocked / review / warning / ok).
2. Merge it in `App.xaml`.
3. Convert the 5 views + `Controls/StockBar.xaml` + `Controls/NestViewport.cs` to reference keys.
   **No hex literals left in the views** — grep for `#` should find none outside `Palette.xaml`
   (a colour inside a gradient or an alpha-composited overlay is acceptable if you say why).
4. Pick values that are **vibrant but legible**: a workshop screen is often viewed at an angle under
   glare. Keep body text at high contrast, and make the semantic colours distinguishable for the common
   forms of colour-vision deficiency (do not rely on red/green alone — pair with an icon or a label).

## 4. Tests

1. **Every brush key referenced resolves.** Enumerate the keys used across the views and assert each
   exists in `Palette.xaml`. A typo in a `DynamicResource` key fails silently at runtime (the brush is
   simply absent), so this test is the only automated guard.
2. **No stray hex in views:** a test scans the view `.xaml` files for `#` colour literals and fails,
   pinning the "single source of colour" rule against a later edit.
3. Existing `Desktop.Tests` render tests stay green; `--selftest` numbers unchanged.

## 5. Gate

- `--selftest` **PASS** with the identical numbers (4 / 19 / 4 / 1 / 3 / 76).
- Both real fixtures still nest from the CLI (the theme must not touch logic — prove it).
- Launch the GUI on the local display and **look at it**: take a screenshot of the setup screen and
  confirm the result actually reads as vibrant and legible. Report what you changed and include the
  screenshot path. A palette nobody looked at is not finished.

## 6. Rules

- **Do not change layout yet** — that is Phase 4. Colours and resource keys only. If a colour change
  forces a layout tweak, keep it minimal and say so.
- **Do not add a `PackageReference`.** No theme libraries; WPF built-ins only.
- **`TestFiles/` is read-only.** Scratch to `out/`.
- **Redirect long output** to a file; never pipe through `grep`/`tail`.
- Stage explicit paths; **do not commit**.
- Pre-existing: ~30 build warnings live in TEST sources (not yours). One pre-existing red:
  `IsolatedWorkerRealTests.ProseJunkStepIsHandledInsideTheChildProcessOnly`.

## 7. Report back

1. Sub-plan path, and every place this brief was wrong.
2. RED line, then GREEN.
3. The palette table you chose (key → hex → purpose), and the contrast reasoning for text and for the
   semantic states.
4. The screenshot path and what it shows.
5. Each mutation (e.g. remove one key, add a stray hex) and which test caught it.
6. Anything unverified — mark it **UNVERIFIED**.
