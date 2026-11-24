# Sub-plan — Job Setup Phase 4: Import Parts dialog, explicit file list, and strategy explanations

Parent brief: `.hermes/plans/briefs/jobsetup-p4.md` (read in full).
Parent plan: `.hermes/plans/2026-11-22_110700-job-setup-import-dialog.md` §Phase 4.
Branch `feat/occtsharp`, HEAD **`9aa9a1a`** (with Phase 3 theme changes staged in the index, untouched/uncommitted per user instruction).
Written **before** any edit to `src/` or `tests/`.

---

## 0. Where the brief is wrong or incomplete, verified against source

| Brief claim | Reality (measured at `9aa9a1a` + staged Phase 3) | Evidence |
|---|---|---|
| §3: "`Controls/NestViewport.cs` is the reusable WPF `Viewport3D` control; `PreviewViewModel` + `PreviewSceneBuilder.Build` already turn a mesh into a scene." | `PartPreviewMesher.ToPartFrame` centres single-part vertices on the origin (`X ∈ [-L/2, +L/2]`, `Frame = "part"`), whereas `NestViewport` assumes stock-frame `[0, L]`, draws a stock envelope `[0, L]`, computes remnant `L - (StartMm + L) = L/2` (drawing a bogus half-part remnant leaf), and clamps camera `centreX` to `[0, L]`. | `PartPreviewMesher.cs:21-25, 224-234`; `NestViewport.cs:309, 349-358, 497` |
| §4: Preferred Route 1 ("Reuse `Quantities` and pass a directory when the selection is one folder"). | Route 1 fails even inside a **single** folder whenever the operator picks a **subset** of files (e.g. 3 of 7 STEPs in `STEP/`) or **removes** a row in the dialog: `PartDirectory.Discover(folder)` finds all 7 files and `PartDirectory.Select` defaults unlisted files to quantity 1, silently nesting unselected/removed parts. It also cannot represent multi-folder selections or mixed STEP+IGES picks. **Route 2** (`ImmutableArray<string> PartFiles = default` trailing optional member on `PrototypeOptions`) is required. | `PartDirectory.cs:52-93, 150-164`; `PrototypeRunner.cs:50-52` |
| §7: "Suite counts before this phase: Domain 246 \| Cli 123 \| Desktop 81 \| Isolation 90 \| Import 118 (Phase 3 will have moved Desktop's count; re-read it, do not assume 81)." | Re-read from Phase 3 logs (`out/p3-fi-Desktop.log`): **Desktop is 88** (not 81; Phase 3 added 7 tests in `ThemePaletteTests.cs`). | `out/p3-fi-Desktop.log` |
| §1–§5 (omitted from brief, present in parent plan §Phase 4) | Parent plan folded **strategy explanations** (copy from `NestStrategy` doc comments + completeness test over `Enum.GetValues<NestStrategy>()`) into Phase 4 because both touch `SetupView.xaml` and `SetupViewModel.cs`. Included in this sub-plan so nothing from the parent plan is dropped. | `2026-11-22_110700-job-setup-import-dialog.md:201-209` |
| §3: "`ThemePaletteTests` polices palette keys across views" | `ThemePaletteTests` maintains an explicit `ViewFiles` array (T1) and a `screens` probe count `Assert.Equal(7, screens.Count)` (T6), plus a wildcard `*.xaml` hex-literal scan (T2). Adding `Views/ImportPartsWindow.xaml` requires zero hex literals, merging `Palette.xaml` inside `<Window.Resources>`, and registering the new window in T1 and T6. | `ThemePaletteTests.cs:36-46, 151-172, 327-386` |

---

## 1. Design

### 1.1 Route 2 for explicit file selection (`TPNA_V2.Application`)

- **`PrototypeOptions.cs`**: append trailing optional member `ImmutableArray<string> PartFiles = default`.
  - All existing positional/named callers (`Cli/Program.cs`, `SmokeRun.cs`, tests) remain source- and behaviour-compatible.
