# CL-1 sub-plan — decode a real Turkish Excel CSV (cp1254), not just UTF-8

Brief: `.hermes/plans/briefs/cl-1.md` (read in full).
Repo `C:/Users/Berke/Desktop/TPNA_V2`, branch `feat/occtsharp`, HEAD `731d831`.
Owner files: `src/TPNA_V2.Application/CuttingList.cs`,
`tests/TPNA_V2.Cli.Tests/CuttingListFormatTests.cs`.
Never touched: `src/TPNA_V2.Application/AppSettings.cs`, `src/TPNA_V2.Desktop/**`,
`tests/TPNA_V2.Desktop.Tests/**` (another subagent, in flight).

## 0. Measured baseline (this session, before any edit)

| Suite | Result |
|---|---|
| `TPNA_V2.Cli.Tests` | `Passed! - Failed: 0, Passed: 89, Skipped: 0, Total: 89` |
| `TPNA_V2.Geometry.ImportTests` | 76 (measured below, before edit) |
| Domain / Recognition.Isolation / Desktop | not mine to re-baseline; controller's numbers 170 / 68 / 37 stand |

`dotnet build TPNA_V2.sln -c Release` **currently fails 0-error only in
`tests/TPNA_V2.Cli.Tests/AppSettingsStoreTests.cs`** (the other subagent's RED phase: it
references `AppSettings.StockBatches` / `RemnantThresholdMm`, which do not exist yet). That is
not my file. `dotnet build src/TPNA_V2.Cli -c Release` succeeds, so the CLI end-to-end run and
the product-side build are verifiable now; the Cli.Tests gate is retried until that file
compiles.

Bug reproduced on HEAD, real bytes, real CLI (evidence in section 6).

## 1. Encoding detection — the decision and why

`Encoding.GetEncoding(0)` is **not** a valid fallback here. Probe (`out/cl1/probe`, no
PackageReference, net10.0):

```
Culture=en-US  ANSICodePage(culture)=1252  GetEncoding(0)=windows-1252
1252 -> 'Dosya Adý'   1254 -> 'Dosya Adı'   1250 -> 'Dosya Adý'
1251 -> 'Dosya Adэ'   1253 -> 'Dosya Adύ'   1257 -> 'Dosya Adż'
```

`0xFD` is `ý` (U+00FD, y-acute) under this box's ANSI 1252 and `ı` (U+0131, dotless i) only
under 1254; `0xF0` is `ğ` only under 1254. So the fallback must pick the codepage by **how many
recognised header aliases it decodes**, exactly as the brief requires. That rule is
self-validating: the file is decoded with the codepage that makes its own headers readable.

`CodePagesEncodingProvider` needs **no PackageReference** on net10.0 — confirmed twice: the
controller's probe and my own (`System.Text.Encoding.CodePages.dll` ships in
`Microsoft.NETCore.App`). `Encoding.RegisterProvider(CodePagesEncodingProvider.Instance)` then
`Encoding.GetEncoding(1254)` both work in a bare net10.0 project.

### Algorithm (`CuttingList.ResolveEncoding(byte[] bytes, out string? codepage)`)

Order is fixed by the brief:

1. **BOM wins.** `EF BB BF` → UTF-8; `FF FE` → UTF-16 LE; `FE FF` → UTF-16 BE. Honour exactly.
2. **Valid UTF-8?** Decode with `new UTF8Encoding(false, throwOnInvalidBytes: true)`; no
   `DecoderFallbackException` over the **whole file** → UTF-8. Pure ASCII is a subset, so this
   covers every existing fixture and every English list with no fallback at all.
