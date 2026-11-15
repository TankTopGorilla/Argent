# Brief — Open-section identity (open-section program, Phase 1, THE CRUX)

**Parent plan:** `.hermes/plans/2026-11-14_233311-open-section-nesting.md` §4 Phase 1.
**Read the parent plan's §1 and §8 before anything else.** §8 decisions are LOCKED.

## The problem in one paragraph

`ContourIdentity` (Domain) stores `OuterWidthsMm` / `InnerWidthsMm`: the measured support width at each
of 360 rays. That is the **convex-hull width function** of the section. It is a sound identity for a
closed tube because the *bore* carries the concavity — a 40×40×4 square tube and a 40×40 solid bar have
different inner widths. An open section has no bore, so the only concavity left is the one the hull
erases. Measured this session on real geometry (pure probe, no product code):

```
UNP 100 vs itself                      0.000 mm   (must match)
UNP 100 vs its bounding solid rectangle 0.000 mm   <- INDISTINGUISHABLE. This is the bug.
UNP 100 vs mirrored UNP                 0.000 mm   <- also indistinguishable
UNP 100 vs IPE 100                     45.000 mm
```

So a channel would be silently merged with a solid bar of its own bounding box. That is not a rounding
issue; it is a wrong part on the saw. **Open sections must be identified by their resampled contour
polyline.**

## Scope — Domain only

Create `src/TPNA_V2.Domain/OpenContourIdentity.cs` and
`tests/TPNA_V2.Domain.Tests/OpenContourIdentityTests.cs`. Nothing else.

**You may NOT touch:** `ContourIdentity.cs`, `ContourEquivalence.cs`, `CrossSection.cs`, `Profile.cs`,
any file under `src/TPNA_V2.Geometry/`, or any existing test. Closed-tube behaviour must be
byte-identical when you are done — a child concurrently owns the desktop/preview side, and any Geometry
edit from you will collide with it.

## The design decisions you must make, state, and justify in your sub-plan

Your sub-plan (`briefs/open-1-subplan.md`, written BEFORE any edit) must answer each of these with a
reason, not a preference:

1. **New type or extend `ContourIdentity`?** The parent plan leaves it to you. Weigh: `ContourIdentity`
   has an internal-only constructor, an `InternalsVisibleTo` trust boundary, a `cray1:` serialization
   prefix, and a documented "only the adapter may issue one" contract. If you extend it, say exactly
   how the open/closed discriminator prevents an open identity from being compared as a tube.
2. **Normalisation.** What is removed before comparison — translation only, or rotation too? A channel
   sitting at a different world origin is the same part; is a channel rotated 90° about its axis?
   Choose, and say what a *false equivalence* would cost in the shop.
3. **Symmetries that are physically the same part.** Per **D2 (locked): mirror is a DIFFERENT part,
   no silent merges.** So mirror must compare NOT-equal. A 180° rotation about the axis of a
   symmetric channel *is* the same part — decide whether that applies to the shapes we actually nest
   (C 80×8, L 110×110×9) and encode it, or explicitly refuse to and say why.
4. **Resampling.** Arc-length uniform? How many samples? Does a 6-vertex channel silhouette need more
   samples than a 4-vertex rectangle to stay distinguishable — and does that argue for comparing
   *segment structure* (vertex counts + interior angles) alongside the resampled points?
5. **Tolerance.** Reuse the existing contour tolerance (0.05 mm) unless you can show a measured reason
   not to. Say where the number comes from.
6. **Determinism.** The same polyline compared twice must produce a byte-identical identity value, and
   the value must be usable as a dictionary key (the nester groups by identity).

## Tests — RED first, and they must be able to fail

Six cases minimum, and the numbers must be literal, not derived from the implementation:

1. **A channel equals itself** → equivalent.
2. **A channel vs its bounding solid rectangle → NOT equivalent.** *This is the test that proves the
   fix bites.* It is precisely what the width profile gets wrong. Build both polylines analytically in
   millimetres — e.g. C 80×8: outer outline 80 tall × 35 flange, 8 thick; bounding rectangle 80×35.
   The vertex lists are the fixture; do not call the reader.
3. **A channel vs its mirror → NOT equivalent** (D2). Encode the decision; do not leave it untested.
4. **C 80×8 vs C 120×8 → NOT equivalent** (same family, different size).
5. **L 110×110×9 vs L 120×120×9 → NOT equivalent**; and L 110×110×9 vs **L 110×110×9 rotated 180°
   about its axis** per your decision in (3) — the test states which way you decided.
6. **Determinism:** same input twice → identical `Value`; and two identities built from the same
   polyline are usable as equal dictionary keys.
7. **A closed tube polyline is not silently accepted** as an open profile — whatever refusal you
   choose, pin its literal text.

**Mutation requirement (the controller will re-run these):** if your comparison falls back to the
support-width profile, **test 2 must fail**. If it does not, the test is not measuring what it claims.
State in your report exactly which mutation you ran and the literal `Failed!` line.

## TDD discipline (non-negotiable)

- Write the test first, run it, paste the **real** `Failed! - Failed: N, Passed: M` line and any
  `error CS...` compile RED.
- Then implement.
- Then mutation-check.
- Tests that pass on the first run with no RED evidence are treated as unproven.

## Suites you must run and report

- `dotnet test tests/TPNA_V2.Domain.Tests -c Release --nologo` — must end
  `Failed: 0, Passed: <baseline+new>`. Baseline is **188**; report your measured number, not mine.
- `dotnet build TPNA_V2.sln -c Release` — 0 errors. Report the warning count; do not "fix" warnings in
  files you do not own.
- **Redirect long output to a file** (`> out/open1-*.log 2>&1`). Never pipe through `grep`/`tail` — two
  gate runs were lost that way in this project.

## Concurrency

Another subagent is working in the same solution (`src/TPNA_V2.Desktop/`, `src/TPNA_V2.Application/`,
`src/TPNA_V2.Geometry/Export/PartExporter.cs`). If a build fails naming a file you do not own, wait
60–90 s and retry once; then report it. **Never edit a file you do not own.**

## Do NOT commit

The controller reviews and commits. Report: sub-plan path, files touched, RED evidence, mutation
evidence, GREEN suite lines, and anything you chose that a reviewer should argue with.