- **`PartDirectory.cs`**: add `public static IReadOnlyList<string> FromFiles(ImmutableArray<string> partFiles)`:
  - Refuses default/empty list (`InvalidOperationException`).
  - Verifies every path is non-blank and exists on disk (`FileNotFoundException` naming the missing file).
  - Normalises to `Path.GetFullPath` and refuses duplicate stems (case-insensitive, identical rule to `Discover`, because `Quantities` and `PartDefinitionId` key by stem).
  - Preserves the caller's order.
- **`PrototypeRunner.cs`**: at the single discovery site (`lines 50-52`):
  - `options.PartFiles.IsDefault` → `PartDirectory.Discover(options.PartsDirectory, options.Format)` (**unchanged**).
  - `!options.PartFiles.IsDefault` → `PartDirectory.FromFiles(options.PartFiles)` → fed into the exact same `PartDirectory.Select(discovered, options.Quantities)`.
  - Progress `"resolving"` reports `options.PartsDirectory` when non-empty, else `$"{options.PartFiles.Length} selected files"`.
- **`PartInspectionService.cs`** (new, `TPNA_V2.Application`, references Domain + Isolation only — zero Geometry/OCCT):
  - `PartRecognitionInfo(bool Succeeded, string ProfileLabel, double? LengthMm, string? FailureReason)`.
  - `InspectBatchAsync(IReadOnlyList<string> filePaths, string workerPath, TimeSpan timeout, CancellationToken ct)` runs ONE `IsolatedPartRecognizer.RecognizeBatchAsync` batch for all picked files (avoiding N separate worker startups), then evaluates `BindingDecision.Evaluate(PrototypeRunner.FactsOf(def))` and formats `PrototypeRunner.CrossSectionLabel(def.CrossSectionIdentity)`.
  - Failed recognition or non-`PlacementReady` binding produces `Succeeded = false` with the exact named reason (never silently dropped).
- **`StrategyCatalog.cs`** (new, `TPNA_V2.Application`):
  - Maps every `NestStrategy` enum value to `(NestStrategy Strategy, string Key, string DisplayName, string Description)` with copy derived from `NestingOptions.cs` doc comments.
  - Provides `For(NestStrategy)` and `DescriptionForKey(string)` so both `SetupViewModel` and tests read the single table.

### 1.2 Part-frame 3D preview (`TPNA_V2.Desktop`)

- **`PreviewSceneView`** (`ViewModels/PreviewViewModel.cs`): append optional `bool IsPartFrame = false`.
- **`PreviewSceneBuilder`**: add `BuildPart(PreviewMeshFile file)` returning a `PreviewSceneView` with `IsPartFrame = true` (empty `SharedCutsXmm`).
- **`NestViewport.cs`**:
  - When `scene.IsPartFrame` is true:
    - `Rebuild()` skips `AddEdges`, `AddRemnant`, and stock seams (draws lights + part body mesh only).
    - `FitWholeBar()` calls `FitWindow(-scene.LengthMm / 2, Math.Max(1, scene.LengthMm))` so `_targetX = 0`.
    - `UpdateCamera()` clamps `centreX` to `[-scene.LengthMm / 2, scene.LengthMm / 2]` instead of `[0, scene.LengthMm]`.
  - When `scene.IsPartFrame` is false (default): behaviour is **identical** to before; all 7 `--selftest` counts stay unchanged.

### 1.3 Import Parts dialog (`TPNA_V2.Desktop`)

- **`Models/PartImportRow.cs`**:
  - `PartRowStatus` (`Measuring`, `Ready`, `Failed`).
  - `PartImportRowSnapshot` (immutable snapshot carried across dialog reopen so skipped/failed rows survive if the operator re-opens Import).
  - `ImportPartsResult(IReadOnlyList<SelectedPart> SelectedParts, ImmutableArray<PartImportRowSnapshot> Rows)`:
    - `PartFiles` and `Quantities` derived directly from `SelectedParts` (the output of `PartDirectory.Select`).
