# Brief — Job Setup Phase 4: the Import Parts dialog

**Repo** `C:/Users/Berke/Desktop/TPNA_V2`, branch `feat/occtsharp`.
**You own this phase.** Write `.hermes/plans/briefs/jobsetup-p4-subplan.md` BEFORE any edit to `src/` or
`tests/`, then execute it.

---

## 1. Goal

Replace the "type a folder path" setup with an **Import** button that opens a modal window where the
operator picks part files, sees them listed, sets how many pieces of each, and previews any one of them
in 3D before nesting.

**User's words (authoritative):**
- *"add an import button where it opens a new window. Inside the window there will be plus icon on the top
  left corner. When user clicks them it would open a windows file select window with multiple selection
  available."*
- *"Left side (list) shows items that are going to be nested. when we click on the items, right side will
  show 3d preview of the items."*
- *"max quantity should be changable by double clicking on to it. This would eliminate the need of cutting
  list .csv file."*
- *"0 means skip this part. users should be able to remove them too but entering 0 means skip it."*
- *"we are going to preview per part in the import."*

## 2. What is already done — do not rebuild any of it

| Piece | Where | State |
|---|---|---|
| **CSV cutting list removed** — the parts directory *is* the part list | `Application/PartDirectory.cs`, commit `2ab942c` | done |
| Per-part quantities: `PartQuantity(Stem, Quantity)`, `PrototypeOptions.Quantities` | `PartDirectory.cs:10`, `PrototypeOptions.cs:29` | done |
| **Quantity 0 = skip**, with a named error when everything is skipped | `PartDirectory.Select`, `quantity == 0` branch | done, verified end-to-end |
| CLI `--qty <stem>=<n>` | `Cli/Program.cs:124` | done, verified |
| **`--preview` worker verb** tessellating ONE un-placed part | `Recognition.Worker/PartPreviewEntry.cs`, `Program.cs:66` | done `53bcf4d` |
| Theme palette | `Themes/Palette.xaml` | Phase 3, in flight — **read its keys, do not invent new colours** |

So this phase is **UI only**: a window, a view model, and the wiring from the dialog into a run. The
plumbing it needs already exists.

## 3. Verified facts you must build against

Check these signatures before writing code; they are current as of this brief:

- `SetupViewModel(Func<string?> pickFolder)` and a longer `(Func<string?>, AppSettings defaults, …)` overload
  — `SetupViewModel.cs:45,50`.
- `PrototypeOptions` is a positional record; **`PartsDirectory` is its first member** and there is
  deliberately **no cutting-list member** (see its own doc comment). Trailing optional members:
  `AllowCommonCuts`, `KerfMm`, `StockBatches`, `RemnantThresholdMm`, `Quantities`.
- `PartDirectory.Select(discoveredPaths, quantities)` returns `IReadOnlyList<SelectedPart>`; **it throws**
  `ArgumentException` for an unknown stem and `InvalidOperationException` when every part is skipped.
- `PrototypeRunner` discovers parts from `PartsDirectory` **recursively**, ordinal-sorted.
- The worker verb is `--preview <part> --response <json>`, returning the same `PreviewMeshFile` JSON the
  desktop already parses via `PreviewMeshJson.Parse`.
- `Controls/NestViewport.cs` is the reusable WPF `Viewport3D` control; `PreviewViewModel` +
  `PreviewSceneBuilder.Build` already turn a mesh into a scene.
- Desktop has **zero `PackageReference`**. No HelixToolkit, no third-party renderer. WPF Media3D only.

## 4. The one design conflict you must resolve, and how

**`PrototypeOptions` takes ONE `PartsDirectory`, but the dialog produces an arbitrary set of FILES from
anywhere.** Those two do not fit together, and this is the crux of the phase.

Do **not** fake it by copying files into a temp folder — that duplicates CAD, breaks the report's
provenance (`SourceFileName`), and will surprise the operator when their disk fills.

Preferred approach, in this order:

1. **Reuse `Quantities` and pass a directory when the selection is one folder** (the common case: the
   operator selects every STEP in a SolidWorks `STEP/` folder). Then no new API is needed at all and the
   whole run path is unchanged.
