# TPNA_V2 — Product Requirements and Acceptance Criteria (v1.1)

**Status:** Current product requirements for agentic coding. **Supersedes `TPNA_V2_Product_Requirements_v1.md`.**

## Change from v1

**ACIS support has been removed from scope entirely.** Do not implement, promise, test, or expose ACIS/SAT/SAB import or export. The required CAD input and output formats are **STEP and IGES**. **STL is export-only and optional**, including when explicitly requested by an MCP agent. This is a product decision, not a temporary failure to implement ACIS.

## 1. Product goal

TPNA_V2's primary deliverable is one or more **3D CAD files containing nested profile parts**. The application imports user-supplied 3D profile models, groups compatible cross-sections into separate jobs, positions each job's parts within user-defined stock lengths while honoring actual cut geometry and clearances, and exports one result per stock. First minimize the number of stocks used; then reduce waste without violating geometric constraints.

Each result contains the original 3D part solids transformed to their nesting positions and orientations, **not** a Boolean-cut stock solid. Parts appear separated where clearance is required and may touch where an explicitly enabled, geometrically valid common cut allows zero clearance. Stock and clamp visual aids belong in the preview, not in the exported part result.

## 2. Users and workflow

The primary human user is a tube/profile laser cutting machine operator. An AI agent must have full equivalent workflow access via MCP, without simulating UI clicks.

1. Import files; **one file represents one profile part**, not an assembly of multiple parts to split.
2. Inspect detected profile sections and automatically created jobs. Different stock sections become different jobs.
3. Set the requested quantity of each part; review and correct uncertain parts.
4. For **each job**, set stock length, right clamp deadzone, starting clearance, inter-part clearance, and the optional **Allow common cuts** checkbox.
5. Run nesting, inspect every stock result and the highlighted clamp region in 3D **before** export.
6. Enter one base/project name and export per-stock results; save and reopen the native TPNA_V2 project with Ctrl+S.

The MCP agent must be able to import, inspect diagnostics, correct parts, set quantities and per-job settings, run nesting, inspect results, save/open projects, and request exports, including STL when it wants a preview artifact.

## 3. Input, grouping, and validation

- STEP and IGES are required for **both import and export**. STL is required as **optional export only**; it is not automatically produced for a human export when not selected.
- Material type does **not** determine compatibility. Actual stock cross-section geometry does: a 40×60×3 rectangular tube and a 40×60×3 sigma profile form **separate jobs**, despite matching outside dimensions. A 50×50×3 profile also gets a separate job.
- Stock cross-section comes from imported parts. The program establishes the stock orientation. Each job has independent settings and stock results.
- Use an initial **fixed 0.05 mm tolerance only for measured width, height, and wall thickness**. Matching dimensions alone do not prove matching cross-sectional shapes.
- When the cross-section or wall thickness cannot be reliably determined, display the part and its preview in **red** and allow the operator/agent to correct descriptive data. Manual correction does not change the underlying CAD geometry or bypass geometric validation. If corrected data contradict the actual solid, show the conflict and exclude that part from nesting; other valid jobs may continue. Distinguish 'cannot verify' from 'verified contradiction'.

## 4. Placement and orientation rules

- Stock's leftmost end is `X = 0`; placement proceeds along `+X`. Starting clearance is from the left stock end to the first part's leftmost geometry.
- The clamp deadzone occupies the **right** end of stock. For length `L` and deadzone `D`, no part geometry may extend beyond `X = L − D`. Show `[L − D, L]` as transparent red in the 3D preview; do not export this visual overlay as a stock solid.
- In normal mode, requested inter-part gap `g` means the **global minimum Euclidean distance between any points on the two 3D solids** cannot be less than `g`. The optimizer should place the solids as close as valid, aiming at `g`. Bounding boxes or selected vertices/faces alone cannot establish acceptance.
- Compatible parallel angled cut faces should nest close enough that the requested surface-normal clearance is met rather than being held apart by axial bounding boxes. For other cut shapes, continue to enforce the global minimum solid distance.
- Each job has a **single** opt-in Allow common cuts checkbox. If off, normal clearance applies. If on, truly matching cut ends may touch at **0 mm** without solid interpenetration; other pairs still require normal clearance. Equal angle values by themselves do not prove a valid mating cut.
- Parts can be reversed end-for-end and rotated about their longitudinal axes during search, provided every accepted placement remains oriented consistently with the stock section. For rectangular stock, the **wide face points up/down**: on a 40×60 profile, the 60 mm faces are upper and lower. Longitudinal 180° rotation may be tried; 90°/270° turns putting wide faces sideways are invalid.

## 5. Results, exports, and project storage

- Show the number of stock results and every result's 3D layout before export. Two 6000 mm stock results are separate results/files, **not** one 12000 mm model.
- Ask for one base name, then append a profile/job identifier and zero-padded stock index: e.g. `JobName_40x60x3_001.step`, `JobName_50x50x3_001.iges`. If two distinct section shapes share a dimension label, avoid a filename collision with a shape/job discriminator.
- Required CAD exports are STEP and IGES; STL is an additional selectable export for UI or MCP. **No ACIS/SAT/SAB option** should be displayed or returned as supported.
- A native TPNA_V2 project can be saved with Ctrl+S and reopened while preserving source models or durable equivalents, part quantities, grouping, corrections, per-job settings, and nest results.

## 6. Initial acceptance scenarios

1. Two compatible angled-end solids at 3 mm requested gap use actual 3D cut geometry rather than wasteful bounding-box spacing, and satisfy the global minimum solid-to-solid distance rule.
2. Nonmatching cut ends never violate the global 3D gap even when a CAD viewer reports a different local selected-face distance.
3. Common cut off: preserve normal gap. Common cut on: permit zero-gap contact only for valid mating cuts, with no interpenetration.
4. More requested instances than fit on one 6000 mm stock yield multiple separately previewable, separately exported stock results.
5. 40×60×3 rectangular tube, 40×60×3 sigma, and 50×50×3 create three independently configurable jobs.
6. An uncertain part is shown red and can be corrected; a correction contradicting the real solid remains excluded, while valid jobs can continue.
7. No geometry enters the right clamp deadzone. The preview shows a transparent-red overlay. Rectangular wide faces remain up/down in accepted placements.
8. The same job can be executed through UI and MCP. STEP/IGES exports reopen with the expected solids and transforms; STL is produced only when selected/requested. Native project reopen preserves the work.
9. Import/export menus and MCP capabilities list STEP and IGES (plus export-only STL), **not ACIS**.

## 7. Deferred decisions

Detailed contour-equivalence and mirrored-profile rules, numerical placement-validation tolerances (distinct from the 0.05 mm measured-dimension tolerance), optimizer runtime/proof of global optimality, and machine-specific common-cut manufacturability beyond geometrical mating require later tests or product decisions. Do not silently invent them or weaken 3D validation.

This document defines **what** TPNA_V2 must do. Architecture, bindings, solver, and persistence implementation are documented separately.