- **`ViewModels/PartImportRowViewModel.cs`**:
  - Holds `FilePath`, `FileName`, `Stem`, `Status`, `ProfileLabel`, `LengthMm`, `FailureReason`, `Quantity` (default `1`, bounds `0..9999`), `IsEditingQuantity`, `QuantityDraft`, and cached `PartPreviewOutcome? CachedPreview`.
  - Derived display properties: `IsMeasuring`, `IsFailed`, `IsSkipped` (`!IsFailed && Quantity == 0`), `QuantityDisplay` (`"Skipped (0)"` when skipped, `"0 nested / N"` otherwise), `Subtitle` (`"Measuring…"` / `"<Profile> · <Length> mm"` / `FailureReason`).
  - Methods: `BeginEditQuantity()`, `CommitEditQuantity()`, `CancelEditQuantity()`, `ApplyRecognition(PartRecognitionInfo)`.
  - Invalid/negative/`>9999`/non-numeric draft reverts `QuantityDraft` to `Quantity` and closes edit mode. `0` sets `Quantity = 0` (`IsSkipped = true`) and **keeps** the row.
- **`ViewModels/ImportPartsViewModel.cs`**:
  - Injected delegates (no WPF dialog / no worker hardcoded in VM):
    - `Func<IReadOnlyList<string>?> pickFiles`
    - `Func<IReadOnlyList<string>, CancellationToken, Task<IReadOnlyList<PartRecognitionInfo>>> recognizeParts`
    - `Func<string, CancellationToken, Task<PartPreviewOutcome>> loadPreview`
    - `SynchronizationContext? uiContext = null` (null in unit tests → inline execution; `SynchronizationContext.Current` in the window → UI thread marshaling)
    - `IReadOnlyList<PartImportRowSnapshot>? initialRows = null`
  - Commands:
    - `AddFilesCommand` (`+` top-left): invokes `pickFiles()`, appends rows in selection order (exact duplicate path focuses existing row; different path with colliding stem becomes a visible `Failed` row with named reason), kicks off non-blocking recognition batch, auto-selects first newly added row if nothing selected.
    - `RemoveRowCommand`: deletes the given row (or `SelectedRow`) from `Rows`. Distinct from skip (`Quantity = 0`).
    - `ConfirmCommand` (`OK`): commits any active edit, hands ready rows' `(paths, quantities)` directly to **`PartDirectory.Select(readyPaths, readyQuantities)`** (so `0` skips via `PartDirectory.Select` rather than a reimplemented filter), sets `Result`, raises `CloseRequested(true)`. Disabled while `IsMeasuring` or `ActivePartCount == 0` with `ConfirmHint` explaining why.
    - `CancelCommand` (`Cancel`): sets `Result = null`, raises `CloseRequested(false)`.
    - `ResetPreviewCommand`: raises `ResetPreviewRequested`.
  - Preview loading & per-row cache:
    - Changing `SelectedRow` checks `row.CachedPreview` first: on cache hit, builds `PreviewScene` immediately without invoking `loadPreview`.
    - On cache miss, bumps `_previewGeneration`, shows `"Loading 3D preview…"`, awaits `loadPreview(row.FilePath, ct)`, caches the outcome on `row`, and applies it to the viewport only if `_previewGeneration` still matches `SelectedRow`.
    - On unavailable outcome, displays `outcome.Reason` (never blank, never throws).
  - `Dispose()` cancels any in-flight recognition/preview CTS when the window closes.
- **`Views/ImportPartsWindow.xaml(.cs)`**:
  - Modal window matching the mockup:
    - Top bar: `+` button (`AutomationProperties.Name="Add part files"`, `ToolTip="Add STEP or IGES part files"`) on the left, title `"Parts to nest"` on the right.
    - Two-column body:
      - Left pane (`ListBox` of `Rows`, `Del` deletes selected row when not editing text): row shows `Stem`, `Subtitle` (profile + length / measuring / failure reason badge), double-clickable quantity (`0 nested / N` or `Skipped (0)`) switching to an inline `TextBox` (`Enter` commits, `Esc` cancels, `LostFocus` commits), and an explicit remove button (`×`, `AutomationProperties.Name="Remove part"`).
      - Right pane: `NestViewport` bound to `PreviewScene` + header with selected part name / stats / `Reset view` button + honest status/unavailable overlay when no scene is present.
    - Bottom bar: `ConfirmHint` / summary on the left, `Cancel` and `OK` buttons on the right.
  - Zero hex literals; merges `Themes/Palette.xaml` inside `<Window.Resources>` and uses `Background="{DynamicResource SurfaceBrush}"` so `ThemePaletteTests` T1, T2, and T6 all pass.