3. **Otherwise ANSI, chosen by header score.** Candidates in order: system ANSI codepage
   (`Encoding.GetEncoding(0).CodePage`, skipped when it is 65001/UTF-8 or unavailable), then
   1254, 1252, 1250, 1251, 1253, 1257 (duplicates dropped). For each candidate:
   - take the header bytes (up to the first `\r`/`\n`),
   - decode, `TrimStart('\uFEFF')`,
   - `DetectDelimiter(...)` (existing, unchanged) then `SplitCsv(...)` (existing, unchanged),
   - `Fold(cell)` each cell and look it up in the **existing** `AliasIndex` (existing,
     unchanged — no second alias table),
   - score = **number of distinct concepts matched** (so a repeated header cannot inflate it).
   Highest score wins; a tie keeps the earlier candidate, i.e. the system ANSI codepage. If every
   candidate scores 0, the system ANSI codepage is used and the ordinary "missing column" report
   fires — the file is not silently guessed at.

   The `,`/`;` tie-break the brief mentions is already inside `DetectDelimiter` (it is called
   per candidate, on that candidate's own decoded header), so a candidate only scores through
   the delimiter interpretation that candidate actually produces.

4. **Decoding the file** stays `File.ReadAllLines(path, encoding)` — deliberately, not a
   hand-rolled line splitter: `StreamReader` with `detectEncodingFromByteOrderMarks: true` gives
   the exact `\r\n` / `\n` / `\r` and BOM semantics the current code already has, so the UTF-8
   path cannot drift. `File.ReadAllBytes` is only used to *decide*.

Cost: one extra read + one validating decode of a file that is a few KB. Accepted; recorded as a
risk below.

### Why not a simpler rule

"Use 1254 whenever the bytes are not UTF-8" would corrupt a genuine cp1252 Greek/Cyrillic list
and would break the brief's "if all score zero, fall back to system ANSI". "Use the system ANSI
codepage" is precisely the disproved trap. Scoring is the only rule in the brief that both works
on this en-US box and degrades to today's behaviour for unknown files.

## 2. Exact changes (file:line as of HEAD)

### A. `src/TPNA_V2.Application/CuttingList.cs`

| Where | Change |
|---|---|
| `:1-2` | usings unchanged (`System.Text` already present). |
| `:34` `public static class CuttingList` | add a **static constructor** that calls `Encoding.RegisterProvider(CodePagesEncodingProvider.Instance)` — the provider must exist before any `GetEncoding(1254)`; idempotent. |
| `:72-76` `TryLoad(...)` | keep the 3-arg signature as a forwarding overload; add `TryLoad(string path, out rows, out problems, out string? sourceEncoding)`. `sourceEncoding` is the detected codepage WebName (`"windows-1254"`) **only when the ANSI fallback fired**, `null` for BOM/UTF-8. |
| `:85` `File.ReadAllLines(path, Encoding.UTF8)` | replaced by `string[] lines = File.ReadAllLines(path, encoding);` where `Encoding encoding = ResolveEncoding(File.ReadAllBytes(path), out string? codepage);` and `sourceEncoding = codepage;`. |
| `:202-212` `Load(...)` | add `Load(string path, out string? sourceEncoding)` forwarding overload; the existing `Load(path)` keeps its exact message behaviour (`Load` forwards through the new `TryLoad` so there is one code path). |
| after `:212` | new private members: `SystemAnsiCodepage()`, `ResolveEncoding(byte[], out string?)`, `IsValidUtf8(byte[])`, `HeaderScore(Encoding, byte[])`, `HeaderByteLength(byte[])`, and `static readonly int[] AnsiCodepageCandidates = { 1254, 1252, 1250, 1251, 1253, 1257 }`, `static readonly UTF8Encoding StrictUtf8`. |
| `:214-224` `BuildAliasIndex`, `:231-252` `Fold`, `:259-260` `DetectDelimiter`, `:308-334` `SplitCsv` | **unchanged.** The scoring reuses them. The alias table at `:52-66` is not touched. |

### B. `src/TPNA_V2.Application/PrototypeResult.cs` (additive, 3 lines)

`:85-91` `PrototypeResult` gains a non-positional `public string? SourceEncoding { get; init; }`
in the record body (beside `TotalStocks` etc.). Non-positional on purpose: every existing
`new PrototypeResult(a,b,c,d,e)` (Desktop `SelfTest.cs:168`, 12 test sites) keeps compiling and
`Deconstruct` is unchanged.

### C. `src/TPNA_V2.Application/PrototypeRunner.cs` (:42)

`IReadOnlyList<CuttingListRow> rows = CuttingList.Load(options.CuttingListPath, out string? encoding);`
and `:204` becomes `new PrototypeResult(...) { SourceEncoding = encoding }`.

### D. `src/TPNA_V2.Application/ReportWriter.cs` (after :38, 1 guarded line)

```csharp
if (result.SourceEncoding is { Length: > 0 } sourceEncoding)
    sb.AppendLine($"- cutting list encoding: **{Escape(sourceEncoding)}** (the list is not UTF-8; " +
                  "decoded with the codepage whose header names matched)");
```

**Not** in `Json()` — `plan.json` stays byte-identical between a cp1254 list and its UTF-8 twin,
which the brief's VERIFY step requires. `null` for every UTF-8 file, so every existing
`report.md` is byte-identical (section 5 proves it).

### E. `tests/TPNA_V2.Cli.Tests/CuttingListFormatTests.cs`

Tests 1-7 added first (compilable against today's API → real RED). Tests 8-9 added in slice 2,
after `PrototypeResult.SourceEncoding` exists but before `ReportWriter` renders it (RED at
runtime, not at compile time).

## 3. RED tests in write order, with literal expected values

Helper: `WriteBytes(byte[])` (writes raw bytes to a temp file and registers cleanup) plus
`Cp1254()` which registers the provider and returns `Encoding.GetEncoding(1254)`.

Slice 1 — added against unmodified product code:

1. **`A_cp1254_file_from_a_Turkish_Excel_loads_every_row`** — RED.
   Bytes = `"Dosya Adı;Adet;Uzunluk (mm);Sol Kesim;Sağ Kesim\r\nP1-40x60x3.2 x 2.SLDPRT;2;3460,0;90;90\r\nP2-40x60x3.2 x 2.SLDPRT;1;4368,5;27,07;62,93\r\n"` encoded with **`Encoding.GetEncoding(1254)`** (real `0xFD`, `0xF0` in the file).
   Expects: `rows.Count == 2`; `rows[0] == ("P1-40x60x3.2 x 2.SLDPRT", "", 2, 3460.0, "90", "90")`;
   `rows[1].LengthMm == 4368.5`; `rows[1].LeftEndCut == "27,07"` (verbatim, never "fixed").
   Today: `InvalidDataException` "has 2 problem(s) … line 1, column 'file name'".
2. **`A_UTF-8_BOM_file_with_Turkish_headers_still_loads`** — lock (gap-2 behaviour, now explicit).
   `EF BB BF` + same header. Expects `rows.Count == 2`, `rows[0].FileName == "P1-40x60x3.2 x 2.SLDPRT"`, `rows[0].Quantity == 2`, `rows[0].LengthMm == 3460.0`.
3. **`A_UTF-8_no_BOM_file_with_Turkish_headers_still_loads`** — lock. Same bytes minus the BOM; identical expectations.
4. **`A_pure_ASCII_file_still_loads_identically`** — lock. `"File Name,Qty,Part Length,Left End Cut,Right End Cut\r\nP1.SLDPRT,2,260,90,90\r\n"`; expects one row with `Profile == ""`, `LengthMm == 260.0`.
5. **`A_UTF-16_LE_file_with_a_BOM_loads`** — lock, and **supported** (decided, not skipped):
   it already works today because `File.ReadAllLines` detects the BOM; the test pins that a
   future manual decoder keeps it. `"\uFEFFDosya Adı;Adet;Uzunluk;Sol Kesim;Sağ Kesim\r\nP1.SLDPRT;2;260;90;90\r\n"` written with `new UnicodeEncoding(false, true)`; expects one row, `FileName == "P1.SLDPRT"`, `LengthMm == 260.0`, `Quantity == 2`.
6. **`Garbage_bytes_in_a_field_name_the_line_instead_of_vanishing`** — brief item 6 (`0xFF 0xFE`
   garbage mid-line). Header ASCII `"File Name;Quantity;Part Length;Left End Cut;Right End Cut"`,
   row `"P1.SLDPRT;"` + bytes `FF FE` + `";260;90;90"`. Expects `TryLoad == false`,
   `rows` empty, exactly one problem with `Line == 2`, `Column == "Quantity"`, reason containing
   `"positive integer"` — never a silently empty row.
7. **`The_same_cp1254_file_parsed_twice_yields_identical_rows`** — RED (determinism).
   The same bytes as test 1 parsed three times; expects the three `"{FileName}/{Quantity}/{LengthMm}/{LeftEndCut}/{RightEndCut}"` joins to be equal to each other and to `"P1-40x60x3.2 x 2.SLDPRT/2/3460/90/90|P2-40x60x3.2 x 2.SLDPRT/1/4368.5/27,07/62,93"`.

Slice 2 — added once `PrototypeResult.SourceEncoding` exists, before `ReportWriter` uses it:

8. **`The_reader_reports_the_codepage_only_when_the_UTF-8_path_failed`** — RED at runtime
   (`Assert.Equal("windows-1254", noted)` fails while the out param is always null).
   cp1254 bytes → `sourceEncoding == "windows-1254"`; UTF-8 no-BOM bytes → `sourceEncoding is null`; UTF-8 BOM bytes → `null`.
9. **`The_report_names_the_detected_codepage_when_the_list_was_not_UTF-8`** — RED at runtime
   (`report.md` lacks the line). Hand-built `PrototypeResult` with `SourceEncoding = "windows-1254"`
   → `report.md` contains `"- cutting list encoding: **windows-1254**"`; the same result with
   `SourceEncoding = null` → does **not** contain `"cutting list encoding"`, and
   `plan.json` never contains `"windows-1254"` either way.

Mutation proof (after GREEN): force `ResolveEncoding` to return `Encoding.UTF8` unconditionally →
tests 1, 7, 8 must fail; then force it to return the system ANSI codepage (`GetEncoding(0)`) →
tests 1, 7 must still fail (the brief's trap, as a regression test). Paste both runs.

## 4. Cumulative suite totals

| Suite | before | projected after (+9)` | gate |
|---|---|---|---|
| Cli.Tests | 89 | **98** | must pass |
| Geometry.ImportTests | 76 | 76 (no test added there; reader exercised indirectly) | must pass |
| Geometry.IntegrationTests | 115 | not run — controller owns it | — |

`+9` assumes the other subagent's `AppSettingsStoreTests.cs` edits do not change the Cli count;
the number I report at the end is the **measured** one and I will state both.

## 5. Byte-identical proof plan (UTF-8 must not move)

1. **Before** the change: `dotnet run --project src/TPNA_V2.Cli -c Release` for all **five**
   `TestFiles/*/naming` groups → `out/cl1/before/<group>/{plan.json,report.md}`; SHA-256 of both
   recorded in `out/cl1/before-hashes.json`. Fixture CSVs are all `EF BB BF` (verified with xxd).
2. **After**: same five runs → `out/cl1/after/<group>/…`; SHA-256 compared by script. A single
   differing hash is a defect.
3. Also `TestFiles/` file hashes themselves, before vs after (`git status --porcelain TestFiles/`
   must stay empty).

## 6. End-to-end proof plan (cp1254)

```
python -c "open('out/cl1/tr.csv','wb').write('Dosya Adı;Adet;Uzunluk (mm);Sol Kesim;Sağ Kesim\r\nP1-40x60x3.2 x 2.SLDPRT;2;3460,0;90;90\r\n'.encode('cp1254'))"
dotnet run --project src/TPNA_V2.Cli -c Release -- nest \
  --parts "TestFiles/60x40x3.2RectangularTubeStairChasisParts/naming/STEP" \
  --cutting-list out/cl1/tr.csv --stock 12000 --gap 3 --kerf 0 --out out/cl1/run
```
plus the UTF-8 twin `out/cl1/tr-utf8.csv` (same text, `utf-8` encoded) → `out/cl1/run-utf8`;
`plan.json` must be **identical** (byte-for-byte, so the encoding line stays out of it) and the
two `report.md` must differ only by the one encoding line.

Already captured on HEAD, this session (the bug, real bytes, real CLI — exit code 2):
`out/cl1/tr.csv` = `b'Dosya Ad\xfd;Adet;Uzunluk (mm);Sol Kesim;Sa\xf0 Kesim\r\n…'`, and

```
error: cutting list '…\out\cl1\tr.csv' has 2 problem(s):
  line 1, column 'file name': missing column; looked for File Name, Filename, File, Dosya Adı, Dosya
  line 1, column 'right end cut': missing column; looked for Right End Cut, Sağ Kesim, Sağ Uç
```

## 7. Rollback point

Single revert point: `git checkout -- src/TPNA_V2.Application/CuttingList.cs
src/TPNA_V2.Application/PrototypeResult.cs src/TPNA_V2.Application/PrototypeRunner.cs
src/TPNA_V2.Application/ReportWriter.cs tests/TPNA_V2.Cli.Tests/CuttingListFormatTests.cs`
(HEAD `731d831`) and delete this sub-plan. No schema, no format, no data migration; everything
under `out/cl1/` is git-ignored and disposable. Nothing is committed.

## 8. Risks and mitigations

| Risk | Mitigation |
|---|---|
| The other subagent is mid-RED in `tests/TPNA_V2.Cli.Tests/AppSettingsStoreTests.cs`, so the Cli.Tests project does not compile right now. | Never edit it. Build/run the product via `src/TPNA_V2.Cli`, keep a probe harness for pre-fix evidence, retry the suite after ~60-90 s; report it if it never clears. |
| Header-only scoring: an ASCII header plus cp1254 text only in the **body** (e.g. a filename with `ı`) ties at every candidate and resolves to system ANSI 1252, so `ı` renders as `ý`. | Documented in the code comment and the sub-plan. Rows still load (today they are `U+FFFD`), so it is strictly better; the brief pins the rule to the headers. |
| Two reads of the file (bytes for detection, `ReadAllLines` for lines). | Files are KB-sized; correctness of the existing line/BOM semantics is worth it. Stated in the comment. |
| `Encoding.GetEncoding(0)` is culture-dependent (1254 on a Turkish box, 1252 here). | Both are candidates and the *score* decides, so behaviour is host-independent for a readable file; only the all-zero-score fallback differs by host, which is exactly the "let the missing-column report fire" case. |
| A cp1254 file whose header uses only ASCII aliases would tie and pick 1252. | Same as row 2: headers are readable under 1252, so nothing is lost; body text is the only exposure. |
| `PrototypeResult` is constructed by the Desktop project (not mine). | Additive non-positional `init` property; no ctor/Deconstruct change. |
| Ordering of `Encoding.RegisterProvider` vs first `GetEncoding` call. | Static constructor on `CuttingList`; provider registration is process-wide and idempotent. |

## 9. Order of work

1. This sub-plan (done before any `src/` or `tests/` edit).
2. Slice 1 tests → run → paste real `Failed!` lines.
3. `CuttingList` detection → run → GREEN.
4. `PrototypeResult.SourceEncoding` → slice 2 tests → RED at runtime → `PrototypeRunner` +
   `ReportWriter` → GREEN.
5. Mutation proof, five-fixture hash comparison, cp1254 end-to-end + UTF-8 twin.
6. Report per the brief's final-report format. No commit.
