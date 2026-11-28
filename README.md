# TPNA_V2

**Offline true-geometry 3D tube and profile nesting for laser cutting**, built for Windows with a dark-themed WPF desktop application and a scriptable CLI host.

TPNA_V2 reads STEP and IGES CAD files directly via an isolated Open CASCADE (OCCT 8.0.1 / MIT-licensed [OcctSharp](THIRD-PARTY-NOTICES.md)) worker process, measures each part's real cross-section and 3D end-cut geometry (square, miter, and curved cope/saddle cuts), sequences and packs parts onto stock bars with common-cut optimization, and exports one collision-verified STEP file per stock bar ready for CAM.

---

## Download (Windows x64)

Download the standalone release package from **[GitHub Releases (`v0.6.0`)](https://github.com/TankTopGorilla/TPNA_V2/releases/latest)**:

1. Download `TPNA_V2-v0.6.0-win-x64.zip`.
2. Extract to any folder.
3. Run `TPNA_V2.Desktop.exe` — no CAD software, license server, or internet connection required.

---

## Screenshots

### Job Setup & Categorized Stock Rack
![Job Setup](docs/screenshots/setup.png)

### Nesting Results & Material Summary
![Nesting Results](docs/screenshots/results.png)

### Interactive 3D Stock Preview
![3D Stock Preview](docs/screenshots/preview.png)

---

## Supported Profile Families

All profiles are supported in both **STEP** and **IGES** formats:

| Profile Family | Examples | Recognition & Export |
|---|---|---|
| **Square & Rectangular Tubes** | `40x40x4`, `45x45x2`, `60x40x3.2` | Parametric section + 0°/90°/180°/270° axial roll |
| **Round & Coped Pipes** | `Ø32x2`, saddle / fishmouth copes | Parametric coaxial wall + 360° trimmed boundary profile |
| **U / C Channels** | `UNP / C 80x45x8w5.5` | Open contour section, canonical web-up framing |
| **L Angles** | `L 110x110x9` | Open contour section, orientation-preserving export |
| **I / H Beams** | `IPE`, `HEA`, `HEB` (e.g. `HE100A`) | 2-mouth section recognition, wide- & narrow-flange support |

---

## Key Capabilities

- **True-Geometry Recognition:** Out-of-process OCCT worker measures real cross-sections, true station lengths, miter plane angles, and 360° cope/saddle boundaries with fail-closed validation (rejects multi-solid files and unit mismatches).
- **End-Cut-Aware Bar Sequencing & Common Cuts:**
  - Square-to-square, parallel miter-to-miter, and complementary cope/saddle shared cuts.
  - Section-legal axial roll optimization (`0°/180°` for rectangular/open profiles, `0°/90°/180°/270°` for square tubes, and `0°–359°` cyclic roll discovery for coped round pipes).
  - Common-cut-aware cross-bar compaction: rescues unplaced parts, eliminates trailing bars, and downsizes bars onto shorter stock lengths from finite racks.
- **Shop-Floor Allowances & Stock Rack:**
  - Categorized multi-length, multi-material stock rack with reusable remnant tracking and return-to-rack workflow.
  - Configurable inter-part gap, kerf, start clearance, stock **head-trim allowance** (`HeadTrimMm + KerfMm`), and right clamp deadzone.
- **3D Preview & CAM-Ready Exports:**
  - Interactive dark-themed 3D stock preview with per-part focus, shared-cut markers, and color-by-part mode.
  - Per-stock STEP export with configurable CAM frame conventions (`+X` start, `+X` chuck end, `+Z` vertical) and pairwise 3D boolean interference verification (`0 mm³`).
  - Shop deliverables alongside every run: `plan.json`, `report.md`, `report.html`, `labels.html`, and `cutlist.csv`.
- **Bilingual UI & CLI Automation:** Full **English / Turkish** desktop UI, plus CLI `nest`, `export`, `--head-trim`, and `--repair`.

---

## Build & Test from Source

### Requirements
- Windows x64
- .NET SDK **10.0.302** (see [`global.json`](global.json))

### Build & Run Tests
```powershell
dotnet build TPNA_V2.sln -c Release
dotnet build src/TPNA_V2.Recognition.Worker -c Release
dotnet test TPNA_V2.sln -c Release --no-build
```

> **Note:** `TPNA_V2.Recognition.Worker` is an isolated child process carrying its own `TPNA_V2.Geometry.dll` and OCCT natives. Always rebuild the worker project after modifying `TPNA_V2.Domain`, `TPNA_V2.Geometry`, or `TPNA_V2.Recognition.Isolation`.

### Run Locally
```powershell
# Desktop app (WPF)
dotnet run --project src/TPNA_V2.Desktop -c Release

# CLI: nest a STEP folder with kerf, head trim, and common cuts
dotnet run --project src/TPNA_V2.Cli -c Release -- nest `
  --parts "TestFiles/40x40x4SquareTubeWorkbenchChasisParts/naming/STEP" `
  --stock 6000 --gap 3 --kerf 2 --head-trim 5 --common-cuts true `
  --out out/sq

# CLI: export per-stock STEP files + 3D preview mesh
dotnet run --project src/TPNA_V2.Cli -c Release -- export `
  --plan out/sq/plan.json --out out/sq --preview-mesh
```

### Package Standalone Release
```bash
bash tools/publish-desktop.sh publish
```

Publishes the worker (`publish/worker/` with OCCT natives and third-party license notices) and the WPF desktop app into a single portable folder.

---

## Architecture

```text
src/TPNA_V2.Domain                  Pure C# domain: profiles, end-cut math, sequencing, compaction, validation
src/TPNA_V2.Recognition.Isolation   IPC wire protocols, validation, isolated process host
src/TPNA_V2.Geometry                OCCT 8.0.1 import, section & end measurement, 3D stock export
src/TPNA_V2.Recognition.Worker      Out-of-process CAD worker (--request/--export)
src/TPNA_V2.Application             Orchestration, reports (HTML/MD/CSV/labels), settings, stock rack
src/TPNA_V2.Cli                     CLI host (nest, export, --repair, --head-trim)
src/TPNA_V2.Desktop                 Zero-package WPF desktop app (Setup, Run, Results, 3D Preview, Export)
tests/                              Domain, Isolation, CLI, Desktop, Import, Integration suites (1,136 tests)
```

---

## License & Third-Party Notices

TPNA_V2 is licensed under the **MIT License** — see [`LICENSE`](LICENSE).  
Third-party components — including **Open CASCADE Technology (OCCT 8.0.1, LGPL-2.1 + Open CASCADE Exception)** and **OcctSharp (MIT)** — are documented in [`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md) and bundled in every published package under `worker/licenses/`.
