# Brief — Phase 3: Domain model + wire protocol for OPEN sections

**Read first:** `TubesT_Extraction/FREEFORM_NESTING.md` (the RE evidence) and
`.hermes/plans/2026-11-14_233311-open-section-nesting.md` §4 Phase 3 + §8 (locked decisions).

The RE doc's conclusion, which this phase implements and does **not** extend: *"The next phase is not
'implement the freeform nester'. The nester already does the right thing; what is missing is … a
`SectionShape` member for open profiles, contour-based identity, the wire protocol relaxing 'exactly 360
samples in both arrays' for `OPEN` only, export family mapping, and the orientation convention."*

**Do not build a packer. Do not add rotation search, mirror pairing, or reversal.** TubesT has none of
those for this section class (`XSymmetry` = 0, `TrySegReverse` → 0, `GetSymmetryAngles` → `[0.0]`), and
our kernel already does axial interval fitting.

## Where we actually are — do not redo what is done

| piece | state |
|---|---|
| Phase 0 fixtures | **DONE** — real `TestFiles/U profile - 80x8`, `L Profile` (+ `I Profile`, out of scope) |
| Contour identity (`c84e1cc`) | **DONE** — `OpenContourIdentity`, polyline, UNP ≠ bounding rect proven by mutation |
| Recognition (`991302e`) | **DONE** — `Channel`/`Angle` measured from side occupancy; solid bar still refuses |
| **Domain + protocol** | **THIS PHASE** |
| Export + orientation | next |

Today a channel/angle is **recognised and measured**, then refused **at the domain boundary**. The
reason a user sees is: `OPEN profile MEASURED as Channel 80.000 x 45.000 mm … This is a supported open
section and its geometry was measured …` — i.e. recognition succeeded and the product cannot hold it.

## The three catch-alls that must be closed TOGETHER — this is the crux

Each of these would silently produce a **wrong part** rather than an error. They are the reason this
phase cannot be a one-line enum addition.

**1. `PartRecognizer.SectionFamily` (`:493-498`) — `_ => "RECT"` catch-all.**
```
"RoundPipe" => "ROUND", "Square" => "SQUARE", _ => "RECT"
```
`FamilyChannel`/`FamilyAngle` would be silently relabelled **RECT** and nested as a rectangular tube.
Compare the `ContourSectionReader` family-string trap this project already paid for. Add explicit
members and make an unknown family **fail loudly**, not fall back.

**2. `DomainMapper` (`Recognition.Isolation/Mapping/DomainMapper.cs:33-52`) — `else` → `RectangularTube`.**
Every non-`ROUND` family becomes `SectionShape.RectangularTube` with `TubeProfileDimensions`. An open
profile would get a **wall** it does not have. Dispatch on family and refuse by name anything unmapped.

**3. `ResponseValidator.ValidateSection` (`:194-207`) — the 360-sample requirement, plus the family
whitelist at `:207`.**
This is the "empty inner widths for OPEN only" relaxation the RE doc names:
- `OuterWidths.Length == 360` stays required for **every** family (the support profile is still how a
  closed section is compared);
- `InnerWidths` must be **exactly 360 for closed families** and **exactly empty for `OPEN`**;
- the family whitelist gains the open family, and a **negative case is pinned**: an `OPEN` section whose
  `InnerWidths` is 360 samples, or a closed section whose `InnerWidths` is empty, must be a
  `ProtocolViolation` — not a pass and not a crash.

**The negative case is the deliverable.** The RE doc's whole point is that TubesT *restricts* rather
than extends; our equivalent restriction is "an open section has no bore, so there is no inner width,
and a payload claiming one is lying." Prove it fails closed.

## Domain work

`src/TPNA_V2.Domain/Profile.cs`:
- add the `SectionShape` member for open profiles (name: `OpenProfile` — one member carrying both
  channel and angle, because the *dimension subtype* can distinguish them, or two members if you can
  justify it better; state the choice and why);
- add its dimensions type. **It must have no wall and no inner width** — that is the physical fact. A
  channel has a web, two flanges and a clear mouth; an angle has two legs and an inner flat. Carry what
  `OpenSectionMeasurement` actually measured: height, width, web (nullable/NaN for angle), flange,
  taper, clear span, clear-at-mid-depth. Reuse the record's own vocabulary rather than inventing a
  second one, and **do not put a `WallThicknessMm` on it**;
- extend `SectionShapeRules.Accepts` so shape and dimensions agree, and an open shape with tube
  dimensions is **rejected** (that is a second negative case worth pinning).

**Every file in the tree that touches `InnerWidths`/`Wall1Mm`/`Wall2Mm`** (controller-measured, 15 files) —
decide **per site** whether an open section is legal there, and record the decision in your sub-plan:

