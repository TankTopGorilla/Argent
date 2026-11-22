# Brief — Job Setup Phase 2: `--preview` worker verb (tessellate ONE source part)

**Repo** `C:/Users/Berke/Desktop/TPNA_V2`, branch `feat/occtsharp`, HEAD `295373b`.
Parent plan: `.hermes/plans/2026-11-22_110700-job-setup-import-dialog.md` §Phase 2.
**You own this phase.** Write `.hermes/plans/briefs/jobsetup-p2-subplan.md` BEFORE any edit to `src/` or `tests/`.

---

## 1. Goal

The import dialog must show a **3D preview of a part that has not been nested yet**. Today no such
capability exists: every tessellation path works on *placed* solids inside an export run.

Add a **third worker verb** that takes one STEP/IGES file and returns a tessellated mesh the desktop can
draw. The desktop must not do this itself — `TPNA_V2.Desktop` has zero `PackageReference` and must never
reference OCCT; that constraint is what forces WPF Media3D and it is not negotiable.

## 2. Verified starting point

- The worker has exactly **two** verbs: `--request/--response` (recognise) and `--export` (export).
  `Recognition.Worker/Program.cs:60-66` dispatches on `GetOption(args, "--export")` first, then
  `--request`.
- Tessellation today: `Geometry/Export/PartExporter.cs:952 BuildMeshBodies`, using
  `Shape.CreateMesh(PreviewDeflectionMm = 0.5, PreviewAngularDeflectionRad = 0.35)` (`:945-948`), and it
  works on `ExportPartOutcome.Shape` — i.e. **placed** solids only.
- The wire format you must reuse: `Recognition.Isolation/Export/PreviewMeshDtos.cs`
  (`PreviewBodyMesh`, `PreviewStockMesh`, `PreviewMeshFile`, `PreviewMeshJson.Serialize/Parse`).
  The desktop already parses that JSON (`PreviewMeshJson.Parse`), so **do not invent a second format**.
- Isolated call pattern to mirror: `Recognition.Isolation/Export/IsolatedExporter.cs`.

## 3. The contract

```
TPNA_V2.Recognition.Worker.exe --preview <path-to-one-part> --response <out.json>
```

- Reuse `PreviewMeshJson` exactly, so `PreviewMeshJson.Parse` on the desktop accepts it unchanged.
- The mesh must be in a frame the dialog can draw directly. The source part is un-placed, so state
  clearly in the DTO/comment what frame it is in and that it is **not** a stock frame. Centring the body
  about its own centroid is fine and preferred — say which, and why, in the comment.
- **A part that cannot be meshed returns a NAMED failure**, never an empty mesh. An empty payload
  presented as "no geometry to show" is the failure mode to avoid: the operator would see a blank panel
  and assume the part is fine.
- Exit code 0 on success, non-zero with the reason on failure, consistent with the existing verbs.

## 4. What must NOT change

- The `--request` and `--export` paths, byte for byte. The export path is what the published app uses.
- `PreviewMeshDtos.cs`'s existing shape — additive only if genuinely necessary, and if you add a field say
  so and keep it optional so the export preview keeps parsing.
- Domain purity: no CAD type leaves Geometry/the worker.

## 5. Tests

1. **Real fixture**: preview `TestFiles/U profile - 80x8/STEP` P1 → triangle count > 0, every vertex
   finite, and `PreviewMeshJson.Parse` accepts the output.
2. **Cross-check the mesh against the measured part**, not just "it has triangles": the mesh's extent in
   the part's long direction should agree with the recognised length within a stated tolerance. A mesh of
   the wrong solid would pass a triangle-count assertion.
3. **Named failure**: a file that cannot be meshed (a deliberately invalid or empty file — put it in `out/`,
   never in `TestFiles/`) returns a named reason, not an empty mesh.
4. **Both formats**: the same part as STEP and (if a valid IGES twin exists) IGES produce comparable
   meshes; if the IGES twin is refused by recognition (it was, in Phase 3b — the U fixture's IGES twins
   are refused with "2 reflex run(s)"), report that as UNVERIFIED rather than forcing it.
5. Mutation-check: break the mesh-production call so it returns an empty body, and confirm a test reddens.

## 6. Report the measured cost — it decides the dialog's behaviour

Time `--preview` on one real part (cold and warm, wall clock). The dialog will either preview lazily on
row-select or in a batch as files are added; **your number decides which**, so report it explicitly:

- under ~0.3 s/part → batch is fine;
- over ~1 s/part → lazy on selection.

## 7. Rules

- **`TestFiles/` is read-only.** Scratch to `out/`.
- **Rebuild the worker** before measuring — it carries its own `Geometry.dll`.
- **Redirect long output** to a file; never pipe through `grep`/`tail`.
- Stage explicit paths; **do not commit**.
- Known pre-existing red, out of scope: `IsolatedWorkerRealTests.ProseJunkStepIsHandledInsideTheChildProcessOnly`.
- Note: the build legitimately reports **30 pre-existing warnings** in test sources (baseline at `ab126c9`
  reports 32). Do not chase them; they are not yours.

## 8. Report back

1. Sub-plan path, and every place this brief was wrong, with the evidence.
2. RED line, then GREEN.
3. Each mutation and which test caught it.
4. The measured per-part preview time, and your lazy-vs-batch recommendation from it.
5. The mesh frame you chose and why.
6. Anything unverified — mark it **UNVERIFIED**.
