# Brief — Gap 2: real customer cutting lists fail to load

Repo: `C:/Users/Berke/Desktop/TPNA_V2` · branch `feat/occtsharp` · read this brief in full.
Shell: git-bash on Windows; native tools take `C:/...` paths.

## MANDATORY FIRST STEP — your own plan

Before any edit under `src/` or `tests/`, write `.hermes/plans/briefs/gap-2-subplan.md` with the exact
types/members you will change (`file:line`), RED test names in order, expected cumulative suite
totals, rollback point and risks. Report the path. Do not edit product code before it exists.

## What is broken (verified)

`src/TPNA_V2.Application/CuttingList.cs` accepts exactly six headers, matched case-insensitively:

```
"File Name", "Profile", "Quantity", "Part Length", "Left End Cut", "Right End Cut"
```

and throws `InvalidDataException` if any is missing (`CuttingList.cs:22-47`). `SplitCsv`
(`CuttingList.cs:99-124`) only splits on `,`. Numeric parsing uses
`NumberStyles.Float` + `CultureInfo.InvariantCulture` (`CuttingList.cs:60-67`), so `54,14` fails.

A real shop PartTable routinely differs: `Qty`, `Length`, `Adet` / `Adedi` / `Uzunluk` / `Kesim` on a
Turkish list, `;` as the separator (Excel in a European locale writes semicolons), decimal commas, a
BOM (already handled by `TrimStart('\uFEFF')`), or **no `Profile` column at all** — the tool derives
the profile from the geometry and should not require it.

Right now any of those is a hard error and the job cannot start. For a workshop tool the first thing
a customer does is feed it their own spreadsheet.

## What to build

1. **Header aliases**, one table, case- and whitespace-insensitive, with an error that names the
   missing concept and the columns it looked for. Suggested minimum:
   - file name: `File Name`, `Filename`, `Dosya Adı`, `Dosya`
   - quantity: `Quantity`, `Qty`, `Adet`, `Adedi`, `Adet (Adet)`
   - length: `Part Length`, `Length`, `Uzunluk`, `Uzunluk (mm)`, `Kesim Uzunluğu`
   - profile: **optional** — may be absent entirely
   - left/right end cut: `Left End Cut`, `Right End Cut`, `Sol Kesim`, `Sağ Kesim`, `Sol Uç`, `Sağ Uç`
   Aliases are a contract: assert each one maps to the intended field in a table-driven test.
2. **Delimiter detection** — choose `,` or `;` from the header line (count occurrences outside
   quotes, pick the one that splits into more fields; `,` wins ties). Quote handling must keep working
   for both.
3. **Decimal comma tolerance** — a numeric field written `54,14` must parse as `54.14`. Do not
   globally replace `,` with `.` in the line (that would corrupt a `,`-delimited file); normalise
   **per numeric field** only.
4. **Dry-run validation** — the job must report every row it cannot bind *by line number and reason*,
   rather than throwing on the first. Add a `TryLoad`-style API returning either the rows or
   `IReadOnlyList<CuttingListProblem>` with `{ int Line, string Column, string Reason }`, and wire it
   so the CLI prints all problems before nesting starts. Keep the hard-throwing `Load` for callers
   that want it, or make `Load` throw an aggregate that contains every problem — your call, but the
   operator must see **all** bad rows in one pass, not one per run.
5. Keep the duplicate-row guard (`CuttingList.cs:78-88`) working through the new API.

## Things that must NOT change

- The six-column **fixture** PartTables under `TestFiles/` must keep parsing exactly as they do now.
  Verify by running the SQ and 60×40 fixtures and comparing the resulting `plan.json` to the
  controller's hashes after your change: SQ `plan.json` SHA-256 is
  `6ee485e39b33d666cee8c263a883ae7045b1535e29b7cfd63cd6b1bdb21f26f2`. **If your change alters that
  hash, you have changed parsing behaviour and you must stop and explain why.** (If Gap 1 has already
  added end-cut keys to `plan.json` by the time you run, this hash will legitimately differ — in that
  case compare `report.md`'s totals and the stock/placement counts instead and say so in your report.)
- Values are **expectations**, never recognition answers — do not start trusting the cutting list over
  the measured geometry.
- Do not modify `TestFiles/`.

## RED first

Write failing tests before the change and paste the real `Failed!` line(s):

1. Semicolon-delimited file with `Adet` / `Uzunluk` headers loads the expected row count and values.
2. Decimal comma: a length `54,14` in a `;`-file parses to `54.14` — assert the literal double.
3. No `Profile` column at all → loads, with `Profile` empty, and the job still runs.
4. Mixed/unknown header → a problem naming the **line and the fuzzy column**, not a stack trace, and
   the other valid rows are still reported.
5. Two bad rows in one file → **both** problems returned in one call.
6. A file that is ambiguous (both `,` and `;` present) resolves deterministically to the same delimiter
   on two runs.

## VERIFY — run and paste

```
dotnet build TPNA_V2.sln -c Release                 # 0 errors
dotnet test tests/TPNA_V2.Cli.Tests -c Release --nologo
dotnet test tests/TPNA_V2.Application... (if such a project exists; otherwise the suites above)
```

Then a real end-to-end with a messy file you create under `out/gap2/` (NOT under `TestFiles/`):
copy the 60×40 PartTable, convert it to `;` + Turkish headers + decimal commas, run `tpna nest` against
it, and paste the summary line. This is the proof the feature works for a real customer file.

## Hard constraints

- Do NOT run `tests/TPNA_V2.Geometry.IntegrationTests` — the controller owns the gate.
- Never pipe a long command through `grep`/`tail`; redirect to a file and read it.
- No `dotnet format`; format your own hunks by hand.
- Do not change the nesting kernel, tolerances, or any measurement code.
- Do not weaken an existing assertion. `IsolatedWorkerRealTests.ProseJunkStepIsHandledInsideTheChildProcessOnly`
  is a known pre-existing failure — out of scope.
- Do not commit.

## Final report

Sub-plan path · changes per file with `file:line` · RED evidence · GREEN evidence per suite · the
messy-file end-to-end summary line · the fixture hash comparison · deviations · anything unverified.
