# OcctSharp feasibility and API map (Phase 0)

**Date:** 2026-11-11 · **Branch:** `feat/occtsharp` @ `a6f8511` · **Package:** `OcctSharp` 8.0.1-preview.85
(runtime ABI1.118 / bridge0.133.0, OCCT 8.0.1, .NET 10, Windows x64).
**Verdict: GO.** Every blocking capability is available and probe-verified on real TPNA_V2 fixtures.

Evidence files (untracked, reproducible):
`scratch/occtsharp-probe/` — `Probe.cs`, `api-dump.txt`, `api-dump-full.txt`, `probe-output.txt`.
Sub-plan: `.hermes/plans/briefs/occtsharp-P0-subplan.md`.

## 1. Verdict and gate

| Gate item | Result |
|---|---|
| 62 native DLLs copied to `occt/` | **PASS** — `bin/Release/net10.0/occt/` = 62 |
| Reflection dump produced | **PASS** — 4,714 types, 58,432 lines |
| Probes 1–12 executed with real fixtures | **PASS** — probes 1–19, 111 evidence lines, exit 0 |
| Blocking rows 1, 3, 4, 5, 6, 7, 8 | **all ✅** |
| Rows needing a written fallback (2, 11) | row 2 ✅ with a sewing ladder; row 11 ❌ with a fixtures fallback |
| **Phase 1 may start** | **YES** |

## 2. Capability map

Status legend: ✅ = probe-verified and usable as-is · ⚠️ = usable with a documented recipe/guard ·
❌ = not exposed (fallback required).

