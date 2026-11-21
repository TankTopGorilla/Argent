# Brief — Phase 3c: PLACE an open profile (Channel / Angle)

**Repo** `C:/Users/Berke/Desktop/TPNA_V2`, branch `feat/occtsharp`, HEAD `0912eff`.
**You own this phase end to end.** Write `.hermes/plans/briefs/phase3c-subplan.md` BEFORE you edit
`src/` or `tests/`, then execute it. Do not drift into Phase 4/5 (export, report) — placement only.

---

## 1. Goal in one paragraph

A measured `CHANNEL` or `ANGLE` must reach the nester as a **placed part**, not a review row. Today it
is measured correctly and refused, because `DomainMapper` returns `Definition = null`. Build that
definition. Two real fixtures exist and both must nest; a solid bar must still be refused; a closed
tube's output must not move by a single byte.

## 2. What is ALREADY DONE — do not rebuild any of it

| Piece | Where | State |
|---|---|---|
| Open-section recognition + measurement | `Geometry/Recognition/ContourSectionReader.cs`, `OpenSectionMeasurement.cs` | done `991302e` |
| `Observed` observation carrying `OpenSectionObservation` | `PartRecognizer.cs` (~`:763`) | done, 1.6 s / 1.4 s on fixtures |
| `SectionShape.Channel` / `.Angle`, `OpenProfileDimensions` (no wall, no inner width) | `Domain/Profile.cs` | done `27d13ad` |
| `SectionShapeRules.Accepts` already has the `Channel|Angle => OpenProfileDimensions` arm | `Profile.cs:175` | done |
| Per-bar usable-span fast-fail | `Domain/Jobs.cs` | done |
| **`OpenContourIdentity` + `OpenContourEquivalence`** | `Domain/OpenContourIdentity.cs` | **WRITTEN BUT ORPHANED — see §4** |
| Wire protocol + validator for open payloads | `Recognition.Isolation/Protocol/` | done `27d13ad` |
| 3D preview, cut schedule, kerf/common cuts | — | done, out of scope |

Closed-tube gate, must stay true: SQ `plan.json` sha256 **`f342c1a058d10e70…`**, 19 placements,
4 stocks, `commonCuts=5`, `remnantMm=4474`.

## 3. The exact blocker

`DomainMapper.cs` open arm returns `new RecognitionOutcome(observation, null, "open profile measured
as …")`. `Definition = null` ⇒ `RecognitionOutcome.IsReview` ⇒ never placed.

Building the definition needs `Domain/Parts.cs:91 TryGetVerifiedCrossSection`, which today is:

```csharp
if (Contour is null || !Profile.TryGetVerified(out MeasuredProfile verified)) return false;
identity = new CrossSectionIdentity(verified.Shape, verified.Dimensions, Contour);
```

`CrossSectionIdentity.Contour` is typed **`ContourIdentity`** — the CLOSED kind
(`OuterWidthsMm`/`InnerWidthsMm`). Its constructor is `internal` and **throws** unless outer and inner
are both non-empty and equal length (`ContourIdentity.cs:48-60`). An open profile has no bore, so a
`ContourIdentity` can never be constructed for one. That is the wall.

## 4. The fact that makes this bigger than it looks — read twice

**`OpenContourIdentity` is referenced by nothing.** Verify it yourself:

```bash
grep -rln "OpenContourIdentity" --include=*.cs src/ tests/
# -> src/TPNA_V2.Domain/OpenContourIdentity.cs
# -> tests/TPNA_V2.Domain.Tests/OpenContourIdentityTests.cs   (and nothing else)
```

Phase 1 built it correctly and never wired it. Worse, **the contour loop never crosses the isolation
boundary**:

```bash
grep -rn "MeasuredLoopMm\|OutlineMm\|LoopPoints\|ContourPoints" \
  --include=*.cs src/TPNA_V2.Recognition.Isolation/Protocol/ src/TPNA_V2.Recognition.Isolation/Mapping/
# -> (no matches)
```

`OpenSectionWireDto` (`Protocol/WireDtos.cs:~117`) carries `Family, HeightMm, WidthMm,
WebThicknessMm, FlangeThicknessMm, TaperDeg, ClearSpanMm, OuterWidths[], StationMm` — **scalars plus a
360-width array that is legitimately EMPTY for open sections** (§6). `OpenContourIdentity.TryCreate`
needs `ImmutableArray<ImmutableArray<(double X, double Y)>> loopsMm` — real points.

So placement requires **the loop to cross the wire**. Plan for that; it is the body of the work.

A previous controller note called this "one seam plus tests". It is not. Do not let a false premise
about size make you skip the sub-plan or the RED tests.

## 5. Required outcome, in order

1. **RED first.** A test that a real `CHANNEL` part produces a non-null `Definition` and gets placed.
   Show the failure line before you write production code.
2. **Cross the loop.** Choose the minimal sufficient basis and justify it in the sub-plan. Strongly
   preferred: send the **360 resampled outline** (the same basis `OpenContourIdentity` normalises to),
   because `OpenContourEquivalence.Compare` needs `OutlineMm` for a tolerance-based Chebyshev deviation
   — a `Value` string alone would give equality only, and this codebase groups by tolerance, not string
   equality. Whatever you choose, add a **round-trip test**: a loop that crosses the wire and is
   rebuilt must compare `Equivalent` to the in-process identity. If re-anchoring 360 samples is not
   idempotent, you will find out there rather than in a nest.
3. **Widen the identity holder.** `CrossSectionIdentity.Contour : ContourIdentity` must hold either
   kind. Keep it **fail-closed**: exactly one contour proof present, enforced in the constructor, with
   tests refusing *neither* and *both*. Do not make the closed variant's fields nullable to fit an open
   part — that is how a malformed closed payload starts passing.
