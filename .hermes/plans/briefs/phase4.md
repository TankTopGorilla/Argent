# Brief — Phase 4: EXPORT an open profile, oriented as the shop cuts it

**Repo** `C:/Users/Berke/Desktop/TPNA_V2`, branch `feat/occtsharp`, HEAD `7e9e5e7`.
**You own this phase end to end.** Write `.hermes/plans/briefs/phase4-subplan.md` BEFORE you edit
`src/` or `tests/`, then execute it. Placement, report and acceptance are other phases — export only.

---

## 1. Goal in one paragraph

A placed `CHANNEL` or `ANGLE` must export a STEP stock file whose profile is oriented the way the shop
cuts it, **without a 360-ray scan**. Today the export of an open-profile job hangs and then fails: it
falls through to the ray sweep, which burns ~348 s per part and the harness kills it.

## 2. The measured symptom — start here

```
dotnet run --project src/TPNA_V2.Cli -c Release -- nest --parts "TestFiles/U profile - 80x8/STEP" \
  --cutting-list "TestFiles/U profile - 80x8/PartTable.csv" --stock 12000 --gap 3 --kerf 0 --out out/X
# exit 0, stocks=2, review=0   <- nesting is fine

dotnet run --project src/TPNA_V2.Cli -c Release --no-build -- export --plan out/X/plan.json --out out/Y
# exit 124 after 200 s, worker killed:
#   "worker exited abnormally (exit code 143) before writing a response
#    | [phase] scan progress rays=360/360 fine=103 elapsed=35370ms"
```
`exit code 143` is the harness SIGTERM, not a product verdict — do not report it as a crash.

## 3. Verified root cause (each line checked at `file:line`)

`PartExporter.Measure` (`src/TPNA_V2.Geometry/Export/PartExporter.cs`):

```
ParametricExportSectionResult parametric = ParametricExportSection(shape, station, axis);   // :354
if (parametric.Failure is not null) { ... }                                                 // :355
SectionObservation section = parametric.Section ?? RaySection(shape, axis, station);        // :362
```

`ParametricSection` only knows `"RoundPipe" | "Square" | "RectangularTube"`
(`Recognition/ParametricSection.cs:660`, `:744`). An open profile makes `TryRead` return false →
`ParametricExportSectionResult.RayFallback()` (`:412`, `:427`) → `RaySection` → the 360-ray sweep.
**The export path never consults the contour reader**, which already settles these parts in ~0.1 s.

## 4. Why you cannot just reuse the tube profile angle

`PartExporter.cs:568` builds the stock frame from **one scalar**:

```
StockFrameBuilder.Build(meas.Axis, meas.U, meas.V, meas.Section.ProfileAngleDeg, meas.TMin, input.StartMm)
```

and `ProfileAngleDeg` comes from `SectionProfileAngle.TryFromSupportWidths(outer, …)` (`:486`) — the
**minimum-support-width / thin direction** (`Domain/SectionProfileAngle.cs`). An open profile has **no
support-width profile at all**: its area centroid lies outside the steel, so the ray cast throws and
`OuterWidths` is legitimately empty (measured on both fixtures, Phase 3b). `SectionProfileAngle`
therefore cannot orient an open part, and any attempt to synthesise a width profile would be a
bounding box in disguise — **which is forbidden in this project** (see §7).

## 5. The orientation does not exist yet — here is exactly what is missing

Open profiles are oriented by their **facing**, not by a thin direction. That angle IS computed today
and then **thrown away**:

`Recognition/ContourSectionReader.cs:1260 TryMinAreaFrame` computes `longAxisU, longAxisV` (`:1312`,
`:1320-1323`) — the frame's rotation **inside the section's (u, v) basis** — uses it to build
`ringInFrame`, and then constructs:

```
frame = new OpenFrame(ringInFrame, halfLong, halfShort, 2 * halfLong, 2 * halfShort);   // :1331
```

`OpenFrame` (`:1370`) is `(Ring, HalfLongMm, HalfShortMm, LongLengthMm, ShortLengthMm)` — **the angle is
not a field**, so every consumer downstream of the classifier has lost it. The occupancy tests
(`SideOccupancy`, `fullAp/fullAm/fullBp/fullBm`, `webSign` at `:941`) are all expressed relative to that
frame, so the "which side is the mouth / the web" fact exists but only as **prose** in
`WebSide: "web: the full side opposite the mouth"` (`:975`).

So this phase must:
1. **carry the frame angle** out of `TryMinAreaFrame` and the open measurement (new data, narrowly);
2. derive, from the measured occupancy, **which direction the open face points inside (u, v)**;
3. apply the LOCKED orientation rule (below) as a rotation about the part axis;
4. keep the closed-tube path bit-identical.

## 6. LOCKED orientation rules — do not re-invent, do not infer per part

Decided by the user (D1), verbatim reasoning: *"Imagine it like real U and make the up face the
bottom one."*

- **UNP / channel: the OPEN FACE POINTS DOWN, the web is UP.** The web (the full side) is the top.
- **ANGLE: the long leg horizontal, the open corner facing UP.**
- Mirror is a **different part** (D2): never silently merge a mirrored profile onto its counterpart.
- **STEP only** (D4). IGES/CAM-native output is out of scope.

