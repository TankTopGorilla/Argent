# Phase 4 sub-plan — EXPORT an open profile, oriented as the shop cuts it

Author: subagent (Phase 4). Brief: `.hermes/plans/briefs/phase4.md`.
Repo `C:/Users/Berke/Desktop/TPNA_V2`, branch `feat/occtsharp`, HEAD `9eab3a8`
(`7e9e5e7` + the brief commit; no product code differs from the brief's cited HEAD).

Every number below is **measured this session**, not copied. Probes: `scratch/p4-probe/`,
`scratch/p4-probe2/`; raw output `out/p4/probe1.txt`, `out/p4/probe2.txt`, `out/p4/probe2b.txt`.

---

## 0. Baselines measured BEFORE touching `src/` or `tests/`

| gate | measured | log |
|---|---|---|
| SQ closed-tube nest | exit 0, `stocks=4 unplaced=0 blocked=0 review=0`, `plan.json` sha256 **`f342c1a058d10e70f2bf1e8fc3d1a4eeb5a19da8774dc3b1d181227813ed7c81`** | `out/p4/sq-base.log` |
| SQ closed-tube export | exit 0, 4 stocks, 2.2 s total | `out/p4/sq-exp-a.log` |
| U channel nest | exit 0, `stocks=2 unplaced=0 review=0` | `out/p4/u-base.log` |
| **U channel export — THE SYMPTOM** | **exit 2 after 90 s**: `export worker exceeded the 90s timeout … [phase] scan progress rays=360/360 fine=103 elapsed=38388ms` | `out/p4/u-export-base.log` |

The symptom reproduces exactly as the brief states (38.4 s of ray scan for **one** stock; the
harness kills the batch). Nesting is fine; export is the wall.

---

## 1. What I measured that changes the plan

### 1.1 CONFIRMED at the seam: the parametric reader refuses both open fixtures
`ParametricSectionReader.TryRead` returns false for all eight real parts — it is not a tube:

- channel: `no prismatic tube body (14 faces = 4 cylinder / 10 plane …); cylinder body radii are not
  coaxial (axis origins 76.355 mm apart)`
- angle: `… cylinder body group has 2 distinct radii (12.000x1, 6.000x2) - a round pipe needs exactly two`

So `ParametricExportSection` → `RayFallback()` → `RaySection` → the sweep. **Root cause confirmed.**

### 1.2 CONFIRMED: the contour reader settles both fixtures in ~15 ms
`ContourSectionReader.TryRead` + `TryClassifyOpen`, per part, mid-station:

| part | TryRead | TryClassifyOpen | family | H x W | web | flange | taper | clear |
|---|---|---|---|---|---|---|---|---|
| U P1..P4 | 0.003–0.016 s | 0.0004–0.014 s | Channel | 80.000 x 45.000 | 5.500 | 7.789 | 6.070 | 76.355 |
| L P1..P4 | 0.003–0.004 s | 0.0001–0.001 s | Angle | 110.000 x 110.000 | NaN | 9.000 | 0.000 | 101.000 |

That is ~0.02 s against ~38 s per stock. The reader is the answer; it is simply never consulted.

### 1.3 CONFIRMED: the frame angle is computed and discarded, and it is basis-relative
I re-implemented `TryMinAreaFrame`'s arithmetic independently in the probe (same hull, same
`area < bestArea - 1e-9` tie-break, same long-axis swap) and it reproduces the reader's own
`Evidence` string on every fixture. The frame rotation `longAxisU/longAxisV` **inside (u, v)** is:

| part | export axis | longAxis (u,v) | angle | long x short |
|---|---|---|---|---|
| U P1 | (0.500,−0.866,0) | (1.000000, 0.000000) | 0.000000° | 80.000 x 45.000 |
| U P2 | (0, 1, 0) | (1.000000, 0.000000) | 0.000000° | 80.000 x 45.000 |
| U P3 | (1, 0, 0) | (1.000000, −0.000000) | −0.000000° | 80.000 x 45.000 |
| U P4 | (0.882,−0.471,0) | (1.000000, −0.000000) | −0.000000° | 80.000 x 45.000 |
| L P1 | (0.882,−0.471,0) | (1.000000, 0.000000) | 0.000000° | 110.000 x 110.000 |
| L P2 | (0, 1, 0) | (0.000000, 1.000000) | 90.000000° | 110.000 x 110.000 |
| L P3 | (1, 0, 0) | (0.000000, −1.000000) | −90.000000° | 110.000 x 110.000 |
| L P4 | (0.500, 0.866, 0) | (−0.000000, 1.000000) | 90.000000° | 110.000 x 110.000 |

