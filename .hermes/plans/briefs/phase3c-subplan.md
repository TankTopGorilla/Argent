# Phase 3c sub-plan — PLACE an open profile (Channel / Angle)

Author: subagent (3c). Brief: `.hermes/plans/briefs/phase3c.md`.
Repo `C:/Users/Berke/Desktop/TPNA_V2`, branch `feat/occtsharp`, HEAD `7cf2c2f` (brief cites `0912eff`;
the only commit on top is the brief itself, `7cf2c2f docs(brief): Phase 3c …` — no product code differs).

All numbers below are **mine**, measured this session, not copied from the brief. Probe sources and
raw output: `scratch/p3c-probe/`, `out/p3c/probe{1..5}.txt`.

---

## 0. Baselines I measured before touching anything

| gate | measured | log |
|---|---|---|
| SQ closed-tube nest | exit 0, `stocks=4`, `commonCuts=5`, `remnantMm=4474`, **`plan.json` sha256 `f342c1a058d10e70f2bf1e8fc3d1a4eeb5a19da8774dc3b1d181227813ed7c81`** | `out/p3c/sq-base.log` |
| U channel job | exit 1, `stocks=0 review=4` — all four definitions refused at the binding gate | `out/p3c/u-base.log` |
| L angle job | (run in §7) | `out/p3c/l-base.log` |

The U log's failure text is exactly the brief's §3 blocker:
`open profile measured as CHANNEL 80.000 x 45.000 mm … the nesting kernel groups only closed tubes today`.

---

## 1. What I measured that the brief does not say — and one thing it says wrongly

### 1.1 CONFIRMED: `OpenContourIdentity` is orphaned; the loop never crosses the wire
```
grep -rln "OpenContourIdentity" --include=*.cs src/ tests/
-> src/TPNA_V2.Domain/OpenContourIdentity.cs
-> tests/TPNA_V2.Domain.Tests/OpenContourIdentityTests.cs
grep -rn "MeasuredLoopMm|OutlineMm|LoopPoints|ContourPoints" …/Isolation/Protocol/ …/Isolation/Mapping/
-> no matches
```
Both §4 claims hold exactly.

### 1.2 **THE BRIEF IS WRONG: `Definition = null` is NOT the only blocker.** There are THREE, and the
other two are downstream of it. `DomainMapper` returning a definition is necessary, not sufficient.

Measured (`out/p3c/probe4.txt`), feeding the open definition through the real `BindingDecision`:

```
open profile as the runner would build it: PlacementReady=False summary='WallPlausible, EndsClassified'
  FAIL WallPlausible: wall or section dimension is missing or non-positive
  FAIL EndsClassified: both ends require review
```

