# TPNA_V2 — Phase 0 technical spike (DISPOSABLE)

This folder is **throwaway experimental code**, deliberately kept outside `src/` and
`tests/`. Nothing here is part of the future product implementation and nothing here
should be referenced by product assemblies.

Purpose (per `docs/TPNA_V2_Architecture_and_Roadmap_v1_1.md`, Phase 0 exit criterion):
prove that the candidate CAD kernel/.NET binding can

1. import single-part STEP and IGES (status, units, solid count, validity, bbox),
2. place two rigid-transform instances of one part separated along +X,
3. export them as ONE STEP file and ONE IGES file (no stock solid),
4. reopen the exports with both instances and correct positions,
5. perform true solid-to-solid minimum distance and interference checks.

## Layout

```
spike/
├── README.md                  (this file)
├── fixtures/                  (real samples + provenance; synthetic negatives generated at runtime)
├── artifacts/                 (exports + spike log produced by the run)
└── Phase0.CadSpike/           (console app)
    ├── Phase0.CadSpike.csproj
    ├── NativeLoader.cs        (native OCCT DLL path registration — see comment)
    └── Program.cs
```

## Reproduce (Windows, from `C:\Users\Berke\Desktop\TPNA_V2`)

```
cd C:\Users\Berke\Desktop\TPNA_V2\spike\Phase0.CadSpike
dotnet build -c Release
dotnet run -c Release -- probe      # API-surface capability probe (reflection dump)
dotnet run -c Release -- all        # full spike; writes artifacts\spike_log.txt
```

Requirements: .NET SDK (tested 10.0.302 building net8.0-windows), x64 Windows.
No OCCT install needed — native OpenCASCADE DLLs are shipped inside the NuGet package.

## Candidate binding under test

`Occt.NET` 7.9.0 (NuGet) — third-party C++/CLI wrapper of Open CASCADE Technology 7.9.0.
See `../docs/TPNA_V2_Phase0_Spike_Report.md` for findings, licensing questions and the
GO/NO-GO recommendation.