| # | Capability | TPNA_V2 call site | OcctSharp type/method (exact signature) | Status | Evidence |
|---|---|---|---|---|---|
| 1 | STEP read → single solid | `CadImporter.TryImport` | `static Shape OcctSharp.ShapeExchange.ReadStep(string filePath)` | ✅ | P1: 1 solid, 6 faces, `Kind=Solid`, V=122522.113490 mm³, 28 ms |
| 1b | STEP read + status/roots/units | `CadImporter` diagnostics | `static StepReadSession StepReadSession.Open(string filePath, double? targetSystemLengthUnit = null)`; `.Info{ReadStatus,CandidateRootCount,SystemLengthUnit,FileUnits}`; `Shape TransferRoot(int)`; `Shape[] TransferRoots(IEnumerable<int>? = null)` | ✅ | status=Done, roots=1, systemUnit=1.0, fileLengthUnits=[millimetre]; `TransferRoot(0)` → 1 solid, same volume |
| 1c | STEP parse failure is a catchable exception | `CadImporter` fail-closed path | `ReadStep` throws `OcctException` | ✅ | header-only file → `OcctException: The STEP file produced no transferable roots.`; prose junk → `OcctException: OCCT could not read the STEP file.` (no native AV, unlike 7.9) |
| 2 | IGES read → solid(s) | `CadImporter.TryImport` | `static Shape ShapeExchange.ReadIges(string filePath)` → compound of free faces; then `static Shape ShapeFactory.Sew(IReadOnlyList<Shape> shapes, double tolerance = 1e-6)`; then `static Shape OcctSharp.RepairWorkspaces.RepairDiagnostics.SolidFromShell(Shape shell)` | ⚠️ ladder required | P1: raw 0 solids / 6 faces / 8 wires, not closed → sew 2.0e-4 → 1 closed shell → solid V=122522.145233, valid, closed. P3: raw 0/10 faces → sew 5.0e-4 → V=138791.942903, valid, closed. Tolerances 1e-6/1e-5 give 2–4 unclosed shells; 1e-4 gives a 0-volume invalid solid. |
| 3 | Face / edge / vertex traversal | `SolidMeasurement`, `ParametricSection` | `Shape[] Shape.GetFaces()`, `Shape[] Shape.GetSubShapes(ShapeKind kind)`, `int Shape.CountSubShapes(ShapeKind kind)`, `ShapeTopologySummary Shape.GetTopologySummary()` (`UniqueCounts`/`OccurrenceCounts`) | ✅ | P1 unique v=8 e=12 w=8 f=6 sh=1 so=1; occurrence v=48 e=24 f=6; `closed=True valid=True` |
| 4 | Surface typing (type + radius + normal) | `ParametricSectionReader.Census` | `FaceSurfaceSnapshot Shape.GetFaceSurfaceSnapshot(bool restrictToFace = true)` → `SurfaceGeometryType{Plane,Cylinder,Cone,Sphere,Torus,BezierSurface,BSplineSurface,…}` + UV bounds; `ShapeRadialMeasurement Shape.InspectRadius(InspectionUnits? units = null)` → `{GeometryKind,Radius,Diameter,SemiAngleRadians}`; `SurfaceEvaluation Shape.EvaluateFace(double u, double v)` → `{Point,Normal}` | ✅ with guards | P1: `Cylinder`×2 at r=16.000 and `Cylinder`×2 at r=14.000 (all axis +Z), `Plane`×2 with normals (0,−0.707,∓0.707) = 45° to the axis. `InspectRadius` throws `InvalidCastException` on a Plane face → branch on `SurfaceType` first. |
| 4b | Cylinder axis direction | `SolidMeasurement.DetectAxis` | derived: `n(u₁) × n(u₂)` from two `EvaluateFace` normals (no axis accessor exists) | ✅ recipe | P1 → (0,0,1.000); P3 → (0,0.569,0.822) (diagonal part, √(450²+650²)=790.569); all four P1 cylinder faces agree |
| 5 | Edge sampling (true axial stations) | `Stations`, `AnalyzeEnds` | `EdgeCurveSnapshot Shape.GetEdgeCurveSnapshot()` → `{CurveType,FirstParameter,LastParameter,StartPoint,EndPoint}`; `CurveEvaluation Shape.EvaluateEdge(double parameter)` → `{Point,Tangent}`; `double Shape.GetEdgeLength()` | ✅ | **P1 edge-sampled = 682.000** [−341,341] vs **vertex-only = 650.000** [−325,325]; 24 edges |
| 6 | Volume / area / centroid | `PartExporter`, `SolidMeasurement` | `ShapeInspectionProperties Shape.InspectProperties(InspectionPropertyKind kind, InspectionUnits? units = null)` with `kind ∈ {Length,Area,Volume}` → `.Mass`, `.CenterOfMass` | ✅ | volume 122522.113490; cylinder lateral face (r=16,h=800) area **80424.771932** = analytic exactly; 10×20×30 box six-face sum **2200.000000** = analytic exactly (the 7.9 `SurfaceProperties` misbinding is gone) |
| 6b | Solid area | (not used by TPNA_V2) | `InspectProperties(Area)` rejects solids | n/a | `InvalidCastException: Area inspection requires a face or shell.` — sum `GetFaces()` areas instead |
| 7 | Rigid transform | `PartExporter.Frame` | `Shape Shape.Transformed(ShapeTransform transform)`; `Shape Shape.Transformed(GpTrsf transform)`; `ShapeTransform.CreateTranslation(double x,double y,double z)`; `new ShapeTransform(tx,ty,tz, ax,ay,az, angleRadians)`; `GpTrsf.Create(tx,ty,tz, ax=0,ay=0,az=1, angle=0)`; `double GpTrsf.Value(int row,int column)`; `GpTrsf.Apply(Shape)` | ✅ | translate +100 along the part axis → stations [−241,441], **delta exactly 100.000**, extent delta 0.000; matrix readback `1 0 0 100 / 0 1 0 0 / 0 0 1 0` = row-major, translation in **column 4** (same convention as 7.9); roll 30° about the axis preserves V=122522.113490 and face count |
| 8 | Compound + STEP write | `PartExporter.WriteStock` | `static Shape ShapeFactory.CreateCompound(IReadOnlyList<Shape> shapes)`; `static string ShapeExchange.WriteStep(Shape shape, string filePath)` | ✅ | 2 solids in → 2 `MANIFOLD_SOLID_BREP`, 269 KB, 8 ms → re-read 2 solids, V=261313.419475 (sum 261313.473, ≤0.06 mm³ reader tolerance) |
| 8b | Read-back solid count | `PartExporter` gate | `Shape[] Shape.GetSubShapes(ShapeKind.Solid)` on the re-read shape | ✅ | stock pattern (transform → compound → write → re-read): 2 solids in, **2 solids out**, pairwise common volume **0.000000** |
| 9 | Boolean common | export acceptance tests, overlap proof | `Shape Shape.Common(Shape other)` (also `Cut`, `Fuse`, `Section`) | ✅ | two 20³ boxes offset 10 in X → **4000.000000** mm³ exactly; adjacent P1×P3 → **0.000000**; P1×P1 → full 122522.113490 |
| 10 | Solid classifier / ray | `SolidMeasurement.ScanSection` (360-ray fallback) | `static VolumeConstructionPlan VolumeConstructionPlan.Create(IReadOnlyList<Shape> inputs, VolumeConstructionOptions? options = null)`; `VolumeConstructionResult Build()`; `IReadOnlyList<VolumePointHit> ClassifyPoint(GpPoint point, double tolerance = 1e-7)` → `VolumePointState{Inside,Outside,OnBoundary,Unknown}` | ✅ (different shape) | box: (10,10,10)=Inside, (500,0,0)=Outside, (0,10,10)=OnBoundary; **100 classify calls = 2 ms** (~0.02 ms/ray vs ~5 ms–1.7 s on 7.9). Cost is now dominated by plan construction, so the 360-ray scan does not have to be dropped. |
| 11 | Writer units (inch STEP) | `ImportTestFiles` inch fixture | none — `WriteStep(Shape,string)` has no unit parameter; `OcctSharp.InterfaceStatic` exists but exposes **no** `SetCVal`/`Integer`/`Real` accessors (declaration-only shell), and `DESTEPParameters*` are enums only | ❌ | written header is always `SI_UNIT(.MILLI.,.METRE.)`; a 25.4 mm box re-reads 25.400. **Fallback:** commit `box-inch.step`/`box-inch.igs` fixtures (migration plan §6.1). Readers still convert declared units to mm correctly. |
| 12 | Validity | import gate | `bool Shape.IsValid`; `ShapeValidationReport Shape.GetValidationReport(bool geometryChecks = true, bool exact = false)`; `ShapeTopologySummary Shape.GetTopologySummary().IsValid` | ✅ with guard | P1: `IsValid=True`, report valid, 0 issues, summary valid. **Do not pass `exact: true`** — it returns `false` with 4× `Face/UnorientableShape` on this good fixture. |
| 13 | Face boundary loops (cope/miter sampling) | `AnalyzeEnds`, `FaceSurfacePlane` | `IReadOnlyList<SurfaceBoundaryLoop> SurfaceModeling.GetBoundaryLoops(Shape face, double tolerance = 1e-7)`; `Shape[] Shape.GetSubShapes(ShapeKind.Edge)` **on a face** | ✅ | P1 miter plane: 4 edges (all `BSplineCurve`), 8 vertices, 2 boundary loops (outer + inner). Per face all 8 vertices sit at one y (225) and one z (−325 or +325) with varying x, i.e. **collinear along X** → the vertex-only plane fit degenerates exactly as it did on 7.9; the PCA boundary-sample fallback is mandatory. |
| 14 | Disposal | `ImportedSolid`, `ExportPartOutcome` | `Shape : IDisposable` (`void Dispose()`) | ✅ | `typeof(Shape).GetInterfaces()` = `IDisposable` |
| 15 | Assembly / XDE (not needed in P0–P5) | — | `XdeDocument`, `XdeStepReadOptions/WriteOptions`, `AssemblyPartitionPlan` | available | present in dump; not probed |