Two independent causes, both in `src/` and both required for item 6 of the brief ("both real jobs must
place parts"):

**(a) `PrototypeRunner.FactsOf` (`:256-266`) supplies `min`/`wall` only for `TubeProfileDimensions` and
`PipeProfileDimensions`.** `OpenProfileDimensions` matches neither `case`, so `min` and `wall` stay
`null` and `BindingRule.WallPlausible` fails. `OpenProfileDimensions` deliberately has **no**
`WallThicknessMm` (correct — an open section has no wall) and the brief forbids adding one. So the rule
as written cannot pass an open profile, by construction.

**(b) The open arm in `PartRecognizer` (`:800-815`) constructs its `PartObservation` with
`EndA: null, EndB: null`.** Measured cause: `SolidMeasurement.AnalyzeEnds` needs a measured 360-sample
support contour (`ToSupportRadii`), and an open profile has none — the centroid sits in the mouth cavity
and the ray escapes. So `MapEnd(null, …)` returns `ReviewRequiredEndCut` for both ends,
`FactsOf` reports `Left/RightEndClassified = false`, and `BindingRule.EndsClassified` fails.

Measured end evidence for all four U parts and all four L parts (`out/p3c/probe3.txt`):
`A=MITER ang=… pk=UNMEASURED note='no measured 360-sample section contour was supplied'`.
**An open profile's ends are NOT unmeasured in the "unknown" sense — the KIND is measured correctly
(MITER, with the true normal angle); only the 360 axial PROFILE is absent, and absent for a reason that
is geometry, not a defect.** `MITER` maps to `SimpleEndCut`, which the binding rule accepts. So the fix
is to carry the ends the recogniser already knows about, not to invent a wall.

`EndProfile` for those ends correctly stays `EndProfile.Constant` (the mapper's conservative fallback):
the brief's rule "never a bounding box as an end profile" is respected, and a constant profile is the
maximum-material assumption, which can only over-reserve.

**Consequence for sizing.** The brief's §5 makes "build the definition" the work. The real work is
definition **+ the two facts the binding gate needs** + the wire. I will do all of it; item 6 cannot be
met otherwise.

### 1.3 **The pose split is REAL geometry, not a phase-window artefact — and it is a decision the brief must accept**

The four parts of each real fixture do **not** all compare `Equivalent` (measured, `out/p3c/probe2.txt`,
`probe5.txt`):

| fixture | pairwise Equivalent | the non-equivalent pairs, best fit |
|---|---|---|
| U channel 80x8 (4 parts) | **3 / 6** (P1≡P3≡P4; P2 alone) | `rot180` best = 0.246 mm → **0.186 mm** with fractional phase |
| L angle 110x110x9 (4 parts) | **2 / 6** (P1≡P3; P2≡P4) | `rot180` best = 0.388 mm → **0.252 mm** with fractional phase |

I checked the two obvious escapes before accepting this:

1. **Not a ±2-sample window artefact.** An exhaustive 360-shift search *and* a fractional-phase refine
   (probe5) leave the best rot180 fit at **0.186 mm (U)** / **0.252 mm (L)** — above the 0.1 mm rule.
   So the split survives the strongest alignment the rule could ever do.
2. **Not a mirror.** For U, `mirrorX` fits 42.9 mm and `mirrorY` 71.1 mm — far worse than rot180's
   0.246 mm. For L, every reflection is 100+ mm. The second cluster is a **180° rotation** of the first,
   which is exactly the brief §6 case: `rot180(C80x8) == mirror(C80x8)` and `rot90(L…) == mirror(L…)`.
   `OpenContourEquivalence` deliberately does not quotient rotation out, so a rotated part is
   `Different` — a visible split, never a silent merge. **This is the designed behaviour and I keep it.**

So the fixture nests **two groups per job** (U: 3+1; L: 2+2), which is still non-zero stocks and still
every part placed. I will assert the grouping shape explicitly rather than pretend all four merge.
The 0.186/0.252 mm residual says the two clusters differ by more than the rule's tolerance — that is a
**real measured difference between two CAD poses of the same nominal part**, i.e. what D2 exists to
surface. It is not my job to widen the tolerance to hide it.

### 1.4 Measured facts that shape the wire decision

- Real loop sizes: **260 points (U)**, **195 points (L)** — ~520 / 390 doubles raw.
- `OpenContourIdentity.TryCreate` accepts **both** real loops, unmodified.
- **Raw loop across JSON → rebuilt identity: byte-identical `Value`, `Equivalent`** (probe1). So the
  raw loop *is* a lossless wire basis for the identity.
- **The 360-outline is NOT idempotent under re-normalisation** (probe1): re-feeding `OutlineMm` through
  `TryCreate` gives `Different`, max point deviation **0.146684 mm (U) / 0.209127 mm (L)**. The anchor
  and the equal-arc resample interact: resampling a resampled outline moves points by up to 0.21 mm,
  well over the 0.1 mm rule. This is the exact trap the brief §5.2 warned about, now measured.

---

## 2. Wire decision (brief §5.2) — and why it overrules the brief's preferred basis

The brief "strongly prefers" sending the **360 resampled outline**. Measurement rules that out as the
sole basis: re-normalising an outline is not idempotent (0.147–0.209 mm drift), so a parent that
received only `OutlineMm` and rebuilt an identity would produce an identity that is **`Different` from
the child's own** — the two ends of the same part would fail to group. That is a worse bug than the one
being fixed.

**Decision: send the RAW measured loop (flat `double[]`, `[x0,y0,x1,y1,…]`), and rebuild the identity
parent-side with the existing `OpenContourIdentity.TryCreate`.**

Justification, measured not assumed:
1. It is **lossless**: raw loop → JSON → rebuild reproduces the child's `Value` byte-for-byte and compares
   `Equivalent` (probe1). The 360 outline is a *derived* basis, and re-deriving it drifts.
2. It keeps the trust boundary **exactly as it is for closed tubes**: the wire carries measured
   evidence (points), never an identity; the parent mints identity by calling the domain's one
   authorised factory. No canonical-form prefix can appear, so `IdentityOnWire` stays meaningful.
3. `OpenContourEquivalence.Compare` only ever reads `OutlineMm`, which `TryCreate` derives — so sending
   the raw loop gives the parent the *same* comparison basis the child would have computed, with no
   second normalisation.
4. The domain type is unchanged. I am not inventing a wire-only comparison.
5. Cost: 520 doubles ≈ 9.9 KB JSON per channel part; 390 ≈ 7.2 KB per angle. Under `MaxResponseBytes`
   (2 MB) for a realistic batch (~200 parts ≈ 2 MB — I will note the ceiling; the four-part fixtures are
   ~35 KB total).

I will add the **round-trip test the brief demands** (§5.2) against this basis: loop → wire → rebuild
must be `Equivalent` to the in-process identity, and the test will also pin the *negative* — that
re-normalising the 360 outline drifts, so no future refactor "simplifies" the wire to the outline.

---

## 3. Files I will touch

### Domain (stays pure — no CAD/OCCT type may appear)
| file | change |
|---|---|
| `src/TPNA_V2.Domain/CrossSection.cs` | `CrossSectionIdentity.Contour` : `ContourIdentity` → a **closed sum** with exactly one proof present. Constructor enforces "exactly one of closed/open" and that the proof kind agrees with `SectionShapeRules.IsOpen(shape)`. `CrossSectionMatcher.AreCompatible` and the grouping loop **dispatch** to `ContourEquivalence.Compare` vs `OpenContourEquivalence.Compare` instead of coercing. `DimensionsWithinTolerance` gains an `OpenProfileDimensions` arm. |
| `src/TPNA_V2.Domain/Parts.cs` | `Contour : ContourIdentity?` → the same sum; `TryGetVerifiedCrossSection` accepts either proof. Keep `WithProfile` arity behaviour. |
| `src/TPNA_V2.Domain/ContourProof.cs` (**new**) | the sum type: `abstract record ContourProof` + `ClosedContourProof(ContourIdentity)` / `OpenContourProof(OpenContourIdentity)`, with a fail-closed factory pair and `Kind`. This is where "neither"/"both" is impossible to express. |

I will **not** make `ContourIdentity`'s fields nullable (brief §5.3) and will **not** add a wall to
`OpenProfileDimensions`.

### Recognition.Isolation (parent/adapter half)
| file | change |
|---|---|
| `Protocol/WireDtos.cs` | `OpenSectionWireDto` gains `double[]? LoopMm` (flat x,y pairs, in the section frame). Additive, `init`-less ctor param list preserved so no other ctor site breaks — I will append it as a positional param with a default, and keep JSON tolerant. |
| `Protocol/RecognitionProtocol.cs` | **Bump** `ProtocolVersion` to `tpna-recognition-v2`: the DTO shape changed, and the version exists to reject a stale worker. Also add the open-loop size limit constant if needed. |
| `Protocol/ResponseValidator.cs` | Validate the new loop: `null`/empty refused **for an open section that must be placeable**, even count, finite, ≥3 points. A CHANNEL/ANGLE payload without a loop is a violation (mirrors "a channel must carry a web"). |
| `Mapping/PartRecords.cs` | `OpenSectionObservation` gains `ImmutableArray<(double X,double Y)> LoopMm`; `ContourEvidenceRecord.Identity` becomes the sum (or gains a second member) so open evidence can be carried. |
| `Mapping/WireToObservation.cs` | map `LoopMm` through. |
| `Recognition/ContourEvidence.cs` | for an open observation, mint an `OpenContourIdentity` via `TryCreate` from the loop; reason text names the outline basis. **The closed path must not change at all** — this is the gate's lifeline. |
| `Mapping/DomainMapper.cs` | build the open definition: `SectionShape.Channel/Angle` + `OpenProfileDimensions` + `Verified` + the open contour proof + the measured ends. Keep the arm **before** the `Section is null` guard and assert its reason text. |

### Geometry (child-side — worker rebuild REQUIRED)
| file | change |
|---|---|
| `src/TPNA_V2.Geometry/PartRecognizer.cs` | carry the measured loop on `OpenSectionObservation`; carry **`EndA`/`EndB`** (the `MITER`/`SQUARE` ends `AnalyzeEnds` already returns with `sectionOuterWidths: null`); stop emitting the stale "domain cannot hold an open section" text. |
| `src/TPNA_V2.Geometry/Recognition/ContourSectionReader.cs` | only the stale refusal wording, if a test pins it — otherwise untouched. |
| `src/TPNA_V2.Recognition.Worker/Program.cs` | pass the new fields to the wire. |

### Application
| file | change |
|---|---|
| `src/TPNA_V2.Application/PrototypeRunner.cs` | `FactsOf`: add an `OpenProfileDimensions` arm that supplies a **physically meaningful** min extent and a "thinnest member" wall, **without inventing a wall on the domain type**; `CrossSectionLabel`: add the open arm with explicit members and **no `_ => "?"` catch-all**. |

The `FactsOf` change needs a decision recorded: `BindingRule.WallPlausible` asks "is the wall thinner
than half the smallest section extent". For an open profile the analogous, measured question is "is the
thinnest measured member thinner than half the smallest extent" — using `min(FlangeThicknessMm, web)`
and `min(HeightMm, WidthMm)`. I will express that as an explicit `BindingFacts` arm and a test, and
label it in the code as *not* a wall.

### Tests
| file | change |
|---|---|
| `tests/TPNA_V2.Domain.Tests/CrossSectionProofTests.cs` (**new**) | neither proof refused; both refused; shape/proof mismatch refused; channel vs angle vs tube never group; open arm dispatch reaches `OpenContourEquivalence`; **mutation target for the dispatch**. |
| `tests/TPNA_V2.Domain.Tests/OpenContourIdentityTests.cs` | add the re-normalisation-drift pin (0.147/0.209 mm) so the wire basis cannot silently "simplify". |
| `tests/TPNA_V2.Recognition.Isolation.Tests/OpenSectionProtocolTests.cs` | loop on the wire: round-trip, `Equivalent` rebuild, missing/odd/non-finite loop refused; reason-text assertion for the mapper arm. |
| `tests/TPNA_V2.Recognition.Isolation.Tests/DomainProfileMappingTests.cs` | open observation → non-null definition, `Channel`, `OpenProfileDimensions`, `Verified`, open proof present, **closed proof null**. |

I will **not** touch `TestFiles/`, will not weaken the known-red
`IsolatedWorkerRealTests.ProseJunkStepIsHandledInsideTheChildProcessOnly`, and will not add a NuGet package.

---

## 4. RED test list — the order I will run them

Each named test is written **first**, run alone, and its failure line captured before the production
code exists.

1. `DomainMapper.An_open_channel_observation_produces_a_PLACED_definition` — non-null `Definition`,
   `SectionShape.Channel`, `OpenProfileDimensions`, `Verified`, `IsReview == false`.
   *Cannot compile today (`CrossSectionIdentity` holds a closed `ContourIdentity`), so the first RED is a
   build failure; I will land the minimal sum type first and then re-observe a genuine assertion RED.*
2. `DomainMapper.The_open_arm_is_REACHED_before_the_generic_null_section_guard` — asserts the reason text
   the open arm produces, so the wrong branch cannot pass (brief §6 trap).
3. `CrossSectionProof.neither_proof_is_refused` / `both_proofs_are_refused` /
   `a_channel_shape_with_a_CLOSED_proof_is_refused` — fail-closed constructor.
4. `CrossSectionGrouper.a_channel_never_groups_with_an_angle_or_a_tube` — three families, one job, three
   groups (or explicit reviews), never a merge.
5. `CrossSectionGrouper.an_open_pair_groups_through_OpenContourEquivalence` — **including the pose pair
   measured at 0.186 mm, asserted `Different`**, which is the wiring proof the brief demands.
6. `WireObservations.an_open_loop_round_trips_to_an_EQUIVALENT_identity` — the brief §5.2 round-trip.
7. `ResponseValidator.an_open_channel_without_a_loop_is_a_violation` + odd/non-finite variants.
8. `PrototypeRunner.FactsOf.supplies_the_open_min_and_thinnest_member` (via the CLI suite or a
   `InternalsVisibleTo` seam) — the FactsOf arm, tested directly so a removal cannot leave it green.
9. `EndToEnd.the_channel_fixture_places_parts_on_stock` (CLI-level) — the real deliverable.

## 5. Mutation list — one per catch-all, plus the WIRING

The brief's §6 warning ("a hook whose removal left 299 tests green") means I must mutate the **call
sites**, not just the pure functions.

| # | mutation | must go RED |
|---|---|---|
| M1 | `CrossSectionMatcher.AreCompatible`: replace the dispatch with `ContourEquivalence.Compare` called on a coerced closed proof (the old behaviour) | #5 |
| M2 | grouping loop `:202`: hard-code `ContourEquivalence.Compare` | #5 |
| M3 | `TryGetVerifiedCrossSection`: return `false` for the open proof | #1, #9 |
| M4 | `DomainMapper`: move the open arm **after** the `Section is null` guard | #2 |
| M5 | `DomainMapper`: return `Definition = null` again (the exact pre-phase state) | #1, #9 |
| M6 | `ContourEvidence`: skip minting the open identity | #6, #5 |
| M7 | `WireToObservation`: drop `LoopMm` | #6, #9 |
| M8 | `ResponseValidator`: stop refusing a loop-less open payload | #7 |
| M9 | `PrototypeRunner.FactsOf`: delete the `OpenProfileDimensions` arm | #8, #9 |
| M10 | `PrototypeRunner.CrossSectionLabel`: restore `_ => "?"` | any label assertion |
| M11 | `PartRecognizer`: drop `EndA`/`EndB` from the open observation | #9 (EndsClassified) |
| M12 | `OpenContourProof` constructor: allow both proofs | #3 |

Each mutation: apply → run the narrow filter → capture the `Failed!` line → restore → confirm green.

## 6. Definition of done

1. Both real fixtures nest with **non-zero `stocks`** and every instance placed or honestly blocked:
   U `stocks ≥ 1`, L `stocks ≥ 1`, `unplaced=0`, `blocked=0`.
2. A solid bar is **still refused** — `SolidBarVerdictTests` unchanged and green.
3. One job keeps `Channel` ≠ `Angle` ≠ `RectangularTube` (`SECTION grouping`), asserted.
4. SQ `plan.json` **byte-identical**, sha256 `f342c1a058d10e70…`, 19 placements, 4 stocks,
   `commonCuts=5`, `remnantMm=4474`.
5. Domain purity holds: `TPNA_V2.Domain` compiles with no OCCT reference (already true; I will re-check
   `git diff --name-only` shows no CAD type in Domain).
6. Every RED line in §4 captured; every mutation in §5 shown red then restored to green.
7. Worker **rebuilt** after Geometry changes, then fixtures re-measured (never measure stale behaviour).

## 7. Risks I will report on rather than paper over

- **The two-group split per fixture** (§1.3) is a real consequence of the existing rule. If the
  controller intends one group per fixture, the tolerance or the rotation policy must change — that is a
  product decision, not a bug I will hide by widening 0.1 mm.
- `MaxResponseBytes` headroom for very large open batches is **UNVERIFIED** beyond ~200 parts.
- Whether `PrototypeRunner` is reachable from a unit-test seam for `FactsOf` needs checking; if
  `FactsOf` is `private static` I will extract it to an `internal` seam (as `AddMirrorWarnings` was),
  which is itself the M9 target.

---

## 8. RESULTS — what actually happened (appended after execution)

### 8.1 Brief corrections, measured

1. **`Definition = null` was NOT the only blocker — there were three.** The brief's §3/§5 make
   "build the definition" the work. Measured, two more were required and both are in `src/`:
   - `PrototypeRunner.FactsOf` had no `OpenProfileDimensions` arm, so `SectionMinMm`/`WallMm` stayed
     null and `BindingRule.WallPlausible` failed **every** open profile regardless of measurement
     (`out/p3c/probe4.txt`: `PlacementReady=False summary='WallPlausible, EndsClassified'`).
   - The open arm in `PartRecognizer` constructed its observation with `EndA: null, EndB: null`, so
     both ends mapped to `ReviewRequiredEndCut` and `BindingRule.EndsClassified` also failed. Measured,
     the ends are genuinely measurable (MITER at both ends, true normal angles) — only the 360 axial
     PROFILE is absent, because it is solved against a section support contour an open profile cannot
     produce.
   Building the definition alone would have left both fixtures at `review=4`, i.e. the brief's §5.6
   would have been unreachable.

2. **The brief's "strongly preferred" 360-outline wire basis is WRONG, and I did not use it.** Measured
   (`out/p3c/probe1.txt`): re-feeding an identity's own `OutlineMm` through `TryCreate` drifts by
   **0.146684 mm (C80x8)** and **0.209127 mm (L110x110x9)** — past the 0.1 mm rule — and yields a
   `Different` relation. A parent rebuilding from a 360 basis would mint an identity that disagrees
   with the child's own. I send the **RAW measured loop** instead: round-trips bit-exact, rebuilds an
   `Equivalent` identity (pinned by
   `A_loop_that_crosses_the_wire_rebuilds_an_EQUIVALENT_identity` and by the negative pin
   `The_360_outline_basis_is_NOT_idempotent_which_is_why_the_wire_carries_the_raw_loop`).

3. **Mirror claim verified, with a correction to its consequence.** The brief's §6 says
   `rot180(C80x8) == mirror(C80x8)`. Measured on the two pose clusters: `rot180` fits to
   **0.246 mm (U)** / **0.388 mm (L)**, while every reflection fits to **42.9–158.9 mm**. So the
   clusters are related by a *proper* 180° rotation, not a reflection — the brief's mechanism is right.
   But the consequence it implies ("no `MirrorOnly` needed") is not the whole story: the 0.186 mm /
   0.252 mm residual *after* fractional-phase refinement is above the 0.1 mm rule, so the four parts
   of each real fixture form **two groups, not one**. That is `Different` by the designed rule — a
   visible split, never a silent merge — and I kept it rather than widening the tolerance.

### 8.2 A real defect my own rule introduced, caught by the L fixture

My first `OpenProfileDimensions` dimension arm required **both** sides to carry a web. An angle has no
web, so **an angle failed to match itself**: four identical L parts made four singleton groups and
`Job.Create` then threw `Definition 'P1-L …' does not share the job's cross-section identity` (exit 2).
Fixed to compare web PRESENCE (`null == null`) and pin-tested by
`An_angle_matches_itself_even_though_it_has_no_web`.

### 8.3 Final measured state

| gate | result | evidence |
|---|---|---|
| U channel nest | exit 0, **stocks 3**, 11 placements, unplaced 0, blocked 0, review 0, **909 ms** | `out/p3c/final-U_profile_-_80x8/plan.json` |
| L angle nest | exit 0, **stocks 3**, 11 placements, unplaced 0, blocked 0, review 0, **851 ms** | `out/p3c/final-L_Profile/plan.json` |
| SECTION grouping | channel + angle + rectangular tube in **one** CSV → **3 separate jobs**, all placed | `out/p3c/mixed.log`, `out/p3c/mixed-out/report.md` |
| Solid bar | still refused (`NoBore`, `SolidBarVerdictTests` 6/6) | `out/p3c/geo-open-tests.log` |
| I profile (out of scope) | still refused, 2-mouth screen | `out/p3c/i-out/report.md` |
| **SQ closed tube** | **byte-identical**, sha256 `f342c1a0…`, 4 stocks, **19** placements, commonCuts **5**, remnantMm **4474** | `out/p3c/sq-final/plan.json`, `cmp` clean |
| Domain purity | no CAD reference, no `ProjectReference` in the csproj | grep clean |

Test totals: Domain **226**, Recognition.Isolation **90**, Cli **121**, Geometry.Import **106**,
Desktop **78** — all green. Geometry.Integration **114 passed / 1 failed**, the single failure being the
known out-of-scope pre-existing red `ProseJunkStepIsHandledInsideTheChildProcessOnly`
(`WorkerCrashed` expected, `LoadFailed` actual) — untouched and unweakened.

### 8.4 Mutations, and what caught each

| # | mutation | result |
|---|---|---|
| M1 | `AreCompatible` coerces both proofs to the closed comparer | RED: `An_open_pair_is_compared_by_OpenContourEquivalence`, `An_angle_matches_itself…` |
| M2 | grouping loop hard-codes the closed comparer | RED: `The_GROUPING_LOOP_groups_open_channels_and_never_merges_an_angle` (**needed a new test — my pair tests did not cover the loop**) |
| M3 | `TryGetVerifiedCrossSection` refuses the open proof | RED: grouping-loop test |
| M4 | open arm moved AFTER the `Section is null` guard | RED: 4 tests incl. `The_open_arm_is_REACHED_…` |
| M5 | open arm returns `Definition = null` (the exact pre-phase state) | RED: 4 tests |
| M6 | `ContourEvidence` skips minting the open identity | RED: 2 tests |
| M7 | `WireToObservation` drops `LoopMm` | RED: 3 tests incl. the wire round-trip |
| M8 | validator stops refusing a loop-less open payload | RED: all 5 loop negatives |
| M9 | `FactsOf` open arm deleted | RED: `FactsOf_supplies_…`, `…is_PLACEMENT_READY` |
| M10 | `CrossSectionLabel` restored to `_ => "?"` | RED: label test |
| M11 | `PartRecognizer` drops `EndA`/`EndB` | RED end-to-end: U fixture falls to `stocks=0 review=4` |
| M12 | `ContourProof.TryCreate` allows a shape/proof mismatch | RED: 4 tests |

Every mutation restored and the suite re-run green; the SQ hash was re-verified **after** all restores.
