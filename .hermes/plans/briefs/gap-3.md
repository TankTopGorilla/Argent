# Brief — Gap 3: stock inventory and remnants

Repo: `C:/Users/Berke/Desktop/TPNA_V2` · branch `feat/occtsharp` · read this brief in full.
Shell: git-bash on Windows; native tools take `C:/...` paths.

## MANDATORY FIRST STEP — your own plan

Before any edit under `src/` or `tests/`, write `.hermes/plans/briefs/gap-3-subplan.md` with the exact
types/members you will change (`file:line`), RED test names in order, expected cumulative suite totals,
rollback point and risks. Report the path. Do not edit product code before it exists.

## What is missing (verified)

`JobSettings` (`src/TPNA_V2.Domain/Jobs.cs:13-75`) carries a **single** `StockLengthMm`. There is no
stock count and no remnant concept — `grep -rn "Remnant|Offcut|StockCount" src/` returns nothing
except a `RecentJob.StockCount` in settings history, which is a display field, not inventory.

`Nester` opens a new stock whenever a part fits none of the open ones
(`src/TPNA_V2.Domain/Nesting/Nester.cs:99-118`) — an unlimited supply of one length.

A workshop has 6 m and 12 m bars, a **finite rack**, and offcuts worth putting back.

## What to build

### 1. A stock inventory type (Domain, pure)

A record describing what is on the rack, e.g.:

```csharp
public sealed record StockBatch(double LengthMm, int Count);   // Count = int.MaxValue means "unlimited"
public sealed record StockInventory(ImmutableArray<StockBatch> Batches)
{
    public bool IsEmpty => ...;
    public double LongestMm => ...;
    public static StockInventory Unlimited(double lengthMm) => ...;   // the current behaviour
}
```

Sensible defaults matter: `Unlimited(6000)` must reproduce today's behaviour **exactly**, so every
existing test and every fixture job keeps its current output.

### 2. Wire it through the nester

- `Nester` must open a stock from a batch that still has count left, and must **prefer** the shortest
  batch that fits the part (that is what a real rack wants: use the offcut before the new bar). If a
  strategy argument says otherwise, state it in your plan — but the default must consume short stock first.
- When no batch has room, the part is **unplaced with a named reason** —
  `"no stock available: 4 bars of 6000 mm and 2 of 12000 mm are fully used"` — not a silent extra bar.
  That sentence is the product value: today the tool says "you need 7 bars" and the operator finds out
  at the rack that they have 5.
- The **stock count must be enforced**, and the count consumed must be visible in the result.

### 3. Remnants

A stock's leftover after its last part is a **remnant**, and the report must state its length and which
stock it came from, so it can go back on the rack and be entered as an offcut next job. Today the
report shows only `wasteMm`, which conflates "too short to reuse" with "a usable offcut".

- Distinguish **waste** (below a configurable minimum reusable length, default e.g. 300 mm) from
  **remnant** (at or above it). The threshold is a setting with a documented default.
- Per stock: `remnantMm` (0 when below the threshold) and `wasteMm`, and a summary line
  "remnants: N pieces, total X mm" in `report.md`.

### 4. Report + settings surface

- `report.md`: the jobs section states the inventory it planned against and how many bars of each
  length were consumed; the summary states total bars used per length.
- `plan.json`: add the consumed inventory and per-stock `remnantMm`. `PlanDocument.Load` ignores
  unknown keys (`PlanDocument.cs:378`) so this must not break `tpna export` — prove it.
- `AppSettings` / `SetupViewModel`: allow more than one stock row. **This is UI scope you may defer**:
  if you run short, keep the UI at one stock length and add a TODO comment naming this brief; the
  domain + CLI + report work is the load-bearing part. Say clearly in your report which you did.

## Rules that protect the existing behaviour

- `StockInventory.Unlimited(6000)` and the current `JobSettings(stockLengthMm: 6000, …)` construction
  must produce **byte-identical** `plan.json` for the SQ fixture:
  SHA-256 `6ee485e39b33d666cee8c263a883ae7045b1535e29b7cfd63cd6b1bdb21f26f2`.
  If Gap 1 already added end-cut keys, that hash will differ — then compare placement counts, stock
  counts and `report.md` totals instead and say so.
- Do not change the placement geometry, tolerances, or the common-cut merger.
- `TPNA_V2.Domain` stays pure.

## RED first

Paste the real `Failed!` line(s) for tests written before the change:

1. An inventory of `{6000, 3}` cannot place 5 × 4000 mm parts: 4 stocks' worth of material exists but
   only 3 bars → the extra parts are unplaced with a reason naming the shortage.
2. `{6000, 2} + {12000, 1}` places all parts and **consumes the short bar first** (assert which stock
   length each stock index used).
3. A part longer than every batch is unplaced with a reason naming the longest available stock.
4. `Unlimited(6000)` reproduces the current fixture result exactly.
5. Remnant vs waste: a stock with 400 mm left at a 300 mm threshold reports `remnantMm = 400` and
   `wasteMm = 0`; with 100 mm left, the reverse.
6. Total bars used per length equals the inventory consumption (no double counting).

## VERIFY — run and paste

```
dotnet build TPNA_V2.sln -c Release                 # 0 errors
dotnet test tests/TPNA_V2.Domain.Tests -c Release --nologo
dotnet test tests/TPNA_V2.Cli.Tests -c Release --nologo
```

Then the SQ fixture end-to-end and the hash comparison described above.

## Hard constraints

- Do NOT run `tests/TPNA_V2.Geometry.IntegrationTests` — the controller owns the gate.
- Do NOT modify `TestFiles/`.
- Never pipe a long command through `grep`/`tail`; redirect to a file and read it.
- No `dotnet format`.
- Do not weaken an existing assertion. `IsolatedWorkerRealTests.ProseJunkStepIsHandledInsideTheChildProcessOnly`
  is a known pre-existing failure — out of scope.
- Do not commit.

## Final report

Sub-plan path · changes per file with `file:line` · RED evidence · GREEN evidence · fixture hash /
count comparison · which of domain/CLI/report/UI you completed and which you deferred · deviations ·
anything unverified.
