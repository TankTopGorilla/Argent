# TPNA_V2

True-geometry nesting for tube and profile parts, with a Windows desktop app and a
command-line host. It reads a folder of STEP/IGES parts plus a PartTable cutting list,
recognises each part's real section and end planes, nests the parts onto stock bars, and
exports one STEP file per stock containing the placed original solids.

> This branch (`feat/occtsharp`) moves the CAD layer to the MIT-licensed **OcctSharp**
> wrapper and OCCT 8.0.1 on **.NET 10**. `master` remains the Occt.NET 7.9 / .NET 8
> v0.5-desktop build and is the fallback until the migration is merged.

## Requirements

- Windows x64
- .NET SDK **10.0.302** (see `global.json`)
- No CAD application or licence server; OCCT runs in-process

## Build and test

```bash
dotnet build TPNA_V2.sln -c Release

# fast suites
dotnet test tests/TPNA_V2.Domain.Tests -c Release
dotnet test tests/TPNA_V2.Recognition.Isolation.Tests -c Release
dotnet test tests/TPNA_V2.Cli.Tests -c Release
dotnet test tests/TPNA_V2.Desktop.Tests -c Release
dotnet test tests/TPNA_V2.Geometry.ImportTests -c Release

# full CAD suite (slow, real STEP/IGES fixtures)
dotnet test tests/TPNA_V2.Geometry.IntegrationTests -c Release
```

The recognition worker is a separate process (`src/TPNA_V2.Recognition.Worker`) that
carries its own `TPNA_V2.Geometry.dll` and the OCCT natives in `occt/`. Rebuild the
worker after any Geometry change, or the CLI/tests may run against a stale geometry DLL.
A recognition worker must not be running while you rebuild the solution.

## Run

```bash
# CLI: nest a folder against a cutting list
dotnet run --project src/TPNA_V2.Cli -c Release -- nest \
  --parts "TestFiles/40x40x4SquareTubeWorkbenchChasisParts/naming/STEP" \
  --cutting-list "TestFiles/40x40x4SquareTubeWorkbenchChasisParts/naming/PartTable 40x40x4.csv" \
  --stock 6000 --gap 3 --kerf 0 --out out/sq

# Desktop (WPF)
dotnet run --project src/TPNA_V2.Desktop -c Release
```

`--selftest` renders every screen headlessly; `--smoke` runs recognition + export
without a UI. Both are used by CI-style verification.

## Layout

```
src/TPNA_V2.Domain                pure model: parts, binding rules, placement, validation
src/TPNA_V2.Recognition.Isolation parent-facing boundary: process host, wire DTOs, mapping
src/TPNA_V2.Geometry              child-side CAD: import, measurement, recognition, export
src/TPNA_V2.Application           orchestration: runner, report/export services, settings
src/TPNA_V2.Cli                   CLI host (args, console, exit codes)
src/TPNA_V2.Desktop               WPF app (setup → run → results → export)
src/TPNA_V2.Recognition.Worker    isolated recognition process
tests/                            Domain, Isolation, CLI, Desktop, Import, Integration, Geometry
```

Domain never references CAD types. Application references Domain + Isolation only.
Desktop references Application only. Geometry and the worker are the only projects that
touch OCCT.

## Publish

```bash
bash tools/publish-desktop.sh [out-dir]
```

The script publishes the worker first (so `WorkerPathResolver` finds it beside the
desktop exe), publishes the app, checks the `occt/` natives, and copies the third-party
licence bundle to `<out>/worker/licenses/`.

## Licence

TPNA_V2 is MIT-licensed — see `LICENSE`. Third-party components, including OCCT
(LGPL-2.1 + Open CASCADE Exception) and the OcctSharp wrapper (MIT), are listed in
`THIRD-PARTY-NOTICES.md`. A published folder carries the full notice bundle under
`worker/licenses/`.
