# TPNA_V2 — Architecture Decisions and Delivery Roadmap (v1.1)

**Status:** Proposed architecture for review. **Supersedes `TPNA_V2_Architecture_and_Roadmap_v1.md`.** Product behavior is governed by `TPNA_V2_Product_Requirements_v1_1.md`.

## Change from v1

**ACIS/SAT/SAB import and export are out of scope by product-owner decision.** Delete the ACIS licensing/technical gate and all ACIS adapter or test requirements from the roadmap. Required CAD import/export formats are STEP and IGES; STL is optional export only. Do not leave a visible but nonfunctional ACIS option in UI or MCP.

## 1. Design goal and boundaries

Deliver one geometrically validated 3D CAD result **per stock**; each result contains transformed original part solids, not a cut stock solid. A desktop operator and an MCP agent must invoke the **same** application operations and rules. Preview meshes and bounding-box checks may assist visualization/search but cannot be the authoritative acceptance test.

```text
TPNA_V2.Desktop ──┐
                  ├── local application API ── TPNA_V2.Host
TPNA_V2.Mcp ─────┘                          ├── Application + Domain
                                           ├── Nesting + Geometry
                                           ├── STEP/IGES import/export; optional STL export
                                           └── Native project persistence
```

The host owns the active project session and exposes structured commands/results. Desktop and MCP are separate frontends, not two nesting implementations. MCP can operate headlessly. If both clients attach to the same session, use revision checks for conflicting edits. Start with local-only communication rather than a network-exposed service.

If native CAD stability warrants it, supervise geometry/CAD work in a separate process; maintain process-independent contracts so this choice does not affect business rules. Previous WPF/native CAD issues justify an early isolation and responsiveness experiment, not a claim that any particular implementation can never crash.

## 2. Module responsibilities

| Module | Responsibility | Prohibited coupling |
|---|---|---|
| `TPNA_V2.Domain` | Part definitions/instances, stock/job settings, validation state, placements/results, units and invariant checks | WPF, MCP SDK and native CAD handles |
| `TPNA_V2.Application` | Import/review/correct/configure/nest/save/open/export workflow | UI-specific business rules |
| `TPNA_V2.Nesting` | Candidate order, permitted orientations, stock allocation, search objective | Treating approximate fit as proof |
| `TPNA_V2.Geometry` | Cross-section classification, rigid transforms, solid distance, interference, mating checks, independent placement validation | Trusting meshes as exact solids |
| `TPNA_V2.Cad` | STEP and IGES import/export; optional STL mesh export | Any ACIS adapter or silent format substitution |
| `TPNA_V2.Persistence` | Native project package, schema version and reliable save/open | Only absolute external file paths |
| `TPNA_V2.Host` | Project-session owner, orchestration, diagnostics and worker supervision | WPF views |
| `TPNA_V2.Desktop` | UI and 3D preview including red invalid parts and clamp overlay | CAD calculations in ViewModels |
| `TPNA_V2.Mcp` | Agent-accessible versions of the same application commands | Parallel/duplicate domain rules |

These are logical boundaries: do not create empty assemblies simply to match this table. Use one working vertical slice first, then enforce real dependency boundaries.

## 3. Model and invariants

```text
Project
 ├─ ImportedPartDefinitions (durable source geometry, measured data, corrections, diagnostics)
 ├─ Jobs (verified cross-section identity)
 │   ├─ PartRequests (part definition + quantity)
 │   ├─ JobSettings (L, start gap, pair gap, right clamp D, allow common cuts)
 │   └─ NestResult
 │       └─ StockResults
 │           └─ Placements (unique instance ID, rigid transform, pairing decision)
 └─ ProjectRevision / schema version
```

A quantity of 12 expands to 12 uniquely identified placements without importing geometry 12 times. Measured data, manually corrected labels and the actual B-rep remain distinct. Contradictory or unverifiable corrections do not bypass validation. Width/height/wall-thickness grouping initially uses the agreed 0.05 mm fixed tolerance, but equal dimensions do not make unlike shapes (e.g. rectangular and sigma) compatible.

Canonical units are millimeters; stock left is `X=0`, growth is `+X`, and right clamp exclusion is `[L-D, L]`. For rectangular stock the wide side is top/bottom; try only transformations preserving stock orientation. Store each original model plus explicit transforms; never bake preview mesh into the canonical solid.

A native project needs durable source data or equivalent embedded geometry plus quantities, diagnostics, corrections, per-job settings, results and schema version. Save atomically; reopening must not depend solely on old absolute source paths.

## 4. Nesting and validation

Separate **candidate generation** from **independent acceptance**:

