# Brief — CL-1: a real Turkish Excel CSV is rejected (encoding, not headers)

Repo: `C:/Users/Berke/Desktop/TPNA_V2` · branch `feat/occtsharp` · HEAD `51646ba`
Shell: git-bash on Windows. Native tools take `C:/...` paths, not `/c/...`.
Read this brief in full before doing anything.

## MANDATORY FIRST STEP — your own plan

Before you edit ANY file under `src/` or `tests/`, write
`.hermes/plans/briefs/cl-1-subplan.md` with: the exact types/members you will change (`file:line`), how
you will detect and decode each encoding, the RED test names in write order with literal expected
values, cumulative suite totals, the rollback point, and the risks. Report that path.
Do not edit product code before that file exists.

## The bug (verified this session, with byte evidence)

Gap 2 added Turkish header aliases (`Dosya Adı`, `Sağ Kesim`, `Adet`, `Uzunluk`) and they work — **for
UTF-8 files**. But the reader hard-codes UTF-8:

```csharp
// src/TPNA_V2.Application/CuttingList.cs:85
string[] lines = File.ReadAllLines(path, Encoding.UTF8);
```

and **no codepage provider is registered anywhere** (`grep -rn "CodePagesEncodingProvider" src/` → empty).
So the file a Turkish shop actually produces — Excel's "CSV (Comma delimited)" on a Turkish Windows,
which is **cp1254 / Windows-1254**, not UTF-8 — decodes every accented character to `U+FFFD`:

```
real file bytes   : b'Dosya Ad\xfd;Adet;Uzunluk (mm);Sol Kesim;Sa\xf0 Kesim'
decoded as UTF-8  : 'Dosya Ad?;Adet;Uzunluk (mm);Sol Kesim;Sa? Kesim'   <- today: aliases never match
decoded as cp1254 : 'Dosya Adı;Adet;Uzunluk (mm);Sol Kesim;Sağ Kesim'   <- what the shop meant
```

`Dosya Adı` → `Dosya Ad?` and `Sağ Kesim` → `Sa? Kesim`, so the alias table misses and the operator gets
a "missing column" error on a file that looks correct in Excel. **This defeats the entire point of gap 2
for the user's actual locale**, so it is the highest-value remaining cutting-list item.

## What to build

### 1. Decode by detection, not by assumption

Read the file as **bytes** and decide the encoding, in this order:

1. **BOM** — UTF-8 BOM (`EF BB BF`), UTF-16 LE/BE BOMs. If a BOM is present, honour it exactly.
2. **Valid UTF-8?** — if the bytes decode as UTF-8 without any invalid sequence, it is UTF-8.
   (Pure ASCII is a subset, so this covers the existing fixtures and English lists unchanged.)
3. **Otherwise** — the bytes are not UTF-8, so they are some ANSI codepage. **A naive
   `Encoding.GetEncoding(0)` is NOT enough** — this machine reports system ANSI **1252 (windows-1252)**,
   and I verified that cp1254 bytes `0xFD` decode under cp1252 as `ý` (y-acute), not `ı` (dotless i):
   `Dosya Adı` would become `Dosya Adý` and the alias would *still* miss. So the fallback must choose
   the codepage by **whether it decodes the headers into known aliases**, not by what the OS reports.

   **Required approach — score the candidates against the alias table:**
   - Candidate list, ordered: the system ANSI codepage, then 1254 (Turkish), 1252 (Western),
     1250 (Central European), 1251 (Cyrillic), 1253 (Greek), 1257 (Baltic).
   - For each candidate, decode the header line and count how many **recognised header aliases** it
     yields (the alias table already exists from gap 2 — reuse it, do not duplicate it).
   - Pick the candidate with the most matches; `,`/`;` tie-break by the existing delimiter detector;
     if all score zero, fall back to the system ANSI codepage and let the normal "missing column"
     problem report fire.
   - This makes the detection **self-validating**: the file is decoded with the codepage that makes its
     own headers readable, which is exactly the property the operator cares about.
   - Record the decision and this reasoning in your sub-plan and in a code comment. If you find a
     simpler rule that provably works for cp1254 on an en-US machine, take it and say so.

   `System.Text.Encoding.CodePages` is available in the shared framework for `net10.0` — **verified by a
   controller probe on this machine**: `Encoding.RegisterProvider(CodePagesEncodingProvider.Instance)`
   compiles and `Encoding.GetEncoding(1254)` works **with no PackageReference**. Do not add a package.

### 2. Report the encoding you used