## 3. Probe transcript highlights (P1 / P3 / SQ)

7.9 figures are from the migration plan / baseline `plan.json` (the pre-migration wrapper), not re-measured here.

| Measurement | Occt.NET 7.9 (reference) | OcctSharp 8.0.1 (measured) | Delta |
|---|---|---|---|
| P1 solids / faces / edges | 1 / 10* / 24 (plan; face count not re-verified) | **1 / 6 / 24** | faces: see note |
| P1 edge-sampled station span | 682.000 (baseline `measuredLengthMm`) | **682.000** [−341,341] | 0.000 |
| P1 vertex-only span | 650.000 (plan/skill reference) | **650.000** [−325,325] | 0.000 |
| P1 volume | 122515.158 (plan) | **122522.113490** | +6.955 mm³ (+0.0057 %) |
| P1 axis | +Z | **+Z (0,0,1)** | — |
| P3 station span | 790.569 (baseline `measuredLengthMm`) | **790.569** [−395.285,395.285] | 0.000 |
| P3 axis | not recorded | **(0, 0.569, 0.822)** — diagonal | — |
| P3 volume | not recorded | **138791.359866** | — |
| SQ P1 station span | 260 (baseline `measuredLengthMm`) | **260.000** | 0.000 |
| SQ P1 volume | not recorded | **139047.076317** | — |
| Boolean: boxes 20³, 10 overlap | — | **4000.000000** | exact |
| Boolean: adjacent P1 × P3 | — | **0.000000** | exact |