### 1.4 Setup screen wiring (`SetupViewModel.cs`, `SetupView.xaml`, `ShellViewModel.cs`, `MainWindow.xaml.cs`)

- **`SetupViewModel`**:
  - Add optional trailing constructor parameter `Func<IReadOnlyList<PartImportRowSnapshot>, ImportPartsResult?>? importParts = null` (keeps every existing constructor call compiling unchanged).
  - Add `ImportPartsCommand`, `ImportedRows`, `HasImportedParts`, `PartsSummary`, `StrategyOptions`, `StrategyDescription`.
  - When `ImportPartsCommand` receives a non-null `ImportPartsResult`: stores the imported selection, updates `PartsDirectory` to the common parent folder (or first file's folder) for `RecentJob`/settings, updates `PartsSummary` (e.g. `"3 parts · 14 pieces"`), refreshes `CanRun` and `ValidationMessage`.
  - `BuildOptions()`:
    - When `HasImportedParts` is true: sets `PartFiles = _importedResult.PartFiles`, `Quantities = _importedResult.Quantities`.
    - When `HasImportedParts` is false: preserves `PartFiles = default`, `Quantities = default` (legacy directory mode for existing tests and saved settings).
- **`SetupView.xaml`**:
  - Row 0 ("Parts"): replaces the editable `PartsDirectory` TextBox + `Browse…` button with a read-only summary well (`PartsSummary`) and an **Import parts…** button (`ImportPartsCommand`).
  - Row 7 ("Strategy"): ComboBox bound to `StrategyOptions` (`DisplayMemberPath="DisplayName"`, `SelectedValuePath="Key"`, `SelectedValue="{Binding Strategy}"`) with a wrapped muted description `TextBlock` bound to `StrategyDescription` directly below it.
- **`ShellViewModel.cs` & `MainWindow.xaml.cs`**:
  - `ShellViewModel` accepts optional `importParts` delegate and forwards it to `SetupViewModel`.
  - `MainWindow` wires `ShowImportDialog`, which opens `ImportPartsWindow` with `Microsoft.Win32.OpenFileDialog(Multiselect = true)`, `PartInspectionService.InspectBatchAsync`, and `IsolatedPartPreviewer.PreviewAsync`.

---

## 2. Files

### Added
- `src/TPNA_V2.Application/PartInspectionService.cs`
- `src/TPNA_V2.Application/StrategyCatalog.cs`
- `src/TPNA_V2.Desktop/Models/PartImportRow.cs`
- `src/TPNA_V2.Desktop/ViewModels/PartImportRowViewModel.cs`
- `src/TPNA_V2.Desktop/ViewModels/ImportPartsViewModel.cs`
- `src/TPNA_V2.Desktop/Views/ImportPartsWindow.xaml`
- `src/TPNA_V2.Desktop/Views/ImportPartsWindow.xaml.cs`
- `tests/TPNA_V2.Desktop.Tests/ImportPartsViewModelTests.cs`
- `tests/TPNA_V2.Desktop.Tests/StrategyCatalogTests.cs`

### Changed
- `src/TPNA_V2.Application/PrototypeOptions.cs` (trailing optional `PartFiles`)
- `src/TPNA_V2.Application/PartDirectory.cs` (`FromFiles`)
- `src/TPNA_V2.Application/PrototypeRunner.cs` (consume `PartFiles` when non-default)
- `src/TPNA_V2.Desktop/ViewModels/PreviewViewModel.cs` (`IsPartFrame`, `PreviewSceneBuilder.BuildPart`)
- `src/TPNA_V2.Desktop/Controls/NestViewport.cs` (part-frame rendering & camera centring)
- `src/TPNA_V2.Desktop/ViewModels/SetupViewModel.cs` (Import wiring, `PartsSummary`, `StrategyOptions`, `StrategyDescription`)
- `src/TPNA_V2.Desktop/Views/SetupView.xaml` (Import button + summary, strategy description)
- `src/TPNA_V2.Desktop/ShellViewModel.cs` (optional `importParts` delegate)
- `src/TPNA_V2.Desktop/MainWindow.xaml.cs` (wire `ImportPartsWindow` + `OpenFileDialog` + worker services)
- `tests/TPNA_V2.Cli.Tests/PartDirectoryTests.cs` (`FromFiles` tests)
- `tests/TPNA_V2.Cli.Tests/PartSelectionWiringTests.cs` (`PrototypeRunner` explicit `PartFiles` wiring tests)
- `tests/TPNA_V2.Desktop.Tests/ThemePaletteTests.cs` (register `ImportPartsWindow.xaml` in T1 and T6)

---

## 3. TDD RED → GREEN test plan

1. **Application tests (`TPNA_V2.Cli.Tests`)**:
   - `FromFiles` accepts files from multiple directories in order, refuses empty, refuses missing file by name, refuses duplicate stems across folders.
   - `PrototypeRunner` with explicit `PartFiles` across two folders + `Quantities` (including `0` skip) requests ONLY the non-skipped explicit files and ignores unpicked sibling files in those folders.
   - `PrototypeRunner` with default `PartFiles` preserves directory discovery unchanged.
2. **Import Parts ViewModel tests (`TPNA_V2.Desktop.Tests/ImportPartsViewModelTests.cs`)**:
   - `+` accepting 3 files yields 3 rows in selection order.
   - A recognition failure yields a row carrying a non-empty reason AND the `OK` payload excludes it.
   - Quantity commit/revert: valid number sets it; non-numeric / negative reverts; `Esc` reverts; `0` marks row skipped AND keeps it in `Rows`.
   - Remove deletes the row; skip (`0`) keeps it.
   - `OK` with `{A×3, B×1, C×0}` yields `SelectedParts` `{A:3, B:1}` and omits `C` via `PartDirectory.Select` (and refuses/disables when all rows are skipped).
   - `Cancel` leaves `Result == null` and `SetupViewModel` unchanged.
   - Selecting a row loads its mesh **once** (re-selecting hits cache; `loadPreview` call count == 1).
   - Unavailable preview surfaces its named reason and leaves `PreviewScene == null`.
   - `SetupViewModel` receiving `ImportPartsResult` updates `PartsSummary`, enables `Run`, and builds `PrototypeOptions` with `PartFiles` and `Quantities`.
   - Offscreen STA render test for `ImportPartsWindow` with synthetic part mesh (verifies `NestViewport` builds 1 body and non-blank render, zero missing resources).
3. **Strategy completeness tests (`TPNA_V2.Desktop.Tests/StrategyCatalogTests.cs`)**:
   - Every `Enum.GetValues<NestStrategy>()` member has a non-empty display name, CLI key, and explanation; `SetupViewModel.StrategyDescription` updates when `Strategy` changes.

---

## 4. Mutation checks

- **M1 (skip vs remove):** make setting quantity `0` remove the row from `Rows` → skip test fails.
- **M2 (cache bypass):** skip checking `row.CachedPreview` in `ImportPartsViewModel` → cache-hit test fails (`Expected: 1, Actual: 2`).
- **M3 (failed row leaks into OK):** stop excluding failed rows before calling `PartDirectory.Select` → recognition-failure test fails.
- **M4 (`PartFiles` ignored by `PrototypeRunner`):** revert `PrototypeRunner` to always call `PartDirectory.Discover` → multi-folder / subset `PartSelectionWiringTests` fail.

---

## 5. Definition of done

1. RED observed before production edits, then GREEN across all 5 fast suites (Domain, Cli, Isolation, Import, Desktop).
2. `ThemePaletteTests` T1–T6 green including `ImportPartsWindow.xaml` (zero hex literals outside `Palette.xaml`).
3. `--selftest` PASS with all 7 counts identical to pre-change baseline.
4. Real-worker end-to-end check: nest a job built from explicit `PartFiles` + `Quantities` (no CSV, subset/multi-folder) and preview a real fixture part through `IsolatedPartPreviewer` → `PreviewSceneBuilder.BuildPart` → `ImportPartsWindow` offscreen render, visually inspected.
5. All four mutations (M1–M4) verified red, then restored green.
6. Explicit Phase 4 files staged; **no commit** (Phase 3 stays staged cleanly as left).
