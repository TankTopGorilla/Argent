# Phase D brief — wire the contour reader into `PartRecognizer`

**Read this brief in full, then write your own sub-plan before touching any product code.**

> This is the phase where the refactor reaches production. It is also the phase that can regress a
> working product. Read the tests that pin behaviour BEFORE designing anything.

## Repo facts (do not re-derive)

- Root: `C:/Users/Berke/Desktop/TPNA_V2`, branch `feat/occtsharp`, HEAD `0298190`.
- Shell is **git-bash** (POSIX); native tools need `C:/...` paths.
- `TPNA_V2.Geometry` (`net10.0-windows`), OcctSharp 8.0.1-preview.85.
- **Baselines, all verified by the controller — do not re-run the heavy suite to re-derive them:**
  `ImportTests` **37**, `Domain` **151**, `Cli` **52**, `Isolation` **68**, `Desktop` **37**,
  `Geometry.IntegrationTests` **110**.

## Mandated first step

Write `.hermes/plans/briefs/section-D-subplan.md` with: the exact insertion point, which evidence
strings change, how you keep the pinned assertions green, the RED tests, and the rollback point.
**No `src/` edit before it exists.** Report its path.

## The wiring point (read these before designing)

`src/TPNA_V2.Geometry/PartRecognizer.cs`, in `Observe`, the block commented
`// ---- Parametric first (A6) ----` (around lines 104–140):

```csharp
parametricOk = ParametricSectionReader.TryRead(shape, out parametric, out parametricReason);
...
if (parametricOk && parametric is not null)
{
    return ObserveParametric(path, format, shape, parametric, evidence, phase);
}
```

**`ObserveParametric` is already the right shape for your work.** It re-derives stations
(`SolidMeasurement.Stations`), vertex stations and ends (`AnalyzeEnds`) itself, using
`parametric.Axis` and `parametric.OuterWidthsMm`. So a `ParametricSection` built by
`ContourSectionReader` flows through it unchanged — **you do not need to touch `ObserveParametric`'s
geometry**, only the evidence lines that describe the sections.

## Your job

**Insert the contour path as the SECOND attempt, between the face census and the ray fallback.**

Order must be: face census (`ParametricSectionReader`) → **contour**
(`ContourSectionReader`) → topology pre-screen → ray fallback.

Why that order and not contour-first: the face census is ~1 ms and is the established, heavily-tested
STEP path. The contour cut costs 5–115 ms. Keeping the cheap fast path first preserves every existing
STEP behaviour bit-for-bit and confines the new code to parts that currently take 30 s–4 min. Say so in
your sub-plan; if you believe contour-first is correct, argue it with measured numbers instead.

### Evidence contract — this is where regressions live

These strings are asserted by existing tests. Grep for each before you change it:

| String | Pinned by | Requirement |
|---|---|---|
| `sectionSource=parametric` | `NewFixtureRealTests.cs:183`, `ParametricPipeTests.cs:73,76` | the STEP path must keep emitting it |
| `faces=4` (coped pipe) | `ParametricPipeTests.cs:76` | must keep appearing for the P3 cope |
| `prismaticBetweenStations=True` | `IsolatedWorkerRealTests.cs:63` | must keep appearing |
| `sectionSource=rayFallback` | several | keep for genuinely fallback parts |

A contour-derived section has **no body face group**, so `parametric.BodyFaceCount` will be 0 which
would render as `faces=0`. Decide deliberately and state it in your sub-plan:
- emit a DISTINCT source token for the contour path (e.g. `sectionSource=contour`) plus its loop count,
  and keep `sectionSource=parametric` meaning "face census"; **or**
- keep one token and add `method=contour` beside it.
Whichever you pick, the three assertions above must stay green, and the trajectory must be greppable in
the evidence (a reviewer should be able to tell from the evidence alone which path classified a part).

### Requirements

1. **Contour attempt only when the census refused.** Capture its reason as evidence, as the ray
   fallback already does.
2. **Axis and station.** The census may have failed before producing an axis. Derive the axis with
   `SolidMeasurement.DetectAxis(shape, out weight)` and the station from
   `SolidMeasurement.Stations`. Reuse `ContourSectionReader.TryRead` then `TryClassify`. `BodyFaceCount:
   0`, `AxisExtentMm: span` (state this in the sub-plan — `AxisExtentMm` feeds a `coverage` evidence
   line, so explain what coverage means for a contour part).