\* The migration plan's "10 faces for P1" is the **P3** count. P1 has 6 faces (4 half-cylinder bands r=16/r=14 +
2 miter planes); P3 has 10 (all `Cylinder`). The plan's Phase-4 `faces=4` is the count of *cylinder-body* faces,
which P1 does have (2 outer + 2 inner half-bands). Phase 3/4 expectations should say "P1 6 faces / P3 10 faces".

P1 volume check: 122522.113490 / 650.000 = 188.495559 = π·(16²−14²) exactly — the solid is a constant-section
tube whose two 45° miters cancel, so the new volume is the analytically exact one. The 7.9 number was 0.04 mm
short in mean length; it is a GProp integration difference, not a units or topology difference.

## 4. Deviations that change the migration plan

1. **`grep -c MANIFOLD_SOLID_BREP` is not a valid export gate.** Identical geometry is written once and
   instantiated: `CreateCompound([p1, p1.Transformed(+685)])` → file has **1** `MANIFOLD_SOLID_BREP`, 6
   `ADVANCED_FACE`, yet re-reads as **2 solids** with correct volumes and zero pairwise common volume. Two
   *different* solids (P1 + P3, or two independent boxes) write 2 BREPs. Phase 5's "5 solids by grep" and
   Phase 8's "PIPE 5 solids" must count solids **after re-reading**, not BREP entities. (Same class of trap as
   the 7.9 "two BREPs → one solid" note, in the opposite direction.)
2. **IGES needs a fixed ladder, not a single tolerance.** `ReadIges` returns a compound of free faces
   (0 solids, not closed). Recover with `Sew(faces, 2e-4)` → closed shell → `SolidFromShell(shell)`; retry
   `5e-4`, `1e-3`. Reject the result unless `closed && valid && |V| > 1`. `1e-4` silently yields a 0-volume
   invalid solid, and `1e-6/1e-5` yield multiple unclosed shells (earlier probes that accepted any "solids>0"
   result reported a bogus 0.000000 volume — the ladder must be volume-gated).
3. **`ShapeFactory.CreateNull()` hard-crashes the process** (exit 139, uncatchable). No null-shape sentinel;
   detect absence with `IsNull` on a real shape, an empty `GetSubShapes`, or an exception.
4. **`GetValidationReport(exact: true)` is not a gate.** It reports `false` + 4 `Face/UnorientableShape` on a
   fixture that `IsValid`, `GetValidationReport(exact:false)` and the topology summary all call valid. Use
   `exact:false`.
5. **`InspectRadius` and `InspectProperties(Area)` are shape-kind restricted.** Radius: face/edge only
   (`InvalidCastException` otherwise). Area: face/shell only. Both need explicit guards in `Census`.
6. **Write success cannot be inferred from the return value.** `WriteStep` returns the *path* and **creates
   missing directories**; it does not return a status. Fail-closed must be `File.Exists` + re-read + solid count.
