# TPNA_V2 — Phase 1 CAD↔Domain Integration (Task 2)

Status: **implemented, integration tests on the approved real fixtures; stopped for review.**
Scope per task: narrow application/infrastructure boundary from real STEP/IGES fixtures
through the proven CAD pipeline into the Phase 1 domain types. Nesting search, clearance
solver, shared cuts, UI, MCP, persistence, GPU/worker work and production export are out
of scope. Target frameworks unchanged in this task.

---

## 1. Fixture discovery (recursive `TestFiles` inventory)

Recursive inventory of `TestFiles` (60 files, 8 directories, no hidden entries):

| Category | Count | Format | Profile type | Manifest coverage |
|---|---|---|---|---|
| `40x40x4SquareTubeWorkbenchChasisParts/naming/STEP/P1..P7` | 7 | STEP | square tube 40×40×4 | **covered** (approved, byte-exact) |
| `40x40x4SquareTubeWorkbenchChasisParts/naming/IGES/P1..P7` | 7 | IGES | square tube 40×40×4 | **covered** (approved, byte-exact) |
| `60x40x3.2RectangularTubeStairChasisParts/naming/STEP/P1..P6` | 6 | STEP | rectangular tube 60×40×3.2 | **covered** (approved, byte-exact) |
| `60x40x3.2RectangularTubeStairChasisParts/naming/IGES/P1..P6` | 6 | IGES | rectangular tube 60×40×3.2 | **covered** (approved, byte-exact) |
| `PartTable 40x40x4.csv`, `PartTable 60x40x3.2 .csv` | 2 | CSV | cutting lists (SQ 7/19, RECT 6/12) | **covered** (approved) |
| `*.SLDPRT` (incl. `(7)[x]` copies, `Copy of Part4^Assem2_*`) | 29 | SolidWorks native | authoring sources | **not covered** — not fixtures, import out of scope, ignored by `.gitignore` |
| `*.SLDASM` (`Assembly.SLDASM`, `chasis40x40x4.SLDASM`, `StairChasis2.SLDASM`) | 3 | SolidWorks native | assemblies | **not covered** — same |

**No round-pipe and no sigma STEP/IGES file exists anywhere in `TestFiles`** (confirmed
recursively before declaring anything missing). Consequences for this task:

- **Round pipe**: no TestFiles fixture → no real-file pipe test is possible (verified or
  exploratory). The domain's `PipeProfileDimensions`/`RoundPipe` mapping exists and is
  unit-tested at domain level; the adapter maps a measured ROUND section to it, but that
  path carries no real-file claim in this task.
- **Sigma**: real-file testing explicitly deferred by the task; domain distinction kept
  (`SectionShape.SigmaProfile`), CAD–domain integration is not blocked on it.
- **Candidate for a separate approval decision** (NOT copied, NOT committed, NOT added to
  the manifest): the v1 test-model library referenced by `spike/fixtures/PROVENANCE.md` —
  `C:\Users\Berke\Desktop\TubeProfileNestApp\TestTubesAndProfiles\` — contains the
  Phase-0.1 §5 comparison models, including round-pipe STEP (`Pipe 26.9 X 3.2 - L = 800
  [- Miter Cut]`) and pipe/sigma models. Provenance is documented there, but
  "owner confirmation pending" and files are outside `TPNA_V2\TestFiles`. If approved
  later (with expected profile dimensions), they would enable real-file pipe verification.

Nothing was copied into the repository and nothing was committed as part of this task.

---

## 2. Adapter contracts (the narrow boundary)

New projects (architecture §2: *"use one working vertical slice first, then enforce real
dependency boundaries"* — so one slice project, not two empty assemblies):

- `src/TPNA_V2.Geometry` (net8.0-windows7.0, x64, Occt.NET 7.9.0 + Domain)
- `tests/TPNA_V2.Geometry.IntegrationTests` (same TFM)

### 2.1 Pipeline

```
PartRecognizer.RecognizeBatch([(PartDefinitionId, name, path), ...])
  └─ Observe(path)                        [one gate: Occt work is serialized]
     ├─ CadImporter.TryImport             STEP/IGES → exactly one valid solid
     │    └─ RecoverSolid (sewing ladder 1e-6→1e-3)   [ported, validated 26/26]
     ├─ SolidMeasurement.DetectAxis       area-weighted face-normal cross products
     ├─ ScanSection @ 50% / 40% stations (mid / check)  360-ray support widths w(θ)=r(θ)+r(θ+180°)
     │    └─ prismatic check (two stations must agree)
     ├─ ClassifySection                   SQUARE / RECT / ROUND + dims + walls
     ├─ AnalyzeEnds / ClassifyEnd         end regions only (outer 25% of span each)
     └─ PartObservation (+ raw evidence)
  └─ ContourEvidence.Assign               per-part evidence → ContourIdentity or null
                                           (no cross-part decision here — see §2.4)
  └─ DomainMapper.ToOutcome               → ImportedPartDefinition / review reason
  ... later, at grouping time:
  CrossSectionGrouper + ContourEquivalence   pairwise proof over the FULL set (batch-independent)
