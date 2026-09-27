# TPNA_V2 Phase 1 Task 1 — Domain Model Design

Status: **correction pass applied; awaiting review.** Domain model + unit tests only. No CAD
import/export, geometric equivalence, distance calculation, nesting search, UI, MCP, or
persistence. OCCT, WPF, MCP SDK, and file-dialog types stay out of `TPNA_V2.Domain`.
Length and its tolerance stay undecided until the placement contract is specified.

## 1. Project tree

```text
TPNA_V2/
├── TPNA_V2.sln
├── src/TPNA_V2.Domain/                    net8.0, zero dependencies
│   ├── PartIdentity.cs        PartDefinitionId · PartInstanceId · JobId · PartEnd
│   ├── Profile.cs             ProfileDimensionTolerance (decimal) · SectionShape (+RoundPipe) ·
│   │                          ProfileDimensions (abstract) · TubeProfileDimensions · PipeProfileDimensions ·
│   │                          MeasuredProfile · ProfileCorrection · ProfileValidationStatus · ProfileData
│   ├── ContourIdentity.cs     verified contour-equivalence identity (geometry-adapter contract)
│   ├── CrossSection.cs        CrossSectionIdentity · CrossSectionMatcher ·
│   │                          CrossSectionGroup · GroupingReview · GroupingOutcome · CrossSectionGrouper
│   ├── StockOrientation.cs    StockSectionFrame · StockOrientationContract
│   ├── EndCuts.cs             EndCut · SquareEndCut · SimpleEndCut · CutFaceRegion ·
│   │                          ComplexEndCut · ReviewRequiredEndCut
│   ├── Parts.cs               ImportedPartDefinition (+Contour, TryGetVerifiedCrossSection) ·
│   │                          PartRequest · PartInstance
│   ├── Jobs.cs                JobSettings · Job
│   └── Nesting.cs             RigidTransform3D · CommonCutPair · Placement · StockResult · NestResult
└── tests/TPNA_V2.Domain.Tests/            xunit 2.9.3 — 51 tests
    ├── TestSupport.cs            real cutting lists (SQ 7/19, RECT 6/12) + verified contour tokens
    ├── ContourEquivalenceTests   6   (items 1 & 5)
    ├── StockOrientationTests     8   (items 2 & 3)
    ├── JobGroupingTests          6   (separate jobs, P6, shape rule)
    ├── JobSettingsAndToleranceTests 8 (item 4 boundaries, settings, clamp)
    ├── QuantityAndInstanceTests  4
    ├── EndCutTests              12   (6-case theory)
    └── StockAndPlacementTests    7
```

## 2. Correction-pass decisions

### 2.1 Cross-section equivalence is a verified concept, not a tolerance result (item 1)
`CrossSectionIdentity` = shape family + section dimensions + `ContourIdentity` — a **verified
contour-equivalence identity supplied by the future geometry adapter** (PRD §7 defers the
equivalence rules; `ContourIdentity` is the contract slot). Proof requirements for grouping:
same shape AND same contour identity AND every specified section dimension within 0.05 mm.
Two different contours in the same shape family with identical nominal dimensions are
different sections (`Different_contours_with_identical_dimensions_are_separate_sections`).
Unknown contour (`null`) is never silently grouped — it becomes an explicit review item.

### 2.2 As-measured dimensions vs canonical stock orientation (item 2)
`TubeProfileDimensions` stores the **as-measured axes verbatim** (no `Width >= Height`
normalization). Canonical stock orientation is a separate contract:
`StockOrientationContract.TryGetCanonicalFrame` implements PRD §4 — for rectangular stock the
wide face points up/down ("on a 40×60 profile, the 60 mm faces are upper and lower"), so the
canonical frame is wide-horizontal: 40×60 → horizontal 60 / vertical 40, regardless of
measurement-axis order. No 3D rotation is implemented. Sigma and round pipe have **no**
stated orientation rule — the contract returns `false` for them (not invented). Section
comparison is orientation-agnostic (sides compared as an unordered pair; Phase-0.1 B8d:
"60x40x3.2" vs "40x60x3.2" is label order only).

### 2.3 Section-specific dimension data (item 3)
`ProfileDimensions` is abstract: `TubeProfileDimensions(Width, Height, Wall)` for rectangular
and sigma families, `PipeProfileDimensions(OutsideDiameter, Wall)` for round pipe
(`SectionShape.RoundPipe`). `SectionShapeRules` enforces shape/dimension-kind agreement.
Round-pipe **CAD recognition is not implemented** — representation + section screening only.

