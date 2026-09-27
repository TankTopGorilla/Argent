# TPNA_V2 — Phase 0 CAD Spike Report

**Status:** Phase-0 feasibility spike complete, pending owner confirmation of test samples.
**Result: 17/17 automated checks passed** (see `spike/artifacts/spike_log.txt`).
**Scope:** Format/geometry spike only (roadmap Phase 0). No WPF UI, MCP server, optimizer,
database, or product solution structure was built. ACIS/SAT/SAB is out of scope by product
decision and nothing ACIS-related was implemented or probed as a capability.
**Experimental code:** `spike/Phase0.CadSpike/` (disposable, outside `src/`/`tests/`).
**Full run log:** `spike/artifacts/spike_log.txt`, capability probe: `spike/artifacts/capability_probe.txt`.

## 1. Candidate binding selected

| Item | Value |
|---|---|
| Package | `Occt.NET` 7.9.0 (NuGet, `PackageReference`) |
| Vendor | TianTeng / 北京腾雪科技有限责任公司 (third-party wrapper) |
| Kernel inside | Open CASCADE Technology 7.9.0 (C++), wrapped via C++/CLI mixed-mode assembly |
| Assembly | `Occt.NET.dll` (x86/x64 variants + `Ijwhost.dll`), TFMs: net40, net6.0-windows7.0, net8.0-windows7.0 |
| Native deps | Prebuilt inside the package (`build/occt/x64/`, 102 DLLs): 70 OCCT `TK*.dll` modules + Qt5, FreeImage, freetype, ffmpeg (av*), tbb, tcl/tk, zlib, MSVC runtime, `TxLib.dll`/`TxOcct.dll` (wrapper's own) |
| OCCT kernel license | LGPL-2.1-only **with Open CASCADE Exception 1.0** (SPDX `OCCT-exception-1.0`) — object-code use in commercial products permitted with attribution notices |
| Wrapper license | **NOT DECLARED** — the nuspec contains no license element and the NuGet page lists only a copyright. Donation-ware. Redistribution rights unverified → see §7 |
| Windows setup | No OCCT install needed. Build copies natives to `bin\...\occt\x64\`; the app must register that directory via `SetDefaultDllDirectories` + `AddDllDirectory` **before the first Occt type is touched** (see quirks §6). x64 only. |

Alternatives noted but **not evaluated** in this spike: commercial SDKs (HOOPS Exchange,
CAD Exchanger SDK, Datakit InterOp), and building OCCT 7.9.x from source with a custom
C# interop layer. They remain fallbacks if the licensing question in §7 blocks Occt.NET.

### Capability verification (experimental, not assumed)

Reflection probe over the actual assembly (12,474 types) plus compile+run proof confirms
exposed: `STEPControl_Reader/Writer`, `IGESControl_Reader/Writer`, `XSControl_Reader`
(ReadFile/TransferRoots/OneShape), `STEPControl_Reader.FileUnits` (unit names), `TopExp_Explorer`,
`BRep_Builder` (compound build), `BRepBuilderAPI_Transform` (rigid transforms), `gp_Trsf`
(translation/rotation), `BRepCheck_Analyzer` (validity), `Bnd_Box` + `BRepBndLib`
(bounds), **`BRepExtrema_DistShapeShape`** (true solid-to-solid min distance),
**`BRepAlgoAPI_Common`** (boolean interference), `BRepGProp.VolumeProperties`,
`Interface_Static`, `StlAPI_Writer` (for later optional STL export).
One gap: the `TopoDS` static-cast helper class is absent (casting done via the wrapper
class hierarchy instead — no functional impact).

## 2. Tools and exact versions

| Tool | Version |
|---|---|
| Windows | 11 x64 |
| .NET SDK | 10.0.302 (builds `net8.0-windows7.0`) |
| .NET runtime | Microsoft.NETCore.App 8.0.11 |
| Occt.NET | 7.9.0 (NuGet, 175 MB package) |
| Spike project | `spike/Phase0.CadSpike` (`net8.0-windows7.0`, `PlatformTarget=x64`) |

## 3. Reproduce (Windows)

```bat
cd C:\Users\Berke\Desktop\TPNA_V2\spike\Phase0.CadSpike
dotnet build -c Release
dotnet run -c Release -- probe   :: API-surface capability probe
dotnet run -c Release -- all     :: full spike -> ..\artifacts\spike_log.txt
```

Exit code 0 = all checks pass. Artifacts (exports + synthetic negative fixtures) land in
`spike/artifacts/`.

## 4. Test inputs and provenance

Real representative samples (copied from the owner's v1 test library
`C:\Users\Berke\Desktop\TubeProfileNestApp\TestTubesAndProfiles\`, see
`spike/fixtures/PROVENANCE.md`); original authoring tool unknown:

- `Rectangular tube 60 X 40 X 3.2 - L = 250.step` (STEP AP203/CONFIG_CONTROL_DESIGN)
- `Rectangular tube 60 X 40 X 3.2 - L = 250.igs` (IGES)
- `Rectangular tube 60 X 40 X 3.2 - L = 250 - Miter Cut.step` / `.igs` (angled end cut)

Synthetic negative fixtures (generated at runtime, labeled `synthetic_*`): corrupt STEP/IGES
text files and a wire-only STEP — used only to prove parse-failure vs unsupported-shape
detection.

## 5. Results (measured vs expected)

### 5.1 Import (task 2)

| | STEP straight | IGES straight | STEP miter | IGES miter |
|---|---|---|---|---|
| ReadFile status | `IFSelect_RetDone` | `IFSelect_RetDone` | `IFSelect_RetDone` | `IFSelect_RetDone` |
| Roots transferred | 1 | 18 | 1 | 19 |
| Solids / shells / faces | 1 / 1 / 18 | **0 / 0 / 18** | 1 / 1 / 19 | **0 / 0 / 19** |
| BRepCheck valid | true | true | true | true |
| Bbox [mm] | 250 × 60 × 40 | 250 × 60 × 40 | 250 × 60 × 40 | 250 × 60 × 40 |
| Declared units | `SI_UNIT(.MILLI.,.METRE.)` | IGES flag=2 (`MM`) | `SI_UNIT(.MILLI.,.METRE.)` | IGES flag=2 (`MM`) |
| Schema | CONFIG_CONTROL_DESIGN | — | CONFIG_CONTROL_DESIGN | — |

Bbox matches the nominal 60/40/250 from the filenames within the 0.05 mm measurement
tolerance → units interpretation confirmed millimeter.

**Negative fixtures (distinguishing parse failure from bad shape):**

- Corrupt STEP → `IFSelect_RetFail`, no shape: **parse failure** ✓
- Corrupt IGES → status **`IFSelect_RetDone` with 0 entities / 0 roots / no shape**:
  the reader does NOT report garbage as an error — an empty result must be treated as
  failure by the application (finding, see §6).
- Wire-only STEP → parses `RetDone`, 1 edge, **0 solids**: unsupported *shape*, not a
  parse failure ✓

### 5.2 Two instances → ONE STEP + ONE IGES, no stock solid (task 3)

Rigid transform: instance A untransformed, instance B translated `+(250 + 3) mm` along
`+X` (3 mm gap). Compound of exactly the 2 transformed original solids — no stock solid
created (verified: export reimport has exactly 2 solids).

- STEP export: AP214 (`AUTOMOTIVE_DESIGN { 1 0 10303 214 1 1 1 1 }`), units MM,
  `MANIFOLD_SOLID_BREP` ×2, `ADVANCED_BREP_SHAPE_REPRESENTATION` ×2.
- IGES export: units flag=2 (`MM`); entity histogram: 144 trimmed-surface ×36,
  120 surface-of-revolution ×16, 108 plane ×20, 100/102/110/124 curves/matrices.
  **No 186 (manifold solid B-rep) and no 514 (shell) entities** — OCCT writes IGES as a
  surface model.

### 5.3 Reopen and verify (task 4)

| Check | Expected | Measured | Deviation |
|---|---|---|---|
| STEP: solid count | 2 | 2 | — |
| STEP: A bbox x | [0, 250] | [0, 250] | 3.6e-15 mm |
| STEP: B bbox x | [253, 503] | [253, 503] | 3.6e-15 mm |
| STEP: validity | valid | valid | — |
| IGES: face count | 36 | 36 | — |
| IGES: vertex multiset (384 pts) | A ∪ (A+253mm) | 384 pts | 7.1e-15 mm |
| IGES: solids | — | **0 (free faces)** | topology lost |

**Format-specific limitations recorded:**
1. **IGES loses solid topology.** Both OCCT's IGES export (surface entities only) and the
   reimport (0 solids, 0 shells, free faces) degrade B-rep solids to face sets. Geometry,
   units and positions round-trip essentially exactly (≤ 1e-14 mm), but a reimported IGES
   is a face soup. Mitigation candidates for Phase 2 (not yet tested): sew faces into
   shells/solids on import (`BRepBuilderAPI_Sewing` / `ShapeFix`), or treat IGES import as
   surface-model input and re-derive solids. The owner's v1 IGES files show the same
   property (0 solids on import), so this matches the real-world input.
2. STEP round-trip is exact (double-precision, 3.6e-15 mm) and preserves solid topology.

### 5.4 Solid distance + interference (task 5)

The binding exposes both required operations and they were exercised on the **reimported
transformed solids** (BRepExtrema), never as bounding-box proxies:

| Test | Expected | Measured |
|---|---|---|
| Min solid-solid distance, 3 mm-separated pair | 3.000 mm | 3.000000200 mm |
| Touching pair (0 mm) — distance / common volume | 0 / 0 | 2.0e-7 mm / 0.000 mm³ |
| Overlapping pair (125 mm) — distance / common volume | 0 / > 0 | 0.0 mm / 71 583.716 mm³ (≈ half of solid volume 143 167.432 mm³, exactly the expected half-length overlap) |
| Angled-cut pair at bisected placement | 3.000 mm | 3.000000000 mm |
| Boolean common volume at bbox gap 0 (touching) | 0 | 0.000 mm³ |
| Boolean common volume at bbox gap −20 (interfering) | > 0 | 6 367 mm³ |

- `BRepExtrema_DistShapeShape` accuracy with default deflection ≈ 2e-7 mm; adequate for
  0.05 mm-class tolerances (tighter via `SetDeflection` if ever needed).
- Touching vs interpenetrating is **indistinguishable by distance and bbox alone**
  (both give distance 0 / bbox gap ≤ 0) — interference acceptance must combine
  `BRepExtrema` with a boolean (`BRepAlgoAPI_Common` volume), which the binding provides.
- **Bbox-vs-solid divergence demo for complementary angled cuts is deferred to Phase 2:**
  the current miter fixture has a half-flat/half-slanted end (see face dump in the log);
  under rotation-only rigid transforms two instances of *this* part can never form facing
  parallel cut faces, and for every arrangement of this pair the true distance equals the
  x-extreme gap. Acceptance scenario 1 needs complementary left-cut/right-cut parts.

## 6. Failures, quirks and blockers

Wrapper quirks (all worked around in the spike; product code must keep them in mind):

1. **Broken native-loader template:** the packaged `OcctConfiguration.cs` uses the
   .NET-8-obsolete `Assembly.CodeBase` (returns null), fails silently in its static
   constructor, and never registers the native DLL directory → guaranteed
   `DllNotFoundException` at first Occt call. Fix: explicit
   `SetDefaultDllDirectories` + `AddDllDirectory` before any Occt type is touched
   (pattern proven in v1 Argent, reproduced in the spike).
2. **`OneShape()` throws `NullReferenceException`** when no roots were transferred
   (empty model) — guard with `TransferRoots() > 0`.
3. **IGES reader reports `IFSelect_RetDone` on garbage** (0 entities loaded) — parse
   "success" must be combined with an empty-result check. STEP correctly returns
   `IFSelect_RetFail`.
4. API style: many OCCT getters are C# **properties** (`Shape`, `Mass`, `More`, `Current`,
   `IsDone`, `Value`, `ShapeType`, `BoundingBox`), and each OCCT class exists twice (an
   empty global-namespace shadow type + the real `Occt.*` class) — code must `using Occt;`
   from a non-global namespace.
5. From v1 experience (unchanged): native access violations are uncatchable in .NET;
   heavy CAD work needs the process-supervision experiment the architecture doc calls for.

Licensing questions (must be resolved before shipping, not blockers for development):

- **Occt.NET wrapper has no declared license.** Commercial redistribution rights are
  unverified; contact the author (tengxuetech@qq.com) or replace the wrapper with a
  self-built OCCT + custom interop layer (fallback path exists).
- The NuGet package ships third-party native DLLs copied into the app output and —
  verified — **contains zero license/notice texts anywhere**. Components and their
  verified upstream licenses are inventoried in `docs/TPNA_V2_License_Inventory.md`:
  **FreeImage (dual: GPLv2/v3 OR FreeImage Public License — NOT GPLv3-only)**,
  ffmpeg (LGPL-2.1+ or GPL-2+ depending on unknown build flags), Qt5 (LGPLv3 or
  commercial, build flavor unknown), freetype (FTL/GPL), oneTBB (Apache-2.0),
  tcl/tk, openvr, libpng/zlib/bzip2/ANGLE (permissive), MSVC runtime (MS terms).
  Redistribution implicates each license. Most of Qt5/FreeImage/ffmpeg/tcl/openvr
  are visualization-module deps irrelevant for STEP/IGES and can likely be pruned
  from the shipped output after a dependency audit — to be validated, not assumed.
- OCCT itself: LGPL-2.1 + Open CASCADE Exception 1.0 → commercial use OK with notices.

Non-blocking findings, no hard blockers for Phase 1 were encountered.

## 7. Recommendation: **GO (conditional)**

Every Phase-0 exit criterion is experimentally met with this binding: STEP and IGES
import/export round-trips work with correct units, solids/geometry and mm-exact
placements; true solid distance and boolean interference are exposed and measured;
Windows setup is contained in one small loader.

Conditions attached to the GO:

1. **Licensing gate** (owner/legal): clarify Occt.NET redistribution rights and audit the
   bundled DLL licenses (see `docs/TPNA_V2_License_Inventory.md`) before any distribution —
   or switch the interop layer to self-built OCCT. Not a development blocker.
2. **Accept the IGES solid-topology limitation** (or budget a sewing/re-solidification
   step in Phase 2). STEP is the authoritative format for solid-preserving round-trips.
3. **Carry the wrapper quirks (§6) into `TPNA_V2.Cad`** — especially the native-loader
   requirement and empty-result detection for IGES.

## 8. Open item for the owner

The Phase-0 inputs are real files but come from the **v1 test library**. Please confirm
they are representative, or supply real production STEP/IGES exports from the actual
laser-cutting workflow (e.g. the machine's CAM software) for a confirmation pass —
especially a **complementary angled-cut pair** (left + right miter) to close the
acceptance-scenario-1 divergence demo deferred in §5.4. The synthetic negative fixtures
are clearly labeled and remain test-only.

*Per instructions this spike stops here — Phase 1 is not started and no product
solution structure was scaffolded.*

---

## 8. Phase-0 follow-up experiments (2026-09-26, second spike pass)

All results below are from actually-run checks; logs:
`spike/artifacts/spike_log_igesbrep.txt` (6/6 passed),
`spike/artifacts/spike_log_sew.txt` (39/40 passed).
Reproduce with `dotnet run -c Release -- igesbrep` and `-- sew`
inside `spike/Phase0.CadSpike` (same binary as the main spike).

### 8.1 IGES export mode: Face (modecr=0) vs BRep (modecr=1) — SOLVED

- **API inspection**: `Occt.NET` 7.9.0 exposes `IGESControl_Writer` with
  ctor overloads `(String unit, Int32 modecr)` and
  `(IGESData_IGESModel model, Int32 modecr)` — **BRep mode IS reachable** via
  `modecr`. The low-level `BRepToIGES`/`BRepToIGESBRep` converter classes are
  NOT exposed (not needed). `Interface_Static` `write.iges.*` params exist.
  The earlier Phase-0 S4 export used `new IGESControl_Writer("MM", 0)` = the
  default **Face** mode (which is why it produced only surface entities).
- **Export of the same two validated solids** (straight tube instances at
  +253 mm X, 3 mm gap):

| | modecr=0 (Face) | modecr=1 (BRep) |
|---|---|---|
| DE entities | 144×36 (trimmed surfaces), no 186/514/510 | **186×2 (MSBO), 514×2 (shells), 510×36 (faces)**, 508×40, 190/192 edges+points |
| units (G-section) | flag=2, MM | flag=2, MM |
| reimport topology | solids=0, shells=0, faces=36 (free faces) | **solids=2, shells=2, faces=36** |
| validity | compound valid | **BRepCheck valid: True** |
| instance transforms | vertex multiset OK, 7.1e-15 mm | **per-solid bbox A X[0,250], B X[253,503]; deviation 3.6e-15 mm**; vertex multiset 5.3e-15 mm |

Both files reopen with `IFSelect_RetDone`, units MM. **Format-specific
limitation**: IGES BRep mode writes MANIFOLD_SOLID_BREP (186) entities —
this is beyond the classic IGES "surface soup" subset; readers that only
handle 144-style entities may degrade to faces. Occt.NET round-trips it
losslessly. Checks: 6/6 passed.

### 8.2 Face-sewing → closed shell → solid (owner IGES inputs) — 8/8 recovered

Pipeline (conservative): import IGES free faces → `BRepBuilderAPI_Sewing`
tolerance ladder **1e-6 → 1e-5 → 1e-4 → 1e-3 mm** (escalate only until the
shell is closed, verified by zero free edges — occurrence-based, independent
of the unreliable `TopoDS_Shape.Closed` flag) → `BRepBuilderAPI_MakeSolid`
→ orientation fix if signed volume < 0 → validate. A valid compound of
faces is NEVER accepted: the result must be `TopAbs_SOLID` from a closed
shell with zero free edges. Inputs untouched (read-only); recovered solids
exported to `spike/artifacts/sewed/*_recovered.step`.

Ground truth = the STEP twins (same models, AP214). Results (all 8 owner
IGES files: 2 fixtures + 6 remaining from the v1 library):

| Model | sew tol | closed/free-edges | valid | volume recovered vs twin | faces | verdict |
|---|---|---|---|---|---|---|
| Rect tube 60×40×3.2 L250 | 1e-4 | closed / 0 | ✓ | 143 167.531 vs 143 167.432 (Δ0.00007%) | 18 | recovered |
| Rect 60×40 Miter | 1e-3 | closed / 0 | ✓ | 132 075.655 vs 132 075.552 (Δ0.00008%) | 19 | recovered |
| Sq 20×20 L375 | 1e-4 | closed / 0 | ✓ | 50 137.225 vs 50 137.167 (Δ0.0001%) | 18 | recovered |
| Sq 20×20 Miter | 1e-3 | closed / 0 | ✓ | 46 848.572 vs 46 848.519 (Δ0.0001%) | 19 | recovered |
| Sq 30×30 Angled | 1e-3 | closed / 0 | ✓ | 12 039.826 vs 12 039.817 (Δ0.00007%) | 20 | recovered |
| Sq 30×30 Angled Miter | 1e-3 | closed / 0 | ✓ | 9 280.866 vs 9 280.860 (Δ0.00006%) | 21 | recovered |
| Pipe 26.9×3.2 L800 | 1e-3 | closed / 0 | ✓ | 190 607.498 vs 190 606.709 (Δ0.0004%) | 6 | recovered |
| Pipe 26.9×3.2 Miter | 1e-3 | closed / 0 | ✓ | 176 310.979 vs 176 301.198 (Δ0.0056%) | 6 | recovered |

Measured behaviors:

- Sewing at 1e-6/1e-5 leaves 144–241 free edges (the IGES curve-on-surface
  edges of adjacent faces disagree at the 1e-4-ish level); 1e-4 closes the
  four straight-tube shells, 1e-3 closes all remaining ones. **The recovered
  solids are geometrically sound but sewing-tolerance-dependent.**
- All 8 raw solids came out **inverted** (signed volume negative, magnitude
  matching the twin to ~1e-4) → pipeline orients them by sign-fixing the
  volume (`Reverse()`), after which `BRepCheck` passes.
- Cut details: face counts preserved exactly (18/19/20/21/6), bboxes equal
  to the import to ≤3.6e-15 mm, volumes plausible, and the per-face
  (area, centroid) signature multiset matches the STEP twin to ≤1.9e-5 for
  7 of 8 models — including every miter/angled cut face.
- **One measured discrepancy (the 1 FAIL)**: for `Pipe 26.9 X 3.2 - L = 800 -
  Miter Cut`, per-face areas differ from the STEP twin by up to **0.44%**
  (e.g. end annulus 267.859 vs 266.693 mm²; centroids agree within 0.006 mm)
  and total volume by 0.0056%. The straight pipe matches to 1.7e-5, so the
  pipeline is not the cause — the `.igs` and `.step` exports of this one
  model disagree at source level (likely B-spline vs analytic representation
  of the miter intersection). Cut details are still retained relative to the
  original IGES input (identical face count/bbox); the strict twin-match
  check is reported as FAIL rather than waived.

Conclusion: the sewing → closed-shell → solid pipeline **works on all owner
IGES inputs** with a ≤1e-3 mm sewing tolerance and produces valid closed
solids with plausible volumes and preserved cut details. Phase 2 can rely on
it for the IGES-import path, with the orientation fix included.

### 8.3 License inventory — corrected

`docs/TPNA_V2_License_Inventory.md` (new) separates: OCCT kernel
(LGPL-2.1 + OCCT Exception 1.0, verified), the Occt.NET wrapper
(**no license declared — unverified**), and every native dependency.
**FreeImage is dual/triple-licensed (GPLv2 / GPLv3 / FreeImage Public
License — the FIPL permits commercial use)**; the earlier "GPLv3" claim in
this report was wrong and is corrected. FFmpeg and Qt5 depend on unknown
build configuration; the package ships **zero license/notice texts**.
Unverified redistribution rights are explicitly marked; no legal clearance
is given or implied.

### 8.4 Deliverables (for review)

- Sources: `spike/Phase0.CadSpike/` — `Program.cs` (capability probe),
  `Spike.cs` (scenarios S1–S7), `Spike.Iges.cs` (I1/I2 experiments),
  `NativeLoader.cs`, `Phase0.CadSpike.csproj`, `spike/README.md`,
  `spike/fixtures/PROVENANCE.md`. Also zipped as
  `TPNA_V2_Phase0_spike_sources.zip`.
- Complete logs: `spike/artifacts/spike_log.txt` (main, 17/17),
  `spike_log_igesbrep.txt` (6/6), `spike_log_sew.txt` (39/40),
  `capability_probe.txt`.
- Exports: `two_instances.step`, `two_instances.iges` (Face mode),
  `two_instances_iges_mode0.iges`, `two_instances_iges_mode1.iges` (BRep
  mode), and the 8 recovered solids in `spike/artifacts/sewed/`.