If the measured geometry cannot support this rule, **refuse by name** with a reason a machinist can act
on. Never emit a part in an arbitrary orientation and never pick an orientation silently.

## 7. Constraints — non-negotiable

- **A bounding box is NEVER a nesting or export input.** The user's central, repeated rule, verbatim:
  *"no bounding box. this is the pure aim of this project... i didnt reverse engineer tubest to ask you
  if you can use bbox. Do it correctly."* The measured station span may be used ONLY as a test oracle.
- **`TPNA_V2.Domain` stays pure.** No OCCT/CAD types. Domain ← Recognition.Isolation ← Application.
- **Closed-tube export must not move by a byte.** SQ job `plan.json` sha256
  **`f342c1a058d10e70…`**; the PIPE/RECT/SQ45 acceptance numbers; and `ExportSectionTally.RayScan` must
  stay **0** for the square job (there is an existing test asserting exactly this — `ExportSectionTests.cs:69`).
- **No new NuGet packages.** `TPNA_V2.Desktop` has zero `PackageReference`.
- **`TestFiles/` is read-only.** Scratch goes to `out/`.
- **Rebuild the recognition worker before measuring** — it carries its OWN `TPNA_V2.Geometry.dll`.
  The stale-DLL trap already produced a phantom 348 s scan in this exact phase; `--no-build` is how.
  Never build the whole solution while a worker runs; never kill a worker.
- **Redirect test output** (`> out/x.log 2>&1`). Never pipe a long run through `grep`/`tail`.
- **Mirror disclosure already works** (`Application/EndCutMirrorWarnings.cs`, HD-1). Do not duplicate it,
  and do not let your orientation change its behaviour.

## 8. Tests — RED first, and pin the measurement, not the field

Write the RED before the production change and report the exact `Failed!`/`Passed!` lines.

Required:
1. **An open-part export completes without a ray scan.** Assert `ExportSectionTally.RayScan == 0` for the
   U and L fixtures — this is the assertion the current code fails, and the one that proves the new
   reader path is wired rather than merely present. A test that only asserts "export succeeded" would
   pass on the ray path if it were fast enough.
2. **Orientation is physically right.** Export an actual channel stock and assert the open face points
   **−Z** (down) and the web +Z (up) in the stock frame, with a concrete expected value taken from
   the geometry — not from the code's own output. For the angle, the long leg horizontal and the open
   corner up. Use the true station measurement, never a bounding box.
3. **The exported stock re-imports** with the expected solid count and is disjoint at 0 mm³ between
   placed parts.
4. **A closed tube is untouched** — byte-identical output and `RayScan == 0`.
5. **A refused orientation names its reason** (negative control) — e.g. a profile whose occupancy does
   not match either supported rule must be refused, not exported arbitrarily.

## 9. Traps already measured in this repo — do not rediscover

- **An open profile's `OuterWidths` is EMPTY by geometry, not by gap.** Do not "fix" `SupportWidths`;
  it is correct for a closed tube. Do not require 360 samples on the open path.
- **Guard ORDER is a silent failure.** A previous phase lost a day to a mapper that checked a generic
  null guard before its open arm. Make sure your new export arm is actually reachable, and assert the
  evidence token only your arm emits.
- **A helper and its call site can emit the same observable** — pin a token only the call site emits.
- **Mutation-check the WIRING, not just the pure function.** One phase shipped a hook whose removal left
  299 tests green while the feature silently vanished. Each mutation: apply, show red, restore, show green.
- **Widen every consumer of a discriminant you touch.** A new family/member turns each default arm into a
  silent wrong answer — grep the name across the tree first.
- **`AnalyzeEnds` is already measured for open parts** (MITER both ends) — reuse it, do not re-derive.
- **The fixtures contain TWO pose clusters related by a 180° rotation** (measured: 0.239 mm U / 0.377 mm L).
  That is an open grouping defect recorded in `TODO.md`, **out of scope here**. Do not "fix" it, and do
  not let it change how you orient a part — orientation is about the mouth, not about which cluster
  the file landed in.

## 10. Your test filters only

```
dotnet test tests/TPNA_V2.Domain.Tests -c Release --filter "FullyQualifiedName~YOUR_TESTS"
dotnet test tests/TPNA_V2.Geometry.ImportTests -c Release --filter "FullyQualifiedName~YOUR_TESTS"
```
The controller runs the full gate, the real-CAD suites and the acceptance matrix.
Known pre-existing red, out of scope, do not fix or weaken:
`IsolatedWorkerRealTests.ProseJunkStepIsHandledInsideTheChildProcessOnly`.

## 11. Report back

1. Your sub-plan path, and every place this brief was **wrong**, with the measurement that shows it.
   Two earlier children correctly overruled controller briefs; that is valued, not penalised.
2. The RED line you saw, then GREEN.
3. Each mutation and which test caught it.
4. Real-fixture export results: solids, wall clock, `RayScan`, and the orientation you measured
   (numbers, not adjectives). Plus the SQ hash.
5. Anything unverified — mark it **UNVERIFIED**. Never claim a test ran if it did not.

**Do not commit.** Stage explicit paths only (never `git add .hermes/plans/briefs/`); the controller
reviews and commits.