### 2.4 Exact 0.05 mm tolerance semantics (item 4)
Dimension data is **decimal** and the comparison is exact: `|a − b| <= 0.05m` accepts exactly
0.05 mm and rejects anything beyond. The product rule is unchanged; binary float subtraction is
no longer the arbiter (IEEE doubles compute `3.2 − 3.15 = 0.050000000000000266`, which would
have wrongly rejected that boundary pair). Boundary tests cover width/height/wall and pipe
OD/wall. The tolerance is consumed ONLY by the specified section dimensions — never by
solid-to-solid clearance or cut-face planarity (PRD §7 defers those).

### 2.5 Explicit grouping outcome; import order never decides (item 5)
`CrossSectionGrouper.Group` returns `GroupingOutcome(Groups, Reviews)`:
- eligible definitions (verified profile + non-null contour) are linked by proven compatibility;
- each pairwise-proven component (a clique) becomes one `CrossSectionGroup`;
- a component that is NOT pairwise-proven (non-transitive chain a ≈ b ≈ c but a ≉ c) is
  **ambiguous**: all its members go to review (`AmbiguousToleranceChain`) instead of being
  split by import order;
- unverified profiles → review (`ProfileNotVerified`); unknown contour → review
  (`ContourEquivalenceUnknown`).
Output ordering is deterministic (definition-id order), so reordering inputs cannot change the
result (`Grouping_result_is_independent_of_input_order` tests all 6 permutations of a chain).

### 2.6 End cuts
Unchanged from task 1: no base-level angle; only `SimpleEndCut` answers `TryGetMiterAngleDeg`;
`ComplexEndCut` keeps per-region data (P6: 265.85 mm² @ 54.138° + 179.53 mm² @ 35.862°,
normal-vs-axis; CSV saw = 90 − normal, import/export edges only); `ReviewRequiredEndCut` is
never a valid miter.

## 3. Target framework decision (item 6) — documented, NOT migrated

**Decision: `TPNA_V2.Domain` and its tests stay on `net8.0` in this pass.** No migration
without the evidence below; that evidence is recorded here for the future decision:

| Evidence | Value |
|---|---|
| .NET 8 support end | **2026-11-10** (LTS, released 2023-11-14; no paid ESU for .NET) — ~6 weeks away |
| .NET 10 (LTS) support | until 2028-11-14 |
| Occt.NET 7.9.0 package TFMs | `net40`, `net6.0-windows7.0`, `net8.0-windows7.0` — **no net10 target** (verified in the local NuGet cache) |
| Installed runtimes | 6.0.35/6.0.36, 8.0.11, 9.0.17, 10.0.10 (+ WindowsDesktop packs) |

Migration criteria before changing the target: a `net10.0-windows` host must restore, load the
`net8.0-windows7.0` Occt.NET assembly (`NativeLoader` first — see the `occt-net-binding` skill)
and pass a STEP/IGES import + `MeasurePart` smoke test. Until that runs, `net10` is unverified
for the CAD dependency. Timing: decide before the Phase 3 end-to-end slice so support expiry
(2026-11-10) does not land mid-delivery. Domain itself is dependency-free and TFM-agnostic in
practice; the constraint is the CAD adapter's future home.

## 4. Undecided / deferred (explicit)

- **Part length and its tolerance** — undecided until the placement contract is specified (as
  instructed). Nesting needs length; the model deliberately does not invent it.
- **Contour-equivalence rules** — PRD §7 defers them; `ContourIdentity` is the verified
  contract slot. What the adapter hashes/verifies is a future geometry-layer decision.
- **Round-pipe 0.05 mm scope** — the fixed tolerance is applied to OD + wall as the specified
  section dimensions of the pipe family (items 3+4 reading). PRD §3 text names width/height/
  wall for tube profiles only — confirm or carve out.
- **Ambiguity granularity** — the whole non-clique component goes to review (safe, simple,
  order-independent). Reviewing only bridge members (maximal-clique refinement) is a possible
  product decision later.
- **Sigma / round-pipe stock orientation** — not specified by PRD §4; contract returns false.
- **Solid-to-solid clearance and cut-face planarity tolerances** — PRD §7, outside this model;
  never reuse `ProfileDimensionTolerance.Mm`.
- **Canonical group identity** — when a verified group's members differ within tolerance, the
  group's representative identity is taken in definition-id order (deterministic).

## 5. Test summary

`dotnet test TPNA_V2.sln -c Release` → **51 passed / 0 failed** (2026-09-27). Covers the six
correction items plus the original task-1 requirements (7 defs/19 instances, 6 defs/12
instances; separate 40x40x4 and 60x40x3.2 jobs; rect vs sigma vs 50x50x3 separation; P6
COMPLEX_CUT in its rectangular job; REVIEW_REQUIRED ≠ valid miter; independent job settings;
right-clamp constraints; invalid quantities/settings; 0.05 mm boundaries).