When the fallback fires, the report/CLI should say so once — e.g. a line naming the detected encoding —
so a future mystery is diagnosable instead of silent. Keep it out of the deterministic artifacts
(`plan.json`) unless it belongs there; `report.md` is a reasonable place. Do not add a timestamp.

### 3. Do not regress the UTF-8 path

The four existing fixtures are UTF-8 (with and without BOM) and must produce **byte-identical**
`plan.json` and `report.md`. Capture both hashes before your change and compare after; a difference is a
defect, not progress.

## RED first — TDD, no exceptions

Write failing tests first, paste the real `Failed!` line(s).

1. **A cp1254 bytes file with Turkish headers loads** — write the bytes (not a string!) to a temp file
   under `out/cl1/` and assert the rows parse: `Dosya Adı`, `Sağ Kesim`, `Uzunluk (mm)`, `Adet`. This is
   the bug; it must fail before the fix.
   **Note the machine trap:** this box is en-US with system ANSI 1252, so a naive system-codepage
   fallback decodes `0xFD` as `ý` and this test would still fail — that is exactly what it is for.
2. **A UTF-8 BOM file still loads** (existing behaviour).
3. **A UTF-8 no-BOM file with Turkish headers still loads** (gap 2 behaviour).
4. **Pure ASCII still loads identically** (the common case must not become slower or different).
5. **An UTF-16 LE file with BOM loads** (Excel's "Unicode Text" export is tab-separated, but a UTF-16
   CSV exists in the wild — decide whether to support it and say so; if you skip it, say why).
6. **Genuinely invalid bytes** (e.g. `0xFF 0xFE` garbage mid-line) either decode sanely or produce a
   problem naming the line — never a silent empty row.
7. **Determinism**: the same cp1254 file parsed twice gives identical rows.

Prove each new assertion bites: mutate the detection (e.g. force `Encoding.UTF8`) and paste the failure.

## Baseline — measure, do not trust

At HEAD `51646ba`: Domain **170**, Import **76**, Cli **89**, Recognition.Isolation **68**, Desktop
**37**, Geometry.Integration **115** (114 pass + the known pre-existing failure).

Run **Cli** and **Import** suites (the reader is exercised from both). **Do NOT run the
Geometry.IntegrationTests suite** — the controller owns that gate. Report your own measured baseline.

## VERIFY — run and paste

```
dotnet build TPNA_V2.sln -c Release                 # 0 errors
dotnet test tests/TPNA_V2.Cli.Tests -c Release --nologo
dotnet test tests/TPNA_V2.Geometry.ImportTests -c Release --nologo
```

Then prove it end to end with a real cp1254 file you create under `out/cl1/` (NOT under `TestFiles/`):

```
# from git-bash, produce genuine cp1254 bytes
python -c "open('out/cl1/tr.csv','wb').write('Dosya Adı;Adet;Uzunluk (mm);Sol Kesim;Sağ Kesim\r\nP1-40x60x3.2 x 2.SLDPRT;2;3460,0;90;90\r\n'.encode('cp1254'))"

dotnet run --project src/TPNA_V2.Cli -c Release -- nest \
  --parts "TestFiles/60x40x3.2RectangularTubeStairChasisParts/naming/STEP" \
  --cutting-list out/cl1/tr.csv --stock 12000 --gap 3 --kerf 0 --out out/cl1/run
```

It must find the parts and nest. Paste the summary line, and paste the same run against the
**UTF-8 twin** to show the two produce identical `plan.json`.

## Hard constraints

- **Do not add a NuGet package** to any project. If the codepage provider needs one, stop and report.
- **Do not modify `TestFiles/`.**
- Do not change the alias table, the delimiter detection, the decimal-comma rules, or the problem
  reporting from gap 2 — this is encoding only. If you believe an alias is also wrong, report it
  instead of changing it in this task.
- Do not touch the nesting kernel, tolerances, or measurement code.
- Never pipe a long command through `grep`/`tail`; redirect to a file and read it.
- No `dotnet format`. Format your own hunks by hand.
- Do not weaken an existing assertion. `IsolatedWorkerRealTests.ProseJunkStepIsHandledInsideTheChildProcessOnly`
  is a known pre-existing failure — out of scope.
- **Do not commit.** The controller commits after review.

## Final report format

1. Sub-plan path.
2. Changes per file with `file:line`.
3. Your encoding-detection decision and why (including whether the provider needed a package).
4. RED evidence: the exact `Failed!` line(s), plus the mutation proof.
5. GREEN evidence: exact `Passed!` lines per suite.
6. The cp1254 end-to-end summary line, and the UTF-8-twin hash comparison.
7. Fixture hash comparison (before vs after).
8. Deviations and anything unverified.