```

Ported from the validated Phase-0.1 spike, suitable-for-product parts only (no benchmark
harness, no logging, no console): `RecoverSolid` + `FreeEdgeCount` (occurrence-based
closure), `DetectAxis`, the ray-scan `MeasureSection` core, `AnalyzeEnds`/`ClassifyEnd`,
`TryFacePlane`/`FaceSurfacePlane`. Adjustments kept from the Phase-0.1 report:
support-function widths (never 2r from the COM line), surface-based planarity with the
1e-3 vertex fallback, cut-face candidates restricted to end regions.

### 2.2 Statuses (environment vs geometry vs review)

| RecognitionStatus | Meaning | Never claims |
|---|---|---|
| `Observed` | file loaded to one valid solid, measurements complete | — |
| `LoadFailed` | missing/unreadable/empty transfer/unsupported format | a geometry verdict |
| `NotSingleSolid` | parsed but no exactly-one valid solid | verification |
| `MeasurementFailed` | solid ok, measurement failed | verification |
| `EnvironmentFailed` (`NativeEnvironmentException` propagates) | native runtime cannot load | a geometry verdict |

`RecognitionOutcome(Observation, Definition?, ReviewReason?)`: a definition exists only
for `Observed`; `ReviewReason != null` ⇒ do not group (fail-closed).

### 2.3 Decimal conversion policy (requirement 3)

CAD measurements are IEEE doubles; domain section dimensions are decimal. Conversion:
`DomainValue.FromMillimeters(x) = decimal.Round((decimal)x, 6, AwayFromZero)` — a
documented 1e-6 mm quantum, 50,000× finer than the 0.05 mm screen (0.05 / 1e-6), so
conversion can move a value by at most 1/50,000 of the screen, and only in the last digit.
Raw doubles are retained in the observation evidence
next to every converted value, so a conversion can never **silently** change an
exactly-on-boundary comparison. The product's fixed 0.05 mm rule applies ONLY to
rectangular width/height/wall and (working rule) pipe OD/wall; it is not reused for
clearance, planarity, or as a CAD-kernel tolerance. The contour comparison keeps its own
separate working threshold — **0.1 mm**, see §2.4 — which is a third, independent number
and neither a restatement nor a relaxation of the 0.05 mm rule.

### 2.4 Contour-equivalence evidence (requirement 2 — working rule, fail-closed)

Proof definition (`ContourEquivalence.Compare`, evaluated PAIRWISE in the domain): two parts
are contour-equivalent only when their cross-section **support-width profiles** (outer + inner
widths w(θ)=r(θ)+r(θ+180°) from 360 classifier rays — origin-free, unlike raw radii) sampled
**away from all cut ends** (50%/40% mid/check stations; end regions are the outer 25% of the span) and
required to agree between stations (prismatic check) **coincide pointwise within 0.1 mm under
a continuous in-plane rotation** (fractional-phase aligned).

**Threshold (correction pass, item 4).** The contour-comparison threshold is
`ContourEquivalence.CoincidenceToleranceMm = 0.1 mm`: the current **measured/working**
value, calibrated against the approved fixtures (same-nominal-profile parts differ by
7e-3..4.3e-2 mm; genuinely different shapes differ by millimetres). It is **NOT** the
owner's approved **0.05 mm** width/height/wall tolerance, and it is **NOT** a general proof
that arbitrary cross-sections are equivalent — it says only that these two measured profiles
coincide within this working tolerance under an in-plane rotation. Three separate numbers,
none derived from another:

| Value | Where | What it decides |
|---|---|---|
| **0.05 mm** | `ProfileDimensionTolerance.Mm` | the approved width/height/wall (working rule: OD/wall) dimension screen — unchanged |
| **0.1 mm** | `ContourEquivalence.CoincidenceToleranceMm` | working threshold for comparing two measured contours — flagged for ratification |
| 1e-6 mm | `DomainValue.QuantumMm` | double→decimal conversion quantum (evidence only) |

Both screening rules must hold for a merge (§2.4 matcher), neither substitutes for the
other, and 0.1 mm is never reused as clearance/planarity/kernel tolerance. Neither numeric
rule was changed by the correction pass.

**Where the two halves of the contract live (correction pass, items 2 and 3):**

- **Adapter (`ContourEvidence.Assign`) — evidence only.** A part's `ContourIdentity` is
  derived from **that part's own** measured profile and nothing else. It never depends on
  which other parts were in the same `RecognizeBatch`, so its value cannot change with
  batch composition or import order. (Defect fixed here: the identity used to be the
  lexicographically smallest canonical form **among the batch's members**, while the domain
  matched on value equality — so importing equivalent parts together versus separately
  produced different grouping results. Demonstrated red before the fix: 4 of 6 cross-batch
  tests failed.)
- **Domain (`ContourEquivalence` + `CrossSectionGrouper`) — the decision.** Equivalence is a
  pairwise, tolerance-based comparison over the **full set being grouped** — the only place
  a batch-independent answer exists. The adapter cannot know equivalence because it never
  sees parts it was not batched with.

- The identity **value** is the part's canonical contour serialization — the measured
  geometry itself (cyclically canonicalized, run-length encoded) — never a filename, label,
  nominal dimensions, import order, or an arbitrary hash. It is a stable **label** for the
  evidence, not the equivalence test; two equivalent parts may legitimately carry different
  values (their measurements differ below the working tolerance), and `Compare` decides.
- Matching **only under a mirrored orientation is not proof** — mirrored/special sections are
  an open product decision (architecture §8) → `ContourEquivalenceUnknown`, review (never a
  silent merge, never a silent split).
- Non-transitive chains (a ≈ b ≈ c but a ≉ c) → the whole chain goes to review (same rule as
  the domain grouper; import order never decides).

### 2.5 End-cut preservation (requirement 4)

SQUARE / MITER(normal-vs-axis) / COMPLEX_CUT(regions) / REVIEW_REQUIRED are preserved
end-to-end into the domain types. The P6 compound annotation "54.14 + 35.86" maps to
`ComplexEndCut` with two regions — never one angle. CSV saw angles are converted at the
import edge only (normal = 90 − saw, Phase-0.1 B9). A user correction
(`ProfileCorrection`) returns the profile to `Pending` and the grouper sends it to
review (`ProfileNotVerified`) — verified by an integration test on real recognition data.

### 2.6 Stock orientation (requirement 7)

Sigma/pipe stock orientation stays explicitly unresolved: `StockOrientationContract`
returns false for non-rectangular sections ("not specified" is neither a valid nor a
permanently invalid orientation). No change in this task.

---

## 3. Real fixtures exercised

All 26 approved fixtures (SQ P1–P7 and RECT P1–P6, STEP + IGES each), recognized as one
batch through the real pipeline. Per-fixture outcomes are asserted against the committed
fixture manifest (profile, end kinds/angles from the cutting lists, P6 regions from the
Phase-0.1 report) — see `tests/TPNA_V2.Geometry.IntegrationTests` and the run results in
the delivery report. Fail-closed outcomes covered: empty-model STEP (load failure, never
verified), missing file, unsupported format, unproven contour ⇒ explicit review reason,
corrected measurement ⇒ `Pending` ⇒ grouping review.

Known robustness finding (report §Blockers): **prose-junk STEP input native-crashes the
reader** (uncatchable AV, host abort — same hazard the Phase-0 spike handled with process
isolation). In-process tests use an empty-model file for the fail-closed path; untrusted
input must be imported in an isolated worker (product-runtime decision, not taken here).

---

## 4. Implementation findings (wrapper / pipeline)

- **`Geom_Plane.Position` NREs in Occt.NET 7.9.0** (probe-verified). The
  `Geom_Plane.DownCast` non-null result is itself the planarity proof; normals come from
  the vertex fit when the Position chain throws. The P4 IGES miter face (72/84-vertex
  noisy planar face, vertex-fit residual 1.16e-2 mm) is planar by its surface and now
  classifies as `MITER(62.938°)` against the cutting list's 62.93° (normal-vs-axis).
- **Mixed-mode JIT rule**: `NativeLoader.Configure()` must run before the first
  Occt-touching method is JITted (assembly load resolves native deps); a Configure call
  inside that method is too late. Test-host entry points follow the same rule.
- **Package natives copy only into directly-referencing projects** — the integration test
  project carries its own `Occt.NET` PackageReference so `occt\x64` lands in its output.
- **Prose-junk STEP content crashes the reader natively** (uncatchable AV) — untrusted
  input needs a process-isolated importer (product-runtime decision, Phase 4).
- **Vendor popup — status: OPEN, NOT resolved (correction pass, item 1).** The TengXue toast
  (`Comet_PopupWindow`, bottom-right of the screen; `TPNA_V2_OCCTNET_Popup_Investigation.md`
  §0) **still visibly appears** — confirmed by the owner on 2026-09-28. Two distinct claims,
  only one of which is demonstrated:
  - **(a) demonstrated:** tests/runs finish without anyone clicking or otherwise interacting
    with the window (unattended run, 91/92, exit 3; all integration runs since);
  - **(b) NOT demonstrated — and contradicted by observation:** that the window does not
    appear.

  Never report this as popup-free, fixed, silenced, or resolved. A green test suite does
  not close it. No binary patching, no auto-clicking or hiding, and no vendor-supported
  suppression method is claimed — the package documents none. Documented remedies, neither
  applied: contact the vendor (QQ 214850382 / tengxuetech@qq.com) or replace the wrapper.
  The exact internal trigger predicate remains unknown; that uncertainty is preserved from
  the investigation, not resolved.

## 5. .NET 8 vs .NET 10 smoke test (requirement 8)

Actually run (scratch probe `net10smoke`, not committed): **net10.0-windows7.0 host,
runtime 10.0.10, Occt.NET 7.9.0** — native loader registration, STEP read (1 solid,
139 047.076 mm³), IGES read (18 free faces, as expected before sewing), STEP write
(61 804 bytes), IGES write (55 890 bytes), STEP write→read round-trip (139 047.076 mm³):
**ALL PASS**. So a net10 host loads the net8-targeted mixed-mode runtime and performs
STEP/IGES I/O. The product TFMs stay **unchanged** in this task (Domain net8.0,
Geometry/tests net8.0-windows7.0); the migration decision now has real evidence and
should be taken before Phase 3 (net8 EOL 2026-11-10).

## 6. Process-isolated recognition entry point (reliability task)

Goal: a malformed or crashing CAD file must never take down the calling application or
test host — all native OCCT work runs in a child worker, and the parent survives every
failure class with an explicit status.

### 6.1 Projects and boundaries

- `src/TPNA_V2.Recognition.Isolation` (net8.0, parent-facing): the versioned wire protocol
  (`Protocol/`), the shared OCCT-free observation records (`Mapping/`), evidence assignment
  (`Recognition/ContourEvidence.cs`) and `IsolatedPartRecognizer`. References Domain only —
  **no Occt.NET anywhere in it**, and no OCCT/native-loader type appears in any
  parent-facing contract.
- `src/TPNA_V2.Recognition.Worker` (net8.0-windows7.0, x64): the child entry point — the
  only new project that loads OCCT (direct Occt.NET reference because the package's build
  targets are non-transitive; natives land in the worker's **own** output `occt/x64`). It
  runs the existing `PartRecognizer.ObserveBatch`; recognition logic itself is unchanged.
- `tests/TPNA_V2.TestWorker` (net8.0): CONTROLLED synthetic stand-in for failure-mode
  tests (no OCCT, no CAD files, directive-driven misbehavior). Never a substitute for the
  real-worker suite.
- TFMs unchanged (net8.0 / net8.0-windows7.0).

### 6.2 Wire protocol

Versioned JSON, file-based (never stdout): `RecognitionProtocol.ProtocolVersion` =
`tpna-recognition-v1`; request ≤ 256 KiB, response ≤ 2 MiB (checked before reading).
**Primitives/plain DTOs only** — no Domain types, no OCCT objects, and no
identity/"verified" string on the wire: a `cray1:` prefix in any worker-authored field is
rejected as `IdentityOnWire`, and a reflection test proves no `TPNA_V2.Domain` type exists
in the DTO graph. The request carries part-definition ids, names and source paths; the
response carries one result per input: status, failure detail, format, length, the
measured section (360-ray support-width profiles), both ends with cut-face regions, the
contour-sample flag and the raw evidence strings. `ResponseValidator` rejects: empty /
oversized / unparseable / truncated JSON, version mismatch, correlation mismatch,
missing / unexpected / duplicate input ids, unparseable status (name-based only — numeric
enum strings are refused), invalid section/end payloads (length mismatch, non-finite or
non-positive widths, region angle/area bounds) — each with its own `ProtocolViolationCode`.

### 6.3 Launch and lifecycle (parent side)

`IsolatedPartRecognizer.RecognizeBatchAsync` stages a request file in a per-call temp dir,
starts the worker **without a shell** (`UseShellExecute=false`, `ArgumentList`, one token
per element, `CreateNoWindow`), and drains stdout **and** stderr in fixed-size chunks (no
line assembly — a single unterminated megabyte-line cannot accumulate) into bounded
head+tail retention buffers — a native/stderr flood can never fill a pipe and deadlock
the parent (proven by a 20 000-line flood test and a 5 MB newline-free test). Configurable
timeout and `CancellationToken`: on expiry or cancellation the process tree is killed and
termination is **confirmed within a separate, bounded shutdown budget**
(`ShutdownBudget`, default 5 s — never an unbounded wait, including stream-drain waits).
If exit is not observed within the budget the outcome says so explicitly (`termination
NOT CONFIRMED … may still be alive; request files retained at <dir>`) and the temp
directory is deliberately NOT deleted while the worker may still be using it: the parent
only ever claims "terminated" when it actually observed the exit. Timeout/cancel
classification is decided exactly once after a single await (precedence: pre-cancelled
token > cancellation > timeout > exit/response), so exit-vs-cancel races cannot
double-classify.

Exit-code contract: `0` = response written (worker publishes via temp-file + rename, so a torn write
never lands under the final name); `2` = request unreadable/out-of-contract or response
would exceed limits (no response); any other code = abnormal fault (no response).
Classification precedence: a present response file is always **validated** and the
validation result decides; absent → `ProtocolFailed` (exit 0/2) or `WorkerCrashed` (other
codes, carrying the exit code plus the drained stderr tail). Temp files are removed
best-effort afterwards. Worker lifetime = one request per spawned process — deliberately
**no pool and no parallel-execution framework**.

### 6.4 Trust boundary (where each half happens)

1. **Response validation** — `TPNA_V2.Recognition.Isolation.Protocol.ResponseValidator`
   (structural only; it never judges geometry).
2. **Authorized construction** — parent-side, in `IsolatedPartRecognizer.MapValidated`:
   validated wire results are reconstructed as observations (`WireObservations`), then
   `ContourEvidence.Assign` mints each part's `ContourIdentity` **from its own transported
   profile arrays**, then `DomainMapper.ToOutcome` builds the definition or the fail-closed
   review reason. This is the only place identity is ever minted; Domain's
   `InternalsVisibleTo` grants it only to Isolation (and Domain.Tests) — neither the child
   nor the wire can produce one.

### 6.5 Failure semantics

Parent/child runtime classes: `WorkerCrashed | WorkerTimeout | WorkerCancelled |
ProtocolFailed | WorkerStartFailed`, plus the worker-reported `EnvironmentFailed` (native
runtime unavailable) — **none are geometry verdicts**. Load/measure failures keep their
original statuses as reported by the worker (`LoadFailed`, `NotSingleSolid`,
`MeasurementFailed`). A batch-level failure marks **every** input (inputs are never
silently dropped), yields **no group-ready definitions**, and its review reason never
claims the part's geometry is invalid. One malformed file's blast radius = **that one
request** (its inputs) — other files, batches and the parent process are unaffected.

### 6.6 Tests (synthetic and real reported separately)

- **Synthetic worker** — `TPNA_V2.Recognition.Isolation.Tests`: **35 passed** = 19 protocol
  tests (round-trip, all violation kinds, DTO-graph reflection) + 16 launcher tests
  (abnormal exit 7, timeout, mid-run cancellation, pre-cancelled token, garbage response,
  truncated response, clean exit without response, wrong version, wrong correlation id,
  missing id, unexpected id, missing worker executable, 20 k-line stderr flood without
  deadlock, success-after-failure, 3/3 batch completeness on crash).
- **Real worker** — `IsolatedWorkerRealTests`: **8 passed** through the actual production
  `TPNA_V2.Recognition.Worker.exe` (OCCT natives in the worker's own directory): square
  STEP and IGES, `RECT` P6 complex right end surviving isolation as exactly **2 regions
  {35.862°, 54.138°}** (never collapsed to one angle), missing file → `LoadFailed` over the
  wire, prose-junk STEP (child only), valid-after-failed real request, and cross-batch
  contour equivalence (SQ P1 vs SQ P2 ⇒ `ContourRelation.Equivalent`, pairwise and
  batch-independent).

### 6.7 Observed during actual worker runs (no claims beyond observation)

- **Prose-only STEP** (temporary malformed input, executed only in the child): the worker
  **faulted natively** — exit code -1073741819 (`0xC0000005`, AccessViolation) inside
  `XSControl_Reader.TransferRoots`, with the child's native stack captured from drained
  stderr. This is an *observed* native crash on malformed input: the parent survived and
  reported `WorkerCrashed`; nothing was reproduced in the main test process.
- **Vendor popup** (`Comet_PopupWindow`, TengXue): **OBSERVED 6 times** between 23:04:08
  and 23:08:03 while the real-worker tests ran, each sighting owned by a *different*
  short-lived process — the worker children — and never by the parent test host. The
  popup remains **OPEN**: nothing was hidden, auto-clicked or patched; isolation relocates
  it into the child, it does not suppress it.
- No sigma/pipe fixtures were used (unavailable; not requested; not blocking).

### 6.8 Hardening pass (review findings, 2026-10-01)

- **Bounded termination and cleanup.** Shutdown has its own bounded budget
  (`IsolatedRecognitionOptions.ShutdownBudget`, default 5 s): the kill step is followed by
  a bounded wait for process exit, and post-exit stream-drain waits are bounded by the same
  budget — nothing in the shutdown path can wait indefinitely. "Terminated" is reported
  only when exit was actually observed (`termination confirmed`); a refused kill yields
  `termination NOT CONFIRMED … may still be alive; request files retained at <dir>`, and
  the temp directory is deliberately NOT deleted while the worker may be using it (deletion
  resumes only for confirmed-exit runs). Kill-refusal is exercised via a narrow internal
  test seam (`TerminateOverride`); the test captures the worker pid and reaps it itself —
  no real orphans are left. Timeout/cancel-vs-exit races classify exactly once (single
  await; flags set only in one catch; precedence pre-cancel > cancel > timeout >
  exit/response), with a hammer test asserting one valid classification per call.
- **Complete response validation.** Structural rules now enforce: exactly
  `ContourSampleCount` (360) samples per width array (empty and wrong-size arrays
  rejected), supported section families (`UnsupportedSectionFamily`: SQUARE | RECT |
  ROUND), supported end kinds (`UnsupportedEndKind`: SQUARE | MITER | COMPLEX |
  REVIEW_REQUIRED), positive-finite dimensions and walls, finite profile angle and station,
  optional length finite and positive (`InvalidLengthPayload`), a MITER angle strictly
  inside (0°, 90°), COMPLEX ends with ≥ 2 non-null regions, and status/payload coherence
  (non-observed results may not carry section/ends/length/contour flag →
  `IncoherentStatusPayload`). Constraints are derived from the mapper's own contracts — no
  CAD tolerances were invented, and legitimate review outcomes (missing ends,
  `REVIEW_REQUIRED` kinds) still validate. A narrow defensive boundary around
  response→domain mapping converts expected conversion failures (e.g. decimal overflow from
  1e30 dimensions) into batch `ProtocolFailed` with no group-ready definitions; unrelated
  programming defects are deliberately NOT caught there. Duplicate request ids are rejected
  BEFORE launch (`ArgumentException` — documented caller contract; no worker is started).
- **Real crash → valid-request recovery.** New sequential test (separate from the
  missing-file one): prose-only STEP in the child → observed `WorkerCrashed` (exit
  −1073741819 / `0xC0000005` AccessViolation in `XSControl_Reader.TransferRoots`, child
  stack captured from drained stderr) → the SAME recognizer instance then recognizes an
  approved STEP successfully, proving parent survival and continued usability. Crash
  content never runs in the main test process.
- **Bounded output reading.** `BeginOutputReadLine` (which accumulates an unbounded
  unterminated line before any callback) was replaced by fixed-size chunk drains (4 KiB,
  no line assembly). A controlled worker emitting 5 MB without a newline completes without
  deadlock, and a direct collector test asserts retained diagnostics stay within head+tail
  bounds while the true total is still reported. Claimed bound = retained diagnostics only;
  peak memory was not measured and is not claimed.
- **Response + abnormal exit (explicit policy).** A validated response is retained even if
  the worker exits abnormally afterwards; the abnormal exit code and the drained stderr are
  attached to every outcome as execution evidence (`exec: … not a geometry verdict`), so
  the run is never presented as clean. Torn/garbage responses fail closed (`ProtocolFailed`)
  regardless of exit code. Both cases are tested (`then-exit:9` alone and with `truncated`).
- **Focused test totals after hardening:** `TPNA_V2.Recognition.Isolation.Tests` **59**
  (35 protocol + 24 launcher); real-worker suite **9** (incl. crash→recovery).
- **Full solution run** (`dotnet test TPNA_V2.sln -c Release`, 2026-10-01 23:21–23:35,
  exit 0): **182/182 passed** = Domain 56 + Recognition.Isolation 59 + Geometry 67
  (Geometry alone re-verified separately at 23:05–23:20: 67/67, exit 0).
  Historical, 2026-10-01; superseded 2026-10-03 by 202/202 with Geometry at 87 tests — see
  `TPNA_V2_NewFixture_Validation_Report.md` §11.