```
src/TPNA_V2.Domain/ContourEquivalence.cs          src/TPNA_V2.Domain/ContourIdentity.cs
src/TPNA_V2.Geometry/Export/PartExporter.cs       src/TPNA_V2.Geometry/PartRecognizer.cs
src/TPNA_V2.Geometry/Recognition/ContourSectionReader.cs
src/TPNA_V2.Geometry/Recognition/OpenSectionMeasurement.cs
src/TPNA_V2.Geometry/Recognition/ParametricSection.cs
src/TPNA_V2.Geometry/Recognition/SolidMeasurement.cs
src/TPNA_V2.Recognition.Isolation/Mapping/DomainMapper.cs
src/TPNA_V2.Recognition.Isolation/Mapping/PartRecords.cs
src/TPNA_V2.Recognition.Isolation/Mapping/WireToObservation.cs
src/TPNA_V2.Recognition.Isolation/Protocol/ResponseValidator.cs
src/TPNA_V2.Recognition.Isolation/Protocol/WireDtos.cs
src/TPNA_V2.Recognition.Isolation/Recognition/ContourEvidence.cs
src/TPNA_V2.Recognition.Worker/Program.cs
```

An open section has no wall, so a site that computes a wall must refuse it **explicitly** rather than
receive a NaN and produce nonsense. `PartExporter` matters most: it is next phase's territory, so if it
would silently mis-handle an open section, **guard it now** rather than leave a trap armed.

## Frozen — do not reopen

- open face **DOWN** (UNP: web up, mouth down) — orientation is export's job, but the domain must not
  encode a contradictory convention;
- **mirror = different part → review**, never a silent merge;
- **IPE out of scope** (its fixtures exist only as a future option);
- **STEP only**;
- no new NuGet package anywhere; Desktop stays at zero `PackageReference`.

## Gates — the controller re-runs all of these

1. **Closed tubes byte-identical.** Baseline at `991302e`: SQ job, `plan.json` sha256
   `f342c1a058d10e70…`, 4 stocks, 19 placements, `commonCuts=5`, `remnantMm=4474`. No number may move.
2. **Sigma still refused** by the face-count screen (`ContourSectionIntegrationTests` 5/5).
3. **Solid bar still refuses fast** (35 ms measured at `991302e`).
4. **Cross-hole pipe still classifies** as a round pipe.
5. **The channel and angle now get PAST the domain** — that is this phase's success condition. Run the
   real fixtures and show what happens next (the nester may still reject them; that is fine and should
   be reported honestly, but the refusal must no longer be "cannot hold this section").

## Tests — RED first

- A `Domain.Tests` case constructing an open `CrossSection` and asserting it is accepted, plus its
  dimensions carry **no wall** and **no inner width**.
- The two **negative** protocol cases above (open-with-360-inner, closed-with-empty-inner), each asserting
  a named `ProtocolViolation`, not an exception.
- `SectionShapeRules` rejection for open-shape + tube-dimensions.
- **A mutation-check on each catch-all**: temporarily restore `_ => "RECT"` (and the `else` in
  `DomainMapper`) and show a test fails. If nothing fails, the catch-all was never closed.

## Discipline

- Redirect long output to a file (`> out/p3-*.log 2>&1`). **Never pipe through `grep`/`tail`.** xunit
  console output is truncated in this repo — write probe output to a file under `out/`.
- Shell is git-bash; native tools take `C:/...` paths.
- Do not modify `TestFiles/`. Do not touch `ContourSectionIntegrationTests`.
- Baselines: Domain **200**, Import **106**, Isolation **68**, Cli **116**, Desktop **78**. Measure them
  yourself and report your numbers.
- Do not run the whole `Geometry.IntegrationTests` suite (known pre-existing failure,
  `IsolatedWorkerRealTests.ProseJunkStepIsHandledInsideTheChildProcessOnly`).
- **A previous phase in this program died mid-run and left a build that compiled but failed 7 tests.**
  Before you report, confirm: `dotnet build` clean, the suites you claim green actually green **as you
  ran them**, and no `MUTATION` marker left in `src/`. The controller found that failure by running the
  suite after the child had claimed success.
- **Do NOT commit.**

## First action

Write `.hermes/plans/briefs/phase3-subplan.md` with: the `SectionShape`/dimensions design and why; every
catch-all you close with its `file:line`; every consumer of `InnerWidths`/`Wall1Mm`/`Wall2Mm` you found
and the per-site decision; the negative protocol cases with their literal expected violation codes; the
RED test names; measured baselines; and the rollback point. Report that path. Do not edit `src/` or
`tests/` before it exists.

Then report: sub-plan path, commit-ready file list, per-gate results, the closed-tube comparison, both
mutation results, and **anything you judged wrong in the existing design but were not asked to change**.
