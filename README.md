<div align="center">

  <a href="https://github.com/TankTopGorilla/Argent/releases/latest">
    <img src="docs/assets/argent-icon.svg" alt="Argent Logo" width="150" height="150" />
  </a>

  <h1>Argent</h1>

  <p>
    <strong>Offline true-geometry 3D tube &amp; profile nesting for laser cutting</strong><br />
    Read STEP &amp; IGES directly · Measure true 3D miters &amp; copes · Pack with common cuts · Export CAM-ready STEP &amp; 4/5-axis Laser G-Code (.nc)
  </p>

  <p>
    <a href="https://github.com/TankTopGorilla/Argent/releases/latest">
      <img src="https://img.shields.io/github/v/release/TankTopGorilla/Argent?style=for-the-badge&color=2563EB&label=Release" alt="Latest Release" />
    </a>
    <a href="https://github.com/TankTopGorilla/Argent/releases">
      <img src="https://img.shields.io/github/downloads/TankTopGorilla/Argent/total?style=for-the-badge&color=1E293B&label=Downloads" alt="Downloads" />
    </a>
    <img src="https://img.shields.io/badge/Windows-x64-1E293B?style=for-the-badge" alt="Windows x64" />
    <img src="https://img.shields.io/badge/.NET-10%20WPF-512BD4?style=for-the-badge" alt=".NET 10 WPF" />
    <img src="https://img.shields.io/badge/OCCT-8.0.1-0F766E?style=for-the-badge" alt="Open CASCADE 8.0.1" />
    <a href="LICENSE">
      <img src="https://img.shields.io/badge/License-MIT-16A34A?style=for-the-badge" alt="MIT License" />
    </a>
  </p>

  <p>
    <a href="#download-windows-x64"><strong>Download v0.8.0</strong></a>
    &nbsp;&middot;&nbsp;
    <a href="#ui-showcase">UI Showcase</a>
    &nbsp;&middot;&nbsp;
    <a href="#laser-g-code-export">Laser G-Code</a>
    &nbsp;&middot;&nbsp;
    <a href="#supported-profile-families">Supported Profiles</a>
    &nbsp;&middot;&nbsp;
    <a href="#key-capabilities">Capabilities</a>
    &nbsp;&middot;&nbsp;
    <a href="#build--test-from-source">Build &amp; CLI</a>
    &nbsp;&middot;&nbsp;
    <a href="#author--contact">Contact</a>
  </p>

  <br />

  <img src="docs/screenshots/preview.png" alt="Argent interactive 3D stock preview showing true hollow square tube cross-section, shared cut marker, and 45-degree miter end geometry" width="100%" />

  <sub><em>Interactive 3D stock preview on a real 40&times;40&times;4 workbench frame — true hollow wall geometry, shared-cut marker, 45&deg; miter ends, and color-by-part inspection.</em></sub>

</div>

<br />

Argent reads **STEP** and **IGES** CAD files directly inside an isolated **Open CASCADE (OCCT 8.0.1 / MIT-licensed [OcctSharp](THIRD-PARTY-NOTICES.md))** worker process, measures each part's real cross-section and 3D end-cut geometry (square, miter, and curved cope/saddle cuts), packs parts onto finite or unlimited stock bars with common-cut and 3D profile-interlock optimization, and exports collision-verified per-stock **STEP** files and **4/5-axis laser G-code (`.nc` + `toolpath.json`)** ready for tube laser cutting.

---

## Download (Windows x64)

> [!TIP]
> **100% offline &amp; portable.** No CAD software, license server, cloud account, or internet connection required. Includes live **English / Turkish** UI switching.