7. **`DetectAxis` must be direction-based.** P3's axis is (0,0.569,0.822); any axis-aligned assumption returns
   650 instead of 790.569. `EvaluateFace` normals give the axis with no dedicated accessor.
8. **Miter faces have collinear vertices in OCCT 8 too.** P1's miter plane carries 8 vertices all at y=225,
   z=±325. The PCA/boundary-sample plane fit is required; a vertex-only fit degenerates (same failure mode as
   7.9). Boundary access on a face works: `face.GetSubShapes(Edge)` + `GetEdgeCurveSnapshot` + `EvaluateEdge`.
9. **Area measurement is now exact** — the 7.9 `SurfaceProperties` misbinding (perimeter returned as `Mass`)
   does not reproduce; `InspectProperties(Area)` matches analytic values to 1e-9 on cylinder and box faces.
10. **No writer-unit API** (row 11): commit inch fixtures per plan §6.1; keep the 25.4 mm assertion.
11. **`StepReadSession`** is the better import entry point than `ReadStep` when diagnostics are needed: it
    exposes read status, candidate-root count and file units, and lets `CadImporter` reproduce the 7.9
    "parsed but no solid" vs "not parsed" distinction without guessing.

## 5. Hazards and porting rules (verified)

- **The dump contains declaration-only shells — presence ≠ capability.** `OcctSharp.InterfaceStatic`,
  `DESTEPProvider`, `DEIGESProvider`, `BRepAdaptorSurface` (no `Init(face)`) and
  `BRepBuilderAPISewing` (no `Perform`/`SewedShape`) all appear as exported types with a `ReferenceCount`
  and nothing usable behind them. Anything Phase 1+ plans to call must be compile-checked in the probe first;
  do not design from a grep of `api-dump.txt`.
- **Ownership:** `Shape : IDisposable`. Dispose the root exactly once (`ImportedSolid`, `ExportPartOutcome`);
  subshapes obtained from a live parent were usable throughout the probe, but do not let them outlive it.
- **Native AVs are uncatchable** (exit 139, as on 7.9). Serialize kernel work; keep the worker-process
  isolation; `CreateNull()` is the first confirmed 8.0.1 crasher — never call it.
- **`ReadStep`/`ReadIges` are exception-based** (`OcctException`), including for junk input. No null-shape
  return, no `if (roots == 0) OneShape()` NRE trap.
- **No `NativeLoader` equivalent is needed**: the package's `buildTransitive` target copies the 62 DLLs into
  `occt/` for any project with a direct `PackageReference`; no `SetDllDirectory` call was required in the probe.
  (Transitive `ProjectReference` propagation is untested here — Phase 2 must give every executable/test host
  its own `OcctSharp` reference, or verify the copies land.)
- **Preview pin:** `8.0.1-preview.85` only; ABI is versioned per preview.

## 6. Reproduction

```bash
cd C:/Users/Berke/Desktop/TPNA_V2/scratch/occtsharp-probe
dotnet build -c Release
dotnet bin/Release/net10.0/OcctSharpProbe.dll dump          # api-dump.txt / api-dump-full.txt
dotnet bin/Release/net10.0/OcctSharpProbe.dll probe         # probes 1..19 -> probe-output.txt
dotnet bin/Release/net10.0/OcctSharpProbe.dll probe --only 5
```

Baselines (unchanged, recorded in `.hermes/plans/baselines/occtsharp/`):

```
sha256 .hermes/plans/baselines/occtsharp/pipe/plan.json = 963be335b3065b770997583967bc112bdba84cdcd3bec564edc83807962d7618
sha256 .hermes/plans/baselines/occtsharp/sq/plan.json   = 6ee485e39b33d666cee8c263a883ae7045b1535e29b7cfd63cd6b1bdb21f26f2
```

PIPE `stocks=1`, SQ `stocks=4` — both match the hashes the migration plan recorded before the spike, so the
7.9 pre-migration baseline is intact and usable as the Phase-6 parity target.