- Search part order, end-for-end reversal, permitted axial orientations, stock assignment and actual end geometry.
- Use fast bounds for rejection/ranking where useful; accept only after testing real transformed 3D solids.
- Validate all part instances placed exactly once or explicitly unplaced; first-part start gap; right clamp and stock bounds; stock-compatible orientation; absence of interpenetration; and requested **global minimum Euclidean solid-to-solid gap** between ordinary neighbors.
- With the job-wide checkbox enabled, permit a zero-gap pair only if cut ends actually mate and solids do not interpenetrate. Equal nominal angles alone are not proof.
- Keep geometry/placement numerical tolerances separately calibrated from the 0.05 mm cross-section measurement tolerance.
- Rank feasible solutions primarily by **stock count**, then waste. Do not claim a heuristic result is a proven global optimum without proof.
- Report why an invalid candidate was rejected. Final export must reopen and retain the validated part count and transforms.

## 5. Format, preview and MCP contract

- STEP and IGES are **bidirectional**. STL is optional **export only**, generated when selected/requested, including an MCP export flag. No ACIS/SAT/SAB support is presented.
- Verify each export independently, with temporary-file staging to avoid presenting partial outputs as successes. Export per stock under a single user-supplied base name, profile/job key and zero-padded index. If distinct profiles share a label, prevent filename collisions.
- The 3D UI shows each stock result before export, invalid parts in red, and right clamp as transparent red. The clamp overlay and stock visual guide are not extra solids in the output.
- MCP returns structured IDs, diagnostics, stock counts and per-stock export outcomes; it must offer the same validations as the UI. Treat agent-supplied file locations as untrusted and guard overwrite/location rules.
- Keep WPF rendering objects confined to the UI side/thread. Heavy CAD and search work must not block the UI.

## 6. Delivery roadmap

| Phase | Deliverable | Exit criterion |
|---|---|---|
| 0. Format/geometry spike | STEP + IGES import/export round-trips; solid distance/interference and preview/process experiments | Representative parts reopen with correct geometry, units and placements; chosen binding/runtime combinations work |
| 1. Domain fixtures | Stable model, quantities, profile grouping, per-job settings | Correct group separation, quantity expansion, orientation/clamp invariants and error statuses |
| 2. Geometry truth | Solid transforms, distance checks, common-cut eligibility and independent validator | 3 mm angled and nonmatching cases pass; 0 mm only for geometrically valid opt-in mating |
| 3. First end-to-end slice | Import one job -> settings -> nest -> 3D preview -> STEP export | Externally reopened STEP has expected distinct solids and transforms |
| 4. Full operator flow | Multiple jobs, correction/red state, native save/open, IGES export | Independent job settings, multiple separately exported stocks, save/reopen and IGES round-trip pass |
| 5. MCP + STL | Same use cases exposed via MCP; optional STL preview artifact | UI/MCP fixture parity; agent can request STL explicitly |
| 6. Optimization + resilience | Improved search, progress/cancellation, native crash handling | No unvalidated accepted result; best validated result and status reported; UI remains usable |

Introduce a small MCP vertical slice early to prove that shared application commands work; do not wait until all desktop features are complete. Scope completion still requires STEP and IGES import/export, optional STL export and the native project file.

## 7. Repository layout

```text
TPNA_V2/
├── docs/
│   ├── TPNA_V2_Product_Requirements_v1_1.md
│   └── TPNA_V2_Architecture_and_Roadmap_v1_1.md
├── samples/
├── src/
│   ├── TPNA_V2.Domain/
│   ├── TPNA_V2.Application/
│   ├── TPNA_V2.Nesting/
│   ├── TPNA_V2.Geometry/
│   ├── TPNA_V2.Cad/
│   ├── TPNA_V2.Persistence/
│   ├── TPNA_V2.Host/
│   ├── TPNA_V2.Desktop/
│   └── TPNA_V2.Mcp/
└── tests/
    ├── TPNA_V2.Domain.Tests/
    ├── TPNA_V2.Geometry.IntegrationTests/
    ├── TPNA_V2.Nesting.Tests/
    ├── TPNA_V2.Cad.RoundTripTests/
    └── TPNA_V2.EndToEnd.Tests/
```

## 8. Still open

Select exact CAD binding, desktop viewport and .NET runtime only after STEP/IGES/geometry probes. Contour-equivalence details, special mirrored sections, machine-specific common-cut manufacturability and optimality time budgets remain for tested design/product decisions. Coding agents must not invent them, downgrade 3D spacing to bounding-box spacing, or claim export success without round-trip verification.
