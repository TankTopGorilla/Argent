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

Argent reads **STEP** and **IGES** CAD files directly inside an isolated **Open CASCADE (OCCT 8.0.1 / MIT-licensed [OcctSharp](THIRD-PARTY-NOTICES.md))** worker process, measures each part's real cross-section and 3D end-cut geometry (square, miter, and curved cope/saddle cuts), packs parts onto finite or unlimited stock bars with common-cut optimization, and exports one collision-verified STEP file per stock bar ready for laser CAM.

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

### True-Geometry 3D End-Cut Nesting
Argent nests against the real 3D solid boundary — not bounding boxes — unlocking interlocking 45&deg; miter common cuts and complementary 360&deg; saddle/fishmouth copes on round pipes.

<table>
  <tr>
    <td width="50%" valign="top">
      <img src="docs/screenshots/preview-miter.png" alt="45-degree interlocking miter common cut in 3D preview" width="100%" />
      <p align="center"><strong>45&deg; Interlocking Miter Common Cut</strong><br /><sub>Parallel miter-to-miter faces nested face-to-face to reclaim bar length and eliminate a laser pierce.</sub></p>
    </td>
    <td width="50%" valign="top">
      <img src="docs/screenshots/preview-pipe.png" alt="3D curved fishmouth saddle coped round pipes in 3D preview" width="100%" />
      <p align="center"><strong>3D Curved Saddle / Fishmouth Copes (&Oslash;32&times;2)</strong><br /><sub>Cyclic 0&deg;&ndash;359&deg; axial roll discovery mates complementary curved pipe intersections cleanly.</sub></p>
    </td>
  </tr>
</table>

<br />

### Job Setup &amp; Categorized Multi-Profile Stock Rack
Import individual STEP/IGES files, BOM quantities, or split multi-body weldment assemblies into separate parts with automatic counts; configure kerf, head trim, clamp deadzone, Clamp Tail Recovery, and reusable shop remnants.

<img src="docs/screenshots/setup.png" alt="Argent Job Setup with categorized multi-profile stock rack, shop-floor allowances, and saved remnants" width="100%" />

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
      <h4>Common-Cut &amp; Roll Optimization</h4>
      <ul>
        <li>Square-to-square, parallel miter-to-miter, and complementary cope/saddle shared cuts.</li>
        <li>Section-legal axial roll optimization (<code>0°/180°</code>, <code>0°/90°/180°/270°</code>, and <code>0°–359°</code> cyclic roll for coped pipes).</li>
        <li>Cross-bar compaction rescues unplaced parts, eliminates trailing bars, and downsizes onto shorter rack stock.</li>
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
        <li>Per-stock STEP export with configurable CAM frames (<code>+X</code> start, <code>+X</code> chuck end, <code>+Z</code> vertical) and pairwise 3D boolean interference verification (<code>0 mm³</code>).</li>
        <li>Shop deliverables on every run: <code>plan.json</code>, <code>report.md</code>, <code>report.html</code>, <code>labels.html</code>, and <code>cutlist.csv</code>.</li>
        <li>Full <strong>English / Turkish</strong> desktop UI, portable <code>.argent</code> job files, and scriptable CLI automation.</li>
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
```

### Package Standalone Release
```bash
bash tools/publish-desktop.sh publish
```

Stages and publishes the isolated worker (`publish/worker/` with OCCT natives and bundled third-party license notices) and the WPF desktop host into one clean portable folder.

---

## Architecture

| Project | Role |
|---|---|
| `src/Argent.Domain` | Pure C# domain: profiles, end-cut math, sequencing, compaction, validation |
| `src/Argent.Recognition.Isolation` | Versioned IPC wire protocols, response validation, isolated process host |
| `src/Argent.Geometry` | OCCT 8.0.1 STEP/IGES import, cross-section &amp; end measurement, 3D stock export |
| `src/Argent.Recognition.Worker` | Out-of-process CAD worker (`--request`, `--export`, `--preview`, `--split`) |
| `src/Argent.Application` | Orchestration, shop reports (HTML/MD/CSV/labels), material estimator, stock rack |
| `src/Argent.Cli` | Scriptable CLI host (`nest`, `export`, `--repair`, `--head-trim`, `--clamp-tail-recovery`) |
| `src/Argent.Desktop` | Zero-package dark-themed WPF workstation app (Setup, Results, 3D Preview, Export, About) |
| `tests/` | Domain, Isolation, CLI, Desktop, Import, and Integration suites (**1,213 automated tests**) |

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