**This is the load-bearing measurement for the angle.** The four L parts are the *same profile* in
four different poses, and the frame angle differs by pose — 0°, 90°, −90°, 90°. So the angle MUST be
carried out of `TryMinAreaFrame` and added to whatever the facing rule computes; a constant
(e.g. "angle = 0 always") would be right for one part and wrong for three.

**The channel's frame angle is 0.000000° on all four parts.** That is not a bug and not a shortcut:
the channel's minimum-area rectangle is *unique* (80 ≠ 45), so the calipers always land on the same
axis. It also means the channel test cannot by itself distinguish "carried the angle" from "used
zero" — see §5, mutation M3.

### 1.4 CONFIRMED: the export axis and the reader's canonical axis agree exactly
`dot(exportAxis, canonicalAxist) = 1.000000000` on all eight parts, so `SectionFromParametric`'s
`AxisAgreementCos` screen transfers to the contour path unchanged (I reuse the constant).

### 1.5 The occupancy facts, and what the "facing" actually is
Measured occupancies (my independent arithmetic; matches the reader's `Evidence`):

| part | atShort+ | atShort− | atLong+ | atLong− |
|---|---|---|---|---|
| U P1 | 1.0000 | 0.0456 | 1.0000 | 1.0000 |
| U P2 | 0.0456 | 1.0000 | 1.0000 | 1.0000 |
| U P3/P4 | 1.0000 | 0.0456 | 1.0000 | 1.0000 |
| L P1 | 1.0000 | 0.0273 | 0.0273 | 1.0000 |
| L P2..P4 | 0.0273 | 1.0000 | 0.0273 | 1.0000 |

(the small non-zero values are the R8/R9 fillet toes lying on the bare side; the reader's
`OccupancyBareFraction = 0.10` is what makes them "bare", so I reuse that constant rather than
invent a new epsilon.)

**Channel.** 3 full sides, one bare long side. The web is the full long side (`webSign`), the mouth is
the bare one. Facing ≡ the **outward normal of the web**, negated. Measured web normals in world
coords: P1 (−0.866,−0.500,0), P2 (1,0,0), P3 (0,−1,0), P4 (−0.471,−0.882,0) — i.e. genuinely
arbitrary per file, which is exactly why the facing must be derived, not assumed.

**Angle.** 2 adjacent full sides, 2 bare. The "facing" is the open corner. The datum I use: the
outward normal of the **constant-SHORT full side** (the long leg's outer face). Its world normals:
P1 (−0.471,−0.882,0), P2 (0,0,−1), P3 (0,0,−1), P4 (0,0,−1). Negating it gives "up".

### 1.6 **THE BRIEF IS PARTLY WRONG (item 2 of §8): "long leg horizontal" is UNDEFINED for these fixtures, and my rule must say so**

`I Profile`/L fixture is an **equal-leg** angle: measured frame extents 110.000 x 110.000 on all four
parts, `HeightMm == WidthMm == 110.000`, `clear = 110.000 − 9.000 = 101.000`. Both legs are 110 mm.
"Long leg horizontal" therefore selects neither leg, and any code that claims to have chosen "the
long leg" on this fixture would be reporting a decision it did not make.

What IS decided, and what I implement for ANGLE: **a leg's outer face is horizontal (a leg is laid
flat), and the open corner faces UP** — i.e. the notch bisector points +Z. That is the shape of the
user's locked sentence for the UNP ("make the up face the bottom one") applied to an L, and it is
decidable on an equal-leg angle. `HeightMm == WidthMm` within the reader's own `DimensionToleranceMm`
(0.05) is reported as an equal-leg angle and the rule stands unchanged; for a genuinely unequal-leg
angle the same datum (the constant-SHORT full side = the leg that projects along the SHORT axis)
is the one laid flat, which IS the long leg whenever `Height > Width`. So the implemented rule is
a strict generalisation of the brief's words and is decidable on both. I record this in the report
as a brief correction, not as a silent reinterpretation.

### 1.7 **THE BRIEF IS WRONG (item 4 / §7): the closed-tube STEP file CANNOT be byte-identical**
`ShapeExchange.WriteStep` writes a wall-clock stamp and a per-process translator counter:

```
det1.step: FILE_NAME('Open CASCADE Shape Model','2026-11-21T17:15:09',…)   PRODUCT('… 8.0 1',…)
det2.step: FILE_NAME('Open CASCADE Shape Model','2026-11-21T17:15:10',…)   PRODUCT('… 8.0 2',…)
```
Two writes of the *same in-memory compound* one second apart differ (sha256 `5831792e…` vs
`41febd8a…`). So "byte-identical output" is **not testable as a file hash** and never was; what IS
testable, and what the gate really means, is:
- the SQ **nest** `plan.json` stays byte-identical (`f342c1a0…`) — that item holds and I re-run it;
- the SQ **export** is *numerically identical*: same stock set, same per-solid spans, same
  per-solid volume, same section — asserted with tolerances, plus `RayScan == 0`.
I will pin exactly that and state it plainly in the report.

### 1.8 A stock file cannot be re-imported through `CadImporter`
`CadImporter.TryImport` refuses a multi-solid file: *"4 solids in the file — one part per file is
expected"*. The existing exporter already handles this by using `ShapeExchange.ReadStep` +
`GetSubShapes(ShapeKind.Solid)` for its read-back proof. My re-import test uses the same API
(good: it is the same reader the product's own proof uses, not a test-only path).

### 1.9 The disjointness oracle works
`Shape.Common(a, b)` + `InspectProperties(Volume).Mass` gives **0.000000000 mm³** for two boxes 30 mm
apart and 1000.0 for coincident ones. So "disjoint at 0 mm³" is measurable directly, no bbox.

---

## 2. Design — the smallest change that carries the fact

Four pieces, in dependency order. **Domain stays pure** (no CAD, no Occt).

### 2.1 `Domain/OpenProfileFacing.cs` (NEW, pure) — the rule, as arithmetic

```
public enum OpenProfileFacing { Channel, Angle }          // the two shapes the rule supports
public static class OpenProfileFacingRule
    // Facing direction of an open section inside the section's own (u,v) basis.
    // Inputs are measured facts only: family, the frame rotation, and the four occupancies.
    public static bool TryFacingAngleDeg(
        string family,                       // ContourSectionReader.FamilyChannel / FamilyAngle
        double longAxisU, double longAxisV,  // the frame rotation INSIDE (u,v)  <-- carried out
        double occLongPlus, double occLongMinus,   // constant-SHORT sides  (web / mouth / leg faces)
        double occShortPlus, double occShortMinus, // constant-LONG  sides  (flange faces)
        out double thinDirectionAngleDeg,    // the angle to hand StockFrameBuilder (thin -> +Z)
        out string? failure)
```

Why this shape:
- it consumes **exactly** the four occupancies the reader already computes and already prints in
  `Evidence`, so the rule and its evidence cannot drift;
- it returns the **thin-direction angle** — the same scalar `StockFrameBuilder.Build` already
  takes — so **`StockFrame` and its 82 tests do not move a byte**. That is the "keep the closed
  path identical" guarantee by construction, not by care.

The arithmetic. Let `L = (longAxisU, longAxisV)` (unit, in (u,v)) and `S = (−longAxisV, longAxisU)`
(the frame's short axis, same handedness the reader uses at `:1324`).

- **Channel**: `webSign = occLongPlus >= full ? +1 : −1`; the web's outward normal is `webSign·S`;
  the mouth faces `−webSign·S`. Thin direction = the web normal itself (`webSign·S`), because
  casting it to +Z is what puts the mouth at −Z.
- **Angle**: `flatSign = occLongPlus >= full ? +1 : −1` selects the constant-SHORT full side (the leg
  laid flat). Its outward normal is `flatSign·S`. Thin direction = `−flatSign·S` — the "up" that
  lays that leg's outer face down on the stock's Y-Z plane and puts the notch bisector on +Z.
  (Measured check in §1.5/P1: leg normal (−0.471,−0.882,0) → thin = (0.471,0.882,0), bisector then
  has +Z component +0.707 — verified by the probe's `notch bisector world` line.)
- The angle in (u,v) is `atan2(thin·v, thin·u)` where `thin = cos·L + sin·S` — i.e. **the frame
  rotation is added, not assumed**, which is the whole point of item 1.

**Refusals (by name, before any export).** `TryFacingAngleDeg` returns false with a reason when the
occupancy pattern matches NEITHER arm:
- not 3 full + 1 bare with the two perpendicular sides full (channel),
- not 2 adjacent full + 2 bare (angle),
- a non-finite occupancy,
- `longAxis` not unit-length within 1e-9,
- an unknown family string.
The reason names the measured occupancies and both expected patterns, so a machinist sees the shape
that was refused instead of an arbitrary orientation.

### 2.2 `Recognition/OpenSectionMeasurement.cs` — two new init-only fields
```
public double LongAxisU { get; init; } = double.NaN;   // frame rotation inside (u,v)
public double LongAxisV { get; init; } = double.NaN;
public ImmutableArray<double> SideOccupancy { get; init; } = default;  // [long+, long−, short+, short−]
```
Init-only ⇒ every existing construction site keeps its arity (the pattern this repo already uses
for `PartObservation.OpenSection` and `ContourSectionObservation.LoopMm`). Defaults are NaN/empty so
a caller that never looked at a frame cannot read a fabricated 0 as "frame at angle 0".

### 2.3 `Recognition/ContourSectionReader.cs` — carry the angle and the occupancy out
- `OpenFrame` gains `LongAxisU`, `LongAxisV` (terminates `:1333`).
- `TryMinAreaFrame` sets them from the already-computed `longAxisU/longAxisV`.
- `TryMeasureOpen` passes `frame.LongAxisU/LongAxisV` and the four occupancies into the two
  `OpenSectionMeasurement` constructions. **No classification changes** — the arms, the fractions and
  the Evidence strings stay byte-identical (the 8 existing open-profile tests must stay green).

### 2.4 `Export/PartExporter.cs` — a third `ParametricExportSectionResult` arm for open profiles
Order matters (the brief's "guard ORDER is a silent failure"):
1. `ParametricExportSection` tries `ParametricSectionReader.TryRead` (unchanged);
2. **NEW**, still inside the same `try`: try `ContourSectionReader.TryRead` + `TryClassifyOpen`;
3. on success → `SectionFromOpen(...)` → a `SectionObservation` whose `ProfileAngleDeg` came from
   `OpenProfileFacingRule` (with the axis-agreement screen and the same `AxisAgreementCos`);
4. on an unsupported/refused contour → **`Refused(...)` by name**, never `RayFallback()`;
5. only a shape the CONTOUR cannot cut at all (TryRead false) keeps `RayFallback()`.

I bump `ExportSectionTally` with a new counter `OpenProfile` so the wiring is observable in the
worker log as well as the tally (and so a mutation that unhooks the new arm is visible without a
test-only hook).

### 2.5 What I will NOT touch
`StockFrame.cs`, `StockOrientation.cs`, `SectionProfileAngle.cs`, `SolidMeasurement`, the ray path,
`DomainMapper`, the binding rules, `EndCutMirrorWarnings`, the grouping. The open part's
`AnalyzeEnds`/MITER path is already measured (brief §9) and is not consulted here.

---

## 3. Files I will touch

| file | change |
|---|---|
| `src/TPNA_V2.Domain/OpenProfileFacing.cs` | **new** — the pure rule (§2.1) |
| `src/TPNA_V2.Geometry/Recognition/OpenSectionMeasurement.cs` | 3 init-only fields (§2.2) |
| `src/TPNA_V2.Geometry/Recognition/ContourSectionReader.cs` | carry angle+occupancy (§2.3) |
| `src/TPNA_V2.Geometry/Export/PartExporter.cs` | the open arm + tally counter (§2.4) |
| `tests/TPNA_V2.Domain.Tests/OpenProfileFacingRuleTests.cs` | **new** — pure rule + refusals |
| `tests/TPNA_V2.Geometry.ImportTests/OpenProfileExportTests.cs` | **new** — the real-fixture proofs |

Nothing else. No csproj change (Domain.Tests already references Domain; ImportTests already has
`InternalsVisibleTo` from Geometry).

---

## 4. RED tests (written and observed failing BEFORE the production change)

### 4.1 Domain (pure, no CAD) — `OpenProfileFacingRuleTests`
1. `Channel_web_up_puts_the_mouth_down` — occupancy pattern of U P1 (`long+` full, `long−` bare,
   frame angle 0) ⇒ thin angle **+90°**, and a synthetic point at the web's outer face maps to +Z
   while the mouth maps to −Z (checked with the same cos/sin arithmetic `StockFrameBuilder` uses).
2. `Channel_is_pose_invariant` — the four measured channel patterns (P1..P4, with their *measured*
   frame angles 0/0/0/0 and their webSigns +/−/+/+) all produce a thin angle such that the web
   lands on +Z (four independent cases, each with its measured inputs).
3. `Channel_mirrored_occupancy_flips_the_angle_not_the_outcome` — the P2 pattern (mirror of P1) gives
   the negative of P1's angle, and still puts the web at +Z. (D2: never merge; here the point is
   only that the rule is a rotation, not a lookup.)
4. `Angle_leg_flat_and_corner_up` — the four measured angle patterns with their measured frame
   angles (0/90/−90/90) each produce a thin angle whose resulting bisector has a +Z component
   > 0.99, and the flat leg's outer normal lands at −Z.
5. `Angle_equal_legs_is_supported` — `Height == Width` is not a refusal (pins §1.6).
6. `An_occupancy_matching_neither_rule_is_REFUSED_by_name` — a 4-bare pattern, a 2-opposite-full
   pattern (a slot seen edge-on), a 3-full-without-a-bare-mouth pattern (the slotted-flange shape),
   and a 1-full pattern each return false with a reason naming the occupancy and both expected
   patterns. **This is the negative control the brief asks for in §8 item 5**, at rule level.
7. `A_non_finite_occupancy_or_bad_frame_is_refused` — NaN / non-unit long axis / unknown family.
8. `The_angle_uses_the_FRAME_rotation` — the SAME occupancy pattern at frame angle 0° and at 90°
   must give thin angles 90° apart. This is the test that a constant angle cannot pass (it is the
   unit-level twin of the real-fixture pin in §4.2 item 3).

### 4.2 Import (real CAD) — `OpenProfileExportTests`
1. `U_channel_exports_with_zero_ray_scans` — `LoadAndFrame` on U P1: `Failure is null`,
   **`SectionTally.RayScan == 0`**, `OpenProfile == 1`, wall clock < 10 s, and stderr carries no
   `scan progress`. (Brief §8.1; the assertion the current code fails.)
2. `L_angle_exports_with_zero_ray_scans` — same for L P1.
3. `The_exported_channel_has_the_mouth_DOWN_in_the_stock_frame` — export a real stock file, re-open
   it with `ShapeExchange.ReadStep`, take each solid, cut at mid-X, and assert from the **outline
   alone**: the web material is at the TOP (a full-thickness band at +Z, measured as 5.500 mm of
   material in the Z interval adjacent to +Z), and the mouth is open at the BOTTOM (no material at
   the −Z extreme except the two flange toes: measured occupancy of the −Z side ≤ 0.10). Concrete
   numbers, from the geometry, not from the exporter's own output.
4. `The_exported_angle_has_the_corner_UP_and_a_leg_flat` — same oracle: the two bare (inner) faces
   meet at the TOP of the section (+Z half), and one leg's outer face is horizontal (the section's
   Z extent equals the leg 110.000 and its −Z side carries a full 1.0 occupancy).
5. `The_exported_stock_reimports_with_the_expected_solid_count` — 3 placements ⇒ 3 solids on disk.
6. `Placed_parts_are_disjoint_at_0_mm3` — pairwise `Common` volume == 0 (tolerance 1e-6 mm³) for the
   exported stock's solids. (Brief §8.3.)
7. `A_closed_tube_export_is_NUMERICALLY_unchanged_and_still_never_scans` — SQ stock 1: 4 solids,
   per-solid X spans and volumes equal to the measured baseline set (§0/§5.1 note; the baseline is
   the *measured* value in the test, `not` a file hash — see §1.7), `RayScan == 0`.
8. `An_unsupported_occupancy_is_REFUSED_by_name_not_exported_arbitrarily` — the synthetic
   `Gap5Solids.Channel()` outline and a synthetic slot profile: `LoadAndFrame` must FAIL with a
   reason that names the occupancy, and must NOT produce a shape, and `RayScan` must not increase.

### 4.3 Wiring assertions (the mutation targets)
- `OpenProfile` tally counter (only the new arm increments it) — proves the call site is live.
- `RayScan == 0` on both real fixtures — proves the ray path is *not* reached.
- Evidence/precision: I will assert the exported orientation from the **re-imported outline**, never
  from `SectionObservation.ProfileAngleDeg`, so a hook that is present-but-dead cannot pass.

---

## 5. Mutations (each: apply → run the named test → see RED → restore → see GREEN)

| # | mutation | must be caught by |
|---|---|---|
| M1 | delete the `ContourSectionReader` call from the new export arm (make it `RayFallback()`) | U/L `RayScan == 0` (they will scan/hang and the tally moves) |
| M2 | keep the call but ignore its result (`section = null` → fall through) | `OpenProfile` tally + `RayScan == 0` |
| M3 | replace the carried frame angle with a constant `0.0` in the new export arm | real-fixture angle tests: L P2/P3/P4 export the leg at the wrong roll (the oracle at §4.2 item 4 fails for at least one of the four) and the Domain pose test `The_angle_uses_the_FRAME_rotation` |
| M4 | flip the channel facing (`webSign` → `−webSign`) | `The_exported_channel_has_the_mouth_DOWN…` (mouth would be up) |
| M5 | flip the angle facing (`flatSign` → `−flatSign`) | `The_exported_angle_has_the_corner_UP…` |
| M6 | remove the refusal path (empty occupancy ⇒ angle 0 ⇒ export anyway) | `An_unsupported_occupancy_is_REFUSED_by_name…` |
| M7 | put the new arm AFTER `ParametricExportSection`'s RayFallback decision (guard order) | M1's tests too — same observable, so this mutation is really "reachability"; I run the real fixtures through the full `WriteStock` to catch it |

M1/M2 are the WIRING mutations the brief demands; M4/M5 are the geometry ones; M3 is the "carried
out" mutation that a hard-coded value cannot survive.

---

## 6. Definition of done

1. `.hermes/plans/briefs/phase4-subplan.md` exists (this file) **before** any `src/`/`tests/` edit.
2. RED observed and its exact `Failed! - Failed: N, Passed: M` line recorded, for both suites.
3. All new tests green; the 8 existing open-profile tests and both existing `ExportSectionTests`
   (`RayScan == 0`) still green.
4. Real-fixture export of **both** the U and L jobs completes: `stocks` written, `RayScan == 0`,
   wall clock stated, solids equal to placements.
5. The exported U stock's outline measures the web UP / mouth DOWN; the L stock measures the corner
   UP with a horizontal leg — numbers in the report.
6. Re-import gives the expected solid count; pairwise `Common` volume 0 mm³.
7. SQ nest `plan.json` sha256 `f342c1a0…` unchanged; SQ export numerically identical with
   `RayScan == 0`; `ExportSectionTests` green.
8. Every mutation M1–M7 shown red, then restored green.
9. Not committed. Report with brief corrections, RED/GREEN lines, mutation outcomes, measured numbers,
   and anything UNVERIFIED.

---

## 7. Risks I have already measured against

| risk | mitigation / measurement |
|---|---|
| The 180° pose clusters in the fixtures (brief §9) | Orientation is computed per part from its OWN frame + occupancy; the four L parts already prove it (frame angles 0/90/−90/90). I do not touch grouping. |
| Bounding box creeping in as an oracle | Every orientation assertion is a **side occupancy or a Z-interval of material** from the re-imported outline. The only span numbers are X-station checks that already exist (`ExportStationCheck`). |
| Stale worker DLL | I rebuild `TPNA_V2.Recognition.Worker` (Release) before any measurement and pass no `--no-build` to `dotnet run` for the export. `out/p4-build-worker.log`. |
| Long output truncated by a pipe | Every long run redirects to `out/p4/*.log`; no `grep`/`tail` in the pipeline. |
| A hard-coded "angle = 0" passing the channel tests | M3 + the four different L frame angles (§1.3) + `The_angle_uses_the_FRAME_rotation`. |
| `StocksFrameBuilder` accepting a degenerate angle | It already rejects non-finite / degenerate directions; I feed it only a finite measured angle and let it throw as today. |