3. **Sigma must still be refused fast** — through `TryClassify`'s multi-interval verdict, and it must
   not reach the ray fallback. The `MaxSectionFaces` pre-screen stays where it is (phase E removes it).
4. **A contour failure must degrade, never fail the part.** Catch non-`NativeEnvironmentException`
   exceptions into the reason and fall through to the ray fallback; `NativeEnvironmentException` must
   still escape untouched.
5. **No behaviour change for STEP fixtures.** The face census still wins for them.

## Tests — `tests/TPNA_V2.Geometry.IntegrationTests/ContourSectionIntegrationTests.cs`

This is real-CAD work; it belongs here (110 baseline).

Required cases (minimum **4 `[Fact]`s**):

| Test | Assertion |
|---|---|
| `Ig_iges_square_45_nests_without_the_ray_fallback` | IGES SQ45 → `Observed`; family `SQUARE`; D 45.000 (±0.05); walls 2.000 (±0.05); **evidence contains your contour token and NOT `sectionSource=rayFallback`**; wall clock **< 5 s** |
| `Ig_iges_round_pipe_matches_its_step_twin` | IGES Ø32 pipe → `Observed`, `ROUND`, length 682.000 (±0.5); and its section agrees with the STEP twin within 0.05 mm |
| `Sigma_is_refused_by_the_contour_reader_in_seconds` | SIGMA → `MeasurementFailed`/review, reason mentions multi-interval, **< 20 s**, and no ray scan ran (no `scan progress` in evidence) |
| `Step_path_still_reports_the_face_census` | STEP SQ45 → evidence still contains `sectionSource=parametric` and the section is 45.000 |

Use the existing test helpers (`TestPaths`, `IsolatedPartRecognizer` with `WorkerPath`) exactly as
`ParametricPipeTests` does — **the recogniser runs in the production worker**, so **rebuild the worker**
before measuring or your test will silently measure stale geometry:

```bash
dotnet build src/TPNA_V2.Recognition.Worker -c Release
```

State that in your sub-plan; it is the single most common source of false results in this repo.

## Verification you must run (and may take ~10 min — that is fine)

```bash
dotnet build TPNA_V2.sln -c Release                                     # 0 errors
dotnet test tests/TPNA_V2.Geometry.ImportTests -c Release --nologo       # 37
dotnet test tests/TPNA_V2.Geometry.IntegrationTests -c Release --nologo \
  --filter "FullyQualifiedName~ContourSectionIntegrationTests"          # your 4+
```

You may **also** run these focused filters (they are the ones your change can break):
```
--filter "FullyQualifiedName~ParametricPipeTests|FullyQualifiedName~ExtentIdentityTests"
```

Do **NOT** run the whole Integration suite (tens of minutes) — the controller runs that gate.

## Ground rules

- No tolerance-constant changes (`FlatFitResidualMm`, `ConstantToleranceMm`, `MaxSectionFaces` stay).
- No `TestFiles/` edits, no `dotnet format`.
- Do not edit `SectionContour.cs` or `ContourSectionReader.cs` — if you find a defect there, **report
  it**; a fix is the controller's call.
- Stage exactly your files. **Never `git add -A`.**

## Commit contract

```
src/TPNA_V2.Geometry/PartRecognizer.cs
tests/TPNA_V2.Geometry.IntegrationTests/ContourSectionIntegrationTests.cs
```
Message: `feat(geometry): classify unrecognised sections from their contour before the ray fallback (phase D)`

## Final report format

```
SUB-PLAN: .hermes/plans/briefs/section-D-subplan.md
COMMIT: <sha> <subject>
RED:    <failing line seen>
GREEN:  <passing line seen>
WIRING: <the exact insertion point and the path order>
EVIDENCE: <token(s) you emit and the grep proving the 3 pinned assertions stayed green>
TABLE: <IGES SQ45 / IGES pipe / STEP SQ45 / SIGMA — family, D, walls, wall clock, path taken>
TIMING: <IGES SQ45 before was 28-95 s per scan; state the new measured number>
DEVIATIONS: <numbered, or "none">
UNVERIFIED: <or "none">
```