4. **Dispatch, don't coerce.** `CrossSectionMatcher.SameSection` (`CrossSection.cs:53`) and the grouping
   loop (`CrossSection.cs:196-207`) must send a pair to the matching comparer
   (`ContourEquivalence.Compare` vs `OpenContourEquivalence.Compare`) rather than forcing one kind into
   the other. `Shape` is already compared first, so a channel can never group onto an angle or a tube —
   keep that and assert it.
5. **Build the definition** in `DomainMapper` from `OpenProfileDimensions` + the open contour, with
   `ProfileValidationStatus.Verified` (the runner requires it: `PrototypeRunner.cs:272`). No wall, no
   inner width, ever — `OpenProfileDimensions` deliberately has no such property; do not add one.
6. **Nest the fixtures.** Both real jobs must place parts, and `Stocks` must be non-zero.

## 6. Traps already measured — do not rediscover these

- **An open profile has NO support-width profile, and that is geometry, not a bug.** The profile casts
  rays from the outline's *area centroid*; for a channel the centroid sits in the mouth cavity and for
  an angle in the notch — **outside the steel**. Measured message:
  `a support ray from the centroid (-24.7028, 24.7028) in direction (1, 0) found no boundary`.
  **Both** real fixtures yield zero outer samples. `SupportWidths` is correct to refuse and must NOT be
  changed. The wire contract is therefore "outer **EMPTY** or exactly 360", with a PARTIAL array still
  a violation (`ResponseValidator.cs`). Consequence for you: **never use `OuterWidths` as the open
  identity** — that is exactly the bug Phase 1 existed to prevent (a channel and its bounding rectangle
  have identical width profiles, difference `0.000 mm`).
- **A guard's ORDER is a silent failure.** A previous phase lost a day to a mapper that checked its
  generic `Section is null` guard *before* the open arm, swallowing every open observation into "no
  section measurement". Your new arm must be reachable. Assert the *reason text* your arm produces, so
  the wrong branch cannot pass.
- **`SectionShape.Channel` and `.Angle` are separate members on purpose** — unlike shapes must never
  group onto shared stock. `SectionShapeRules.Accepts` refuses every mismatched pair; keep it.
- **Mirror is subtle here, and the naive rule is wrong.** Phase 1 measured that
  `rot180(C80x8) == mirror(C80x8)` and `rot90(L110x110x9) == mirror(L110x110x9)` — for both in-scope
  profiles a mirror is reachable by a **proper rotation**. `OpenContourEquivalence.Compare` therefore
  returns only `Equivalent`/`Different`, no `MirrorOnly`. **Verify this claim yourself before relying
  on it.** D2 ("mirror = a different part, no silent merges") is about **axial end-cut handedness**, not
  profile mirroring — they are different mirrors. If you conclude a profile-level mirror split is
  required, say so with the measurement and the test; do not force a split on intuition, and do not
  silently merge one either.
- **Widen every consumer of the discriminant.** A new member (or a newly-valid combination) turns every
  default arm into a silent wrong answer. Grep `ContourIdentity`, `Contour`, and `SectionShape` across
  the tree; replace default arms with explicit members plus a throw; then mutate each one back and
  confirm a test goes red — one mutation per catch-all. 21 non-Domain sites reference `ContourIdentity`.

## 7. Constraints — non-negotiable

- **`TPNA_V2.Domain` stays pure.** No OCCT/CAD types. Domain ← Recognition.Isolation ← Application;
  Geometry is child-side.
- **A bounding box is NEVER a nesting input.** This is the user's central, repeated rule. The measured
  station span may appear only as a test oracle.
- **`TestFiles/` is read-only.** Scratch output goes to `out/`.
- **No new NuGet packages**; `TPNA_V2.Desktop` has zero `PackageReference`.
- **Rebuild the recognition worker** if you touch Geometry — it carries its own `Geometry.dll`.
  Never build the whole solution while a worker is running (DLL locks), and never kill a worker.
- **Redirect test output to a file** (`> out/x.log 2>&1`). Never pipe a long run through `grep`/`tail`;
  that destroyed two multi-hour gate runs.
- **TDD honestly.** Report the exact `Failed!`/`Passed!` lines. Mutation-check any test that passes
  first try — **and mutation-check the WIRING, not just the pure function**. A previous phase shipped a
  hook whose removal left 299 tests green while the feature silently vanished.
- Do not `git add` `.hermes/plans/briefs/` as a directory (many unrelated untracked files). Stage
  explicit paths. **Do not commit** — the controller reviews and commits.
- Known pre-existing red, out of scope, do not "fix" or weaken:
  `IsolatedWorkerRealTests.ProseJunkStepIsHandledInsideTheChildProcessOnly`.

## 8. Your own test filters (nothing else)

```
dotnet test tests/TPNA_V2.Domain.Tests -c Release --filter "FullyQualifiedName~YOUR_TESTS"
dotnet test tests/TPNA_V2.Recognition.Isolation.Tests -c Release --filter "FullyQualifiedName~YOUR_TESTS"
```
Quick ones only. The controller owns the full gate and the real-CAD suites.

## 9. Report back

1. Your sub-plan path, and any place this brief was **wrong** (say so plainly — a previous child
   correctly overruled a controller who had read a CSV label instead of the geometry).
2. The RED line you observed, then the GREEN lines.
3. Every mutation you ran and which test caught it.
4. Real-fixture timings and placements for **both** U and L, plus the SQ closed-tube hash.
5. Anything you could not verify — mark it **UNVERIFIED**. Never claim a test ran if it did not.