1. Download **`Argent-v0.8.0-win-x64.zip`** from **[GitHub Releases (`v0.8.0`)](https://github.com/TankTopGorilla/Argent/releases/latest)**.
2. Extract to any folder.
3. Run **`Argent.Desktop.exe`**.

---

## UI Showcase

### Nesting Results, 2D Stock Bars &amp; Material Estimator
Real-time material and purchasing breakdown (kg &amp; cost), strategy comparison, 2D stock bar maps with shared cuts, clamp deadzones, miter angles, and axial roll badges — plus one-click HTML shop reports, printable part labels, and CSV cut lists.

<img src="docs/screenshots/results.png" alt="Argent Nesting Results showing 19 parts on 4 bars, 14 shared cuts, material weight/cost summary, and 2D stock bar map" width="100%" />

<br />

### True-Geometry 3D End-Cut &amp; Profile-Interlock ("Tuck") Nesting
Argent nests against the real 3D solid boundary — not bounding boxes — unlocking interlocking 45&deg; miter common cuts and **90&deg;-rolled 3D non-common-cut profile interlock ("tuck") nesting** on curved saddle/fishmouth copes.

<table>
  <tr>
    <td width="50%" valign="top">
      <img src="docs/screenshots/preview-miter.png" alt="45-degree interlocking miter common cut in 3D preview" width="100%" />
      <p align="center"><strong>45&deg; Interlocking Miter Common Cut</strong><br /><sub>Parallel miter-to-miter faces nested face-to-face to reclaim bar length and eliminate a laser pierce.</sub></p>
    </td>
    <td width="50%" valign="top">
      <img src="docs/screenshots/preview-pipe.png" alt="90-degree rolled 3D fishmouth saddle interlock nesting on Ø32x2 round pipes in 3D preview" width="100%" />
      <p align="center"><strong>3D Non-Common-Cut Saddle Interlock (&Oslash;32&times;2)</strong><br /><sub><code>P3#1</code>&ndash;<code>P3#4</code> alternate <code>90&deg;/0&deg;</code> roll to reclaim <code>29.15 mm</code> per <code>P3&ndash;P3</code> saddle junction (preserving two separate laser cuts, <code>0.000 mm&sup3;</code> OCCT interference, and <code>0.000 mm</code> lead-in/out neighbour gouge) alongside 3 shared 45&deg; miter cuts on <code>P1</code>/<code>P2</code> &mdash; fitting all 8 pipes on 1&times;6000 mm bar.</sub></p>
    </td>
  </tr>
</table>

<br />

### Export Studio — STEP &amp; 4/5-Axis Laser G-Code (`.nc` + `toolpath.json`)
Export per-stock collision-verified STEP assemblies, CNC-ready `.nc` laser toolpaths, and machine-neutral `argent-toolpath-v1` `.toolpath.json` files from one workspace — with post-processor preset selection, kinematics mode, rotary axis choice, and live contour/pierce/cut-length summaries.

<img src="docs/screenshots/export.png" alt="Argent Export Studio showing STEP and 4/5-axis Laser G-Code export controls, post-processor preset selector, and per-stock toolpath summary" width="100%" />

<br />

### Job Setup &amp; Categorized Multi-Profile Stock Rack
Import individual STEP/IGES files, BOM quantities, or split multi-body weldment assemblies into separate parts with automatic counts; configure kerf, head trim, clamp deadzone, Clamp Tail Recovery, and reusable shop remnants.

<img src="docs/screenshots/setup.png" alt="Argent Job Setup with categorized multi-profile stock rack, shop-floor allowances, and saved remnants" width="100%" />

---

## Laser G-Code Export

Argent's pure-domain toolpath engine (`Argent.Domain/Toolpath/`) and isolated OCCT contour extractor (`LaserContourExtractor.cs`) convert nested stock bars directly into shop-ready tube laser programs:

- **4-Axis Rotary (Default) &amp; Optional 5-Axis Bevel**: Emits synchronized `X, Y, Z, C` (or `A`) rotary toolpaths by default, with optional `5axis` head-tilt (`+ B` axis) gated fail-closed by `MaxBevelAngleDeg` (default `45°`, range `0°..89°`).
- **Common-Cut Deduplication**: Shared square, miter, and complementary cope boundaries are cut once instead of twice, eliminating redundant pierces and preventing double-burn on mating faces.
- **Inner-Before-Outer &amp; Head-to-Tail Sequencing**: Holes, slots, and cutouts are sequenced before perimeter/end cutoffs, progressing cleanly along the bar so parts stay rigidly supported until final parting.
- **Scrap-Side Lead-In/Out with Neighbour-Gouge Protection**: Pierces and lead-ins/outs are placed on the scrap side with geometric clearance checks so adjacent nested parts — including tightly tucked 3D saddle interlocks — sustain `0.000 mm` neighbour gouge.
- **Machine-Neutral `argent-toolpath-v1` JSON**: Every `.nc` export can emit a companion `.toolpath.json` (`schemaVersion: "argent-toolpath-v1"`) for custom post-processors, simulation, or ERP/MES integration (opt out with `--no-toolpath-json`).
- **Fail-Closed Safety Invariants**: Enforces 1:1 laser-on / laser-off pairing, safe-Z retract before every `G00` rapid, finite coordinate checks, and invariant-culture formatting.

### Post-Processor Presets

| Preset (`--post`) | Controller | Delimiters | Comment Syntax | Setup G-Codes | Assist Gas (On / Off) | Laser (On / Off) | Pierce Dwell | Rotary / Bevel Axes | Program End |
|---|---|---|---|---|---|---|---|---|---|
| `generic-iso` *(default)* | Generic ISO / FANUC | `%` / `O0001` &hellip; `%` | `(...)` | `G90 G21 G17` | `M07` / `M09` | `M03` / `M05` | `G04 P<ms>` | `C` or `A` (`+ B` in `5axis`) | `M30` |
| `bochu-fscut` | Bochu / FSCUT / TubePro ISO | None | `(...)` | `G90 G21` | `M07` / `M09` | `M10` / `M11` | `G04 P<ms>` | `C` or `A` (`+ B` in `5axis`) | `M30` |
| `siemens-840d` | Siemens Sinumerik 840D | None | `; ...` | `G90 G71 G64` | `M07` / `M09` | `M03` / `M05` | `G04 F<sec>` | `C` or `A` (`+ B` in `5axis`) | `M30` |

### Sample Output (Real `v0.8.0` `.nc` Excerpt)
Generated directly by `Argent.Cli.exe export --format gcode --post generic-iso --kinematics 4axis --rotary-axis C` on `40x40x4` workbench square tube stock (`RectangularTube-40x40x4_1_001.nc`):

```gcode
%
O0001
(ARGENT 3D TUBE LASER TOOLPATH)
(JOB: RectangularTube-40x40x4#1 STOCK: 1 LENGTH: 6000.000MM)
(PROFILE: Square SECTION: 40.00x40.00MM)
(KERF: 2.000MM HEAD_TRIM: 5.00MM FRAME: plus-x-start)
(KINEMATICS: 4axis ROTARY: C POST: generic-iso)
(CONTOURS: 7 PIERCES: 7 CUT_LEN: 1100.91MM EST_TIME: 48.0S)
G90 G21 G17
G00 Z58.284
(CONTOUR #1: head-trim-cutoff PART=__HEAD_TRIM__ KIND=Cutoff)
G00 X3.586 Y-1.414 C0.000
G00 Z21.000
M07
M03
G04 P200
G01 X5.000 Y0.000 Z21.000 C0.000 F3000.0
G01 X5.000 Y16.000 Z21.000 C0.000
G01 X5.000 Y8.659 Z25.905 C22.500
G01 X5.000 Y0.000 Z27.627 C45.000
G01 X5.000 Y-8.659 Z25.905 C67.500
G01 X5.000 Y-16.000 Z21.000 C90.000
...
M05
M09
G00 Z58.284
(END OF PROGRAM)
M30
%
```

---

## Supported Profile Families

All profile families are supported in both **STEP** and **IGES** formats (including multi-body surface/B-Rep weldment assemblies via **Split assembly…**):

| Profile Family | Examples | Recognition &amp; Export |
|---|---|---|
| **Square &amp; Rectangular Tubes** | `40x40x4`, `45x45x2`, `60x40x3.2` | Parametric section + `0° / 90° / 180° / 270°` axial roll |
| **Round &amp; Coped Pipes** | `&Oslash;32x2`, saddle / fishmouth copes | Parametric coaxial wall + 360&deg; trimmed boundary profile |
| **U / C Channels** | `UNP / C 80x45x8w5.5` | Open contour section, canonical web-up framing |
| **L Angles** | `L 110x110x9` | Open contour section, orientation-preserving export |
| **I / H Beams** | `IPE`, `HEA`, `HEB` (e.g. `HE100A`) | 2-mouth section recognition, wide- &amp; narrow-flange support |

---

## Key Capabilities

<table>
  <tr>
    <td width="50%" valign="top">
      <h4>True-Geometry CAD Recognition</h4>
      <ul>
        <li>Out-of-process OCCT 8.0.1 worker measures real cross-sections, true station lengths, miter plane angles, and 360&deg; cope boundaries.</li>
        <li>Fail-closed validation rejects unit mismatches and broken geometry cleanly.</li>
        <li><strong>Split assembly&hellip;</strong> isolates multi-body STEP and surface-only IGES weldments with automatic piece quantities.</li>
      </ul>
    </td>
    <td width="50%" valign="top">
      <h4>Common-Cut, Roll &amp; 3D Interlock Optimization</h4>
      <ul>
        <li>Square-to-square, parallel miter-to-miter, and complementary cope/saddle shared cuts.</li>
        <li><strong>3D Non-Common-Cut Profile Interlock ("Tuck") Nesting</strong>: 90&deg;-rolled saddle/fishmouth interlocks (e.g. <code>P3#1</code>&ndash;<code>P3#4</code> alternating <code>90&deg;/0&deg;</code> on <code>&Oslash;32x2</code>, reclaiming <code>29.15 mm</code> per saddle junction with two separate laser cuts, <code>0.000 mm&sup3;</code> OCCT interference, and <code>0.000 mm</code> neighbour gouge).</li>
        <li>Section-legal axial roll optimization (<code>0°/180°</code>, <code>0°/90°/180°/270°</code>, and <code>0°–359°</code> cyclic roll for coped pipes) plus cross-bar compaction to rescue unplaced parts and downsize rack stock.</li>
      </ul>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <h4>Shop-Floor Allowances &amp; Stock Rack</h4>
      <ul>
        <li>Multi-length, multi-material categorized stock rack with reusable remnant tracking and return-to-rack workflow.</li>
        <li>Configurable gap, kerf, start clearance, <strong>head-trim</strong> (<code>HeadTrim + Kerf</code>), and right clamp deadzone.</li>
        <li><strong>Clamp Tail Recovery</strong> reclaims the chuck deadzone with geometry-verified clean-end square parts flush at bar end.</li>
      </ul>
    </td>
    <td width="50%" valign="top">
      <h4>CAM-Ready Exports &amp; Deliverables</h4>
      <ul>
        <li>Per-stock <strong>STEP</strong> export with configurable CAM frames (<code>+X</code> start, <code>+X</code> chuck end, <code>+Z</code> vertical) and pairwise 3D boolean interference verification (<code>0.000 mm³</code>).</li>
        <li>Per-stock <strong>4/5-axis Laser G-Code (<code>.nc</code>)</strong> and <code>argent-toolpath-v1</code> <code>.toolpath.json</code> across <code>generic-iso</code>, <code>bochu-fscut</code>, and <code>siemens-840d</code> controllers with common-cut deduplication and gouge-protected scrap-side lead-ins/outs.</li>
        <li>Shop deliverables on every run: <code>plan.json</code>, <code>report.md</code>, <code>report.html</code>, <code>labels.html</code>, and <code>cutlist.csv</code> — plus English/Turkish UI, portable <code>.argent</code> jobs, and scriptable CLI automation.</li>
      </ul>
    </td>
  </tr>
</table>

---

## Build &amp; Test from Source

### Requirements
- Windows x64
- .NET SDK **10.0.302** (pinned in [`global.json`](global.json))

### Build &amp; Run Tests
```powershell
dotnet build Argent.sln -c Release
dotnet build src/Argent.Recognition.Worker -c Release
dotnet test Argent.sln -c Release --no-build
```

> [!NOTE]
> `Argent.Recognition.Worker` is an isolated child process carrying its own `Argent.Geometry.dll` and OCCT natives. Always rebuild the worker project after modifying `Argent.Domain`, `Argent.Geometry`, or `Argent.Recognition.Isolation`.

### Run Locally (Desktop &amp; CLI)
```powershell
# Launch the WPF desktop application
dotnet run --project src/Argent.Desktop -c Release

# CLI: nest a STEP folder with kerf, head trim, clamp recovery, and common cuts
dotnet run --project src/Argent.Cli -c Release -- nest `
  --parts "TestFiles/40x40x4SquareTubeWorkbenchChasisParts/naming/STEP" `
  --stock 6000 --gap 3 --kerf 2 --head-trim 5 --clamp 250 `
  --clamp-tail-recovery true --common-cuts true `
  --out out/sq

# CLI: export collision-verified per-stock STEP files + 3D preview mesh
dotnet run --project src/Argent.Cli -c Release -- export `
  --plan out/sq/plan.json --out out/sq --preview-mesh

# CLI: export both STEP and 4-axis Laser G-Code (.nc + .toolpath.json)
dotnet run --project src/Argent.Cli -c Release -- export `
  --plan out/sq/plan.json --out out/sq `
  --format both --post generic-iso --kinematics 4axis --rotary-axis C `
  --feed 3000 --lead-in 2 --lead-out 1 --pierce-ms 200 --z-safe 30

# CLI: export 5-axis bevel G-Code for Siemens 840D without companion toolpath.json
dotnet run --project src/Argent.Cli -c Release -- export `
  --plan out/sq/plan.json --out out/sq `
  --format gcode --post siemens-840d --kinematics 5axis --rotary-axis A `
  --max-bevel 45 --no-toolpath-json
```

#### `argent export` Laser Flags &amp; Defaults

| Flag | Values / Units | Default |
|---|---|---|
| `--format` | `step`, `gcode`, `both` | `step` |
| `--post` | `generic-iso`, `bochu-fscut`, `siemens-840d` | `generic-iso` |
| `--kinematics` | `4axis`, `5axis` | `4axis` |
| `--rotary-axis` | `C`, `A` | `C` |
| `--feed` | Cutting feed rate (`mm/min`) | `3000` |
| `--lead-in` | Scrap-side lead-in length (`mm`) | `2` |
| `--lead-out` | Scrap-side lead-out length (`mm`) | `1` |
| `--pierce-ms` | Pierce dwell duration (`ms`) | `200` |
| `--z-safe` | Safe Z retract clearance (`mm`) | `30` |
| `--max-bevel` | Max 5-axis head tilt gate (`deg`, `0..89`) | `45` |
| `--no-toolpath-json` | Switch — omit per-stock `.toolpath.json` | *(emit JSON)* |

### Package Standalone Release
```bash
bash tools/publish-desktop.sh publish
```

Stages and publishes the isolated worker (`publish/worker/` with OCCT natives and bundled third-party license notices) and the WPF desktop host into one clean portable folder.

---

## Architecture &amp; Project Layout

| Project | Role |
|---|---|
| `src/Argent.Domain` | Pure C# domain: profiles, end-cut &amp; 3D interlock math, sequencing, compaction, validation, plus the pure-domain laser toolpath engine (`src/Argent.Domain/Toolpath/` — kinematics, common-cut deduplication, lead-in/out gouge protection, sequencing, post-processors, `argent-toolpath-v1` JSON) |
| `src/Argent.Recognition.Isolation` | Versioned IPC wire protocols, response validation, isolated process host (zero OCCT in parent processes) |
| `src/Argent.Geometry` | OCCT 8.0.1 STEP/IGES import, cross-section &amp; end measurement, 3D stock export, and `Export/LaserContourExtractor.cs` — loaded exclusively inside `Argent.Recognition.Worker` |
| `src/Argent.Recognition.Worker` | Out-of-process CAD &amp; export worker (`--request`, `--export`, `--preview`, `--split`) isolating all OCCT native calls from `Argent.Desktop` and `Argent.Cli` |
| `src/Argent.Application` | Orchestration, shop reports (HTML/MD/CSV/labels), material estimator, stock rack, shared export service |
| `src/Argent.Cli` | Scriptable CLI host (`nest`, `export`, `--format`, `--post`, `--kinematics`, `--repair`, `--head-trim`, `--clamp-tail-recovery`) |
| `src/Argent.Desktop` | Zero-package dark-themed WPF workstation app (Setup, Results, 3D Preview, Export, About) |

### Test Suite &amp; Verification

**1,445 automated tests passing** (0 failed, 0 skipped):

| Test Project | Passing | Coverage Focus |
|---|---:|---|
| `tests/Argent.Domain.Tests` | 409 | Profiles, 3D interlock/tuck math, common cuts, compaction, laser toolpath &amp; post-processors |
| `tests/Argent.Cli.Tests` | 395 | CLI `nest`/`export` option parsing, laser flags, end-to-end command flows |
| `tests/Argent.Desktop.Tests` | 209 | ViewModels, localization, stock rack, export UI (+ headless WPF `--selftest`) |
| `tests/Argent.Geometry.ImportTests` | 162 | STEP/IGES recognition, OCCT `0.000 mm³` collision &amp; full-chain E2E proofs |
| `tests/Argent.Geometry.IntegrationTests` | 139 | Multi-part nesting, STEP/G-code export integration, worker round-trips |
| `tests/Argent.Recognition.Isolation.Tests` | 131 | IPC wire contracts, fail-closed validation, worker process isolation |

---

## Author &amp; Contact

Developed by **Berke Altay** — Mechanical Engineer (İzmir, Türkiye).

<p>
  <a href="https://www.linkedin.com/in/berke-altay/">
    <img src="https://img.shields.io/badge/LinkedIn-Berke%20Altay-0A66C2?style=for-the-badge&logo=linkedin&logoColor=white" alt="LinkedIn" />
  </a>
  <a href="mailto:alltayberke@gmail.com">
    <img src="https://img.shields.io/badge/Email-alltayberke%40gmail.com-EA4335?style=for-the-badge&logo=gmail&logoColor=white" alt="Email" />
  </a>
  <a href="https://github.com/TankTopGorilla/Argent">
    <img src="https://img.shields.io/badge/GitHub-TankTopGorilla%2FArgent-181717?style=for-the-badge&logo=github&logoColor=white" alt="GitHub" />
  </a>
</p>

---

## License &amp; Third-Party Notices

Argent is licensed under the **MIT License** — see [`LICENSE`](LICENSE).  
Third-party components — including **Open CASCADE Technology (OCCT 8.0.1, LGPL-2.1 + Open CASCADE Exception)** and **OcctSharp (MIT)** — are documented in [`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md) and bundled in every published package under `worker/licenses/`.