2. When the selection spans folders, **add an optional trailing member** to `PrototypeOptions` carrying
   the explicit file list, mirroring how `Quantities` was added: `ImmutableArray<string> PartFiles = default`.
   A non-default value means "use exactly these files"; `default` preserves today's directory discovery
   **byte-for-byte**. Update `PrototypeRunner` at the single discovery site, and pin both paths with tests.

State in your sub-plan which route you took and why. Route 1 is much cheaper; take it if it genuinely
covers the requirement.

## 5. The window

```
┌──────────────────────────────────────────────────────────────┐
│  [+]                                        Parts to nest  X │
│ ┌────────────────────┬─────────────────────────────────────┐ │
│ │ Part - 1           │                                     │ │
│ │ 0 nested / 10      │         3D preview of the           │ │
│ │ ─────────────────  │         selected part               │ │
│ │ Part - 2           │                                     │ │
│ │ 0 nested / 4       │                                     │ │
│ └────────────────────┴─────────────────────────────────────┘ │
│                              [ Cancel ]   [ OK ]             │
└──────────────────────────────────────────────────────────────┘
```

Requirements:

- **`+` top-left** → `OpenFileDialog` with `Multiselect = true`, filter `*.step;*.stp;*.iges;*.igs`.
  Use `Microsoft.Win32.OpenFileDialog` (in-box WPF; no package).
- **Each selected file becomes one row.** Recognise it with the existing isolated worker so the row can
  show its real profile label and measured length. Do **not** block the UI thread; show a per-row
  "measuring…" state and fill in when done.
- **A recognition failure stays visible** with its reason, and is excluded from the run — a part that
  silently disappears is the failure mode to avoid.
- **Click a row → right pane shows that part's mesh**, obtained from `--preview`. Cache per row so
  re-selecting is instant. If `--preview` fails, show the reason in the pane; never a blank picture with
  no explanation.
- **Double-click the quantity** → inline edit. `Enter` or focus-loss commits, `Esc` cancels, a
  non-numeric or negative entry reverts, and **`0` keeps the row but skips it** (greyed, "skipped").
  `0` is *skip*, not *delete*.
- **Rows are removable** via a per-row remove action and/or `Del`. Removal and skip are different
  operations; both must work.
- `OK` returns the rows to setup; `Cancel` changes nothing. Closing with `X` behaves as `Cancel`.

## 6. Tests — the ones that matter

UI automation is out of scope. Test the **view model**, which holds all the behaviour:

1. `+` accepting 3 files yields 3 rows, in selection order.
2. A recognition failure yields a row carrying a non-empty reason **and** the `OK` payload excludes it.
3. Quantity commit / revert: a valid number sets it; text reverts; `Esc` reverts; `0` marks the row
   skipped **and keeps it in the list**.
4. Remove deletes the row; skip does not.
5. `OK` with rows {A×3, B×1, C×0} produces quantities {A:3, B:1} and **omits C**, which is exactly what
   `PartDirectory.Select` already does with 0 — assert that hand-off rather than reimplementing it.
6. `Cancel` produces no result.
7. Selecting a row loads its mesh **once** (cache hit on re-select — assert the loader was called once).

Mutation-check at least the skip-vs-remove distinction and the cache, since both are easy to write in a
way that passes without the behaviour.

## 7. Rules

- **Desktop: no package, no OCCT, no Geometry reference.** All CAD work crosses the worker boundary.
- **Do not change the nesting kernel, the report, or `PartDirectory.Select`'s skip semantics** — reuse them.
- **Redirect long test output** (`> out/x.log 2>&1`); never pipe a long run through `grep`/`tail`.
- Rebuild the worker if you touch anything it carries.
- Do not build the whole solution while a worker runs.
- Stage explicit paths; **do not commit** — the controller reviews.
- Known pre-existing red, out of scope: `IsolatedWorkerRealTests.ProseJunkStepIsHandledInsideTheChildProcessOnly`.
- Suite counts before this phase: Domain 246 | Cli 123 | Desktop 81 | Isolation 90 | Import 118 (Phase 3
  will have moved Desktop's count; re-read it, do not assume 81).

## 8. Report back

1. Sub-plan path; which §4 route you took and why; every place this brief was wrong, with evidence.
2. The RED line you saw, then GREEN.
3. Each mutation and which test caught it.
4. A manual description of the window as it actually appears (you may run the app), plus the row/preview
   behaviour you observed — not just "tests pass".
5. Anything unverified — mark it **UNVERIFIED**.
