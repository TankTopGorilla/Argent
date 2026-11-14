# Brief — Gap 5: input the tool has never seen

Repo: `C:/Users/Berke/Desktop/TPNA_V2` · branch `feat/occtsharp` · read this brief in full.
Shell: git-bash on Windows; native tools take `C:/...` paths.

## MANDATORY FIRST STEP — your own plan

Before any edit under `src/` or `tests/`, write `.hermes/plans/briefs/gap-5-subplan.md` with the exact
types/members you will change (`file:line`), the probe program you will write, RED test names in order,
expected cumulative suite totals, rollback point and risks. Report the path.

**This gap is different from the others: it is measurement-first.** You may not know what to fix until
you have measured. Your sub-plan must therefore start with the probe matrix and state that the fix list
is provisional until the probes report.

## The honest state (verified)

Every conclusion the project holds rests on **five shapes** — Ø32×2 round pipe, 40×40×4 square,
45×45×2 square, 60×40×3.2 rectangular, 45×45 sigma — across **44 files** in `TestFiles/`.
A hexagon, an oval, an open section, a multi-cavity extrusion, a weld bevel, or a bent tube has never
been through either reader.

What exists today:

- `CadImporter` refuses non-STEP/IGES by extension (`src/TPNA_V2.Geometry/Cad/CadImporter.cs:93`).
- `PartRecognizer` refuses >64 faces (`MaxSectionFaces`, `src/TPNA_V2.Geometry/PartRecognizer.cs:28,199`)
  with a message about laser cutting.
- Multi-solid import is refused; length-unit suspicion exists.
- A part that cannot be classified must be refused **by name**, never mis-measured into a wrong profile.

## What to build

### Phase A — measure first (this is the deliverable if nothing else fits)

Write a throwaway probe (under `out/gap5/` or `%TEMP%`, **not** in `TestFiles/`) that builds synthetic
solids with OCCT and pushes each through the full recognition + nesting path:

1. **Hexagon tube** (regular, hollow, 3 mm wall)
2. **Ellipse/oval tube**
3. **Open section** (C-channel or angle — not a closed tube)
4. **Multi-cavity extrusion** (two bores, like a double-bar)
5. **Weld bevel / grooved end** on an otherwise square tube
6. **Bent tube** (an arc — not prismatic)
7. **Very thin wall** (0.5 mm) and **very thick** (solid bar) at the same OD
8. **A tube with a large side hole** (a real laser-cut feature)

For each, record: import result, face count, which recognition stage ends it, the measured
family/D1/D2/walls/span, and the wall clock. Paste a table.

Synthetic solids are legitimate here because the question is "does the classifier make a *safe*
decision", not "does a customer file parse" — but say explicitly in your report that these are
synthetic, not customer CAD.

### Phase B — fix what the probe proves

The decision rule for each shape is: **classify correctly, or refuse with a reason a machinist
understands.** Silent mis-measurement is the only unacceptable outcome. Concretely:

- A shape the classifier *can* describe (hexagon has a well-defined section) should not be refused
  merely because `MaxSectionFaces` or a family literal does not anticipate it — but only widen a guard
  **after** a probe shows the widened path measures it correctly and cheaply. Do not widen a guard on
  the assumption that it will.
- A shape it *cannot* describe (bent tube, open section) must be refused with a named reason, not
  measured as if it were prismatic. Check what happens today: a bent tube likely produces a span and a
  section that are both meaningless.
- A bevel/groove must not be silently treated as a square end — that would export a part the saw
  cannot make.
- Weld a **unit test per fixed shape** (synthetic solid built in the test) asserting the exact verdict:
  family + dimensions, or refusal with a reason substring. Pin literals, not values copied from the
  constant that produced them.

If a shape is already handled correctly, **say so and add the test that pins it** — a measured "already
correct" is a result, not a non-finding.

### Phase C — batch behaviour

A ~50-part job: measure wall clock and correctness. Current fixtures are 19 parts in ~2 s. Report the
number; if it degrades superlinearly, say where the time goes rather than optimising blindly.

## What NOT to do

- Do not add SIGMA-style shapes to scope; sigma is deliberately refused (cannot be laser cut).
- Do not relax `MaxSectionFaces` without a probe proving the widened path is both correct and fast.
  It exists because a 257-face profile cost 190–240 s in the ray scan.
- Do not change the nesting kernel or tolerances.
- Do not put synthetic fixtures under `TestFiles/`.
- `TPNA_V2.Domain` stays pure.

## RED first

For every behaviour you change, the test must exist and fail first. For shapes that already behave
correctly, write the pinning test and prove it is not vacuous by mutating the implementation once
(e.g. flip the family literal) and watching it fail — paste both results.

## VERIFY — run and paste

```
dotnet build TPNA_V2.sln -c Release                 # 0 errors
dotnet test tests/TPNA_V2.Geometry.ImportTests -c Release --nologo
dotnet test tests/TPNA_V2.Cli.Tests -c Release --nologo
dotnet test tests/TPNA_V2.Domain.Tests -c Release --nologo
```

Do NOT run `tests/TPNA_V2.Geometry.IntegrationTests` — the controller owns the gate. If you need a
real-CAD check, say which test you would want and why, and leave it to the controller.

## Hard constraints

- Never pipe a long command through `grep`/`tail`; redirect to a file and read it.
- No `dotnet format`.
- Do not modify `TestFiles/`.
- Do not weaken an existing assertion. `IsolatedWorkerRealTests.ProseJunkStepIsHandledInsideTheChildProcessOnly`
  is a known pre-existing failure — out of scope.
- Do not commit.

## Final report

Sub-plan path · the **probe table** (shape → face count → stage that ended it → verdict → ms) · what
you fixed vs what was already correct vs what you deliberately left refused and why · RED/GREEN
evidence · the 50-part batch number · deviations · anything unverified.
