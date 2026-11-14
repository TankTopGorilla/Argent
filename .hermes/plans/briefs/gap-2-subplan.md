# Gap 2 sub-plan — cutting-list reader accepts real customer PartTables

Branch `feat/occtsharp`, base commit `029bfbe`. Authoritative brief: `.hermes/plans/briefs/gap-2.md`.

## 1. Verified starting facts (file:line)

- `src/TPNA_V2.Application/CuttingList.cs:22-25` — `RequiredColumns` hard-codes the six English
  headers; `:38-46` throws `InvalidDataException` on the first missing one.
- `:37` and `:53` call `SplitCsv(string)`; `:95-121` splits on `','` only.
- `:60-64` parse with `NumberStyles.Integer` / `NumberStyles.Float` + `CultureInfo.InvariantCulture`,
  so `54,14` fails.
- `:78-88` duplicate-row guard, keyed on `Path.GetFileNameWithoutExtension`, throws.
- `src/TPNA_V2.Application/PrototypeRunner.cs:36` — the only `Load` caller in the pipeline.
- `src/TPNA_V2.Cli/Program.cs:55-75` — `try { RunAsync … } catch (Exception ex) { "error: " + ex.Message; return 2; }`.
  Today one bad row = one error line and no overview.
- Existing tests: `tests/TPNA_V2.Cli.Tests/CuttingListTests.cs` (3 facts) — they only require
  `InvalidDataException` on a missing column / non-positive quantity, both stay true.
- No `TPNA_V2.Application.Tests` project exists; `TPNA_V2.Cli.Tests` already references the
  Application project, so the new reader tests live there.

## 2. Types and members to add / change

### `src/TPNA_V2.Application/CuttingList.cs` (rewritten, public `Load` signature unchanged)

| Member | Lands at (post-change) | Behaviour |
|---|---|---|
| `public sealed record CuttingListProblem(int Line, string Column, string Reason)` | ~:8-20 | One bind failure. `ToString()` → `line 3, column 'Uzunluk': …`; `Line == 0` prints `file, column …` (file-level problems). |
| `public sealed class CuttingListException : InvalidDataException` | ~:22-40 | Carries `string Path` and `IReadOnlyList<CuttingListProblem> Problems`; `Message` lists every problem one per line. Derives from `InvalidDataException` so every existing `Assert.Throws<InvalidDataException>` keeps passing. |
| `public static bool TryLoad(string path, out IReadOnlyList<CuttingListRow> rows, out IReadOnlyList<CuttingListProblem> problems)` | ~:55-75 | Dry run. `rows` = every row that bound; `problems` = every failure; `true` iff `problems.Count == 0`. Never throws for data problems (still throws `ArgumentException`/`FileNotFoundException` for a bad path). |
| `public static IReadOnlyList<CuttingListRow> Load(string path)` | ~:45-53 | `TryLoad` + throw `CuttingListException` with all problems. Same signature/behaviour contract as today, now multi-problem. |
| `private enum CuttingListConcept { FileName, Profile, Quantity, Length, LeftEndCut, RightEndCut }` | ~:77-86 | The six concepts; `Profile` is the only optional one. |
| `private static readonly ColumnSpec[] ColumnSpecs` | ~:88-120 | One alias table (below). |
| `private static string Fold(string header)` | ~:122-140 | Trim, NBSP/NNBSP → space, drop trailing `.`/`:`/`*`, remove all whitespace, fold Turkish diacritics (`İ I ı→i`, `Ş→s`, `Ğ→g`, `Ü→u`, `Ö→o`, `Ç→c`), `ToLowerInvariant`. |
| `private static char DetectDelimiter(string headerLine)` | ~:142-150 | `SplitCsv(header, ',')` vs `SplitCsv(header, ';')`, the one with more fields wins, `','` on a tie. Deterministic by construction. |
| `private static string[] SplitCsv(string line, char delimiter)` | ~:152-178 | Current quote-aware loop with `delimiter` parameter; quotes still suppressed from output. |
| `private static bool TryParseQuantity(string raw, out int value)` | ~:180-192 | Per-field normalise then `NumberStyles.Float`; integral, `>= 1`, `<= int.MaxValue`. |
| `private static bool TryParseLength(string raw, out double value)` | ~:194-204 | Per-field normalise then `NumberStyles.Float`; `> 0`, finite. |
| `private static string NormaliseNumber(string raw)` | ~:206-230 | Trim, strip spaces/NBSP/NNBSP, thin-space thousands. Only `,` → decimal; `1.234,56` → `1234.56`; `1,234.56` → `1234.56`; a lone `.` untouched. **Applied per field, never to the line.** |

Alias table (one table, folded keys; the error prints the concept and this list):

```
file name      File Name, Filename, File, Dosya Adı, Dosya                    (required)
profile        Profile, Profil, Profil Adı                                     (optional)
quantity       Quantity, Qty, Adet, Adedi, Adet (Adet)                         (required)
part length    Part Length, Length, Uzunluk, Uzunluk (mm), Kesim Uzunluğu,
               Part Length (mm), Length (mm)                                   (required)
left end cut   Left End Cut, Sol Kesim, Sol Uç                                 (required)
right end cut  Right End Cut, Sağ Kesim, Sağ Uç                                (required)
```

Bare `Kesim` is deliberately **not** aliased: in the TODO it names the length column
(`Kesim Uzunluğu`), while `Sol Kesim`/`Sağ Kesim` name the ends — a bare `Kesim` is ambiguous and
guessing would silently read the wrong number. It appears in the missing-column error text instead.

Problem rows produced by `TryLoad`:
- missing required concept → `Line = 1`, `Column = <concept>`, reason names the aliases tried.
- unknown header cells → ignored (real lists carry Notes/Price columns); only *missing concepts* fail.
- short row → `Line`, `Column = ""`, `expected N fields, got M`.
- bad quantity / length / empty file name → `Line`, `Column = <header text as written>`, reason.
- duplicate stem → one problem per repeat, `Line`, `Column = <file-name header>`, reason names the first line.
- `< 2` lines / zero usable rows → `Line = 0` file-level problem.

### `src/TPNA_V2.Cli/Program.cs:71-75`

Add `catch (CuttingListException ex)` **before** the generic catch: writes
`error: cutting list '<path>' has N problem(s):` then one indented line per problem to stderr and
returns 2. This is the operator-facing dry run: it happens inside `PrototypeRunner.RunAsync` before
recognition/nesting starts, and now shows every bad row in one pass.

### `tests/TPNA_V2.Cli.Tests/CuttingListFormatTests.cs` (new file)

No existing test is edited, weakened or deleted.

## 3. RED tests, in the order written

1. `A_semicolon_file_with_Turkish_headers_loads_every_row`
2. `A_decimal_comma_length_parses_as_a_decimal_point` (`54,14` → literal `54.14`)
3. `A_quoted_decimal_comma_in_a_comma_delimited_file_still_parses` (proves per-field normalise)
4. `A_missing_Profile_column_is_accepted_and_leaves_Profile_empty`
5. `An_unknown_quantity_header_names_the_concept_and_the_aliases_it_looked_for`
6. `A_bad_row_names_its_line_and_its_column_and_the_valid_rows_survive`
7. `Two_bad_rows_are_both_reported_in_one_call`
8. `An_ambiguous_file_resolves_to_the_same_delimiter_on_every_run` (+ comma-wins-tie case)
9. `Every_documented_alias_maps_to_its_field` (table-driven over the whole alias set)
10. `A_duplicate_stem_is_reported_through_TryLoad`
11. `The_real_SQ_cutting_list_loads_identically_through_TryLoad` (fixture guard)

## 4. Expected suite totals

| Suite | At 029bfbe | Expected after |
|---|---:|---:|
| Domain | 159 | 159 |
| Geometry.Import | 64 | 64 |
| Cli | 65 | 76 (+11 new facts, measured) |
| Recognition.Isolation | 68 | 68 |
| Desktop | 37 | 37 |

`Geometry.IntegrationTests` (115) is the controller's gate — not run.

## 5. Rollback point

`029bfbe`. Revert = `git checkout 029bfbe -- src/TPNA_V2.Application/CuttingList.cs src/TPNA_V2.Cli/Program.cs`
and delete `tests/TPNA_V2.Cli.Tests/CuttingListFormatTests.cs`. Nothing else is touched; no fixture file
under `TestFiles/` is written.

## 6. Risks / mitigations

- **Fixture drift** — the six-column files must parse byte-identically. Mitigation: run the SQ fixture
  at HEAD *before* the change into `out/gap2/baseline-sq/`, run again after into `out/gap2/after-sq/`,
  diff `report.md` totals and `plan.json` (hash will differ from the brief's `6ee485e…` if Gap 1 already
  changed `plan.json`; the same-commit before/after diff is the real gate).
- **Delimiter guess on a header with one column** — a single-field header has 1 field for both;
  `','` wins, then the missing-concept problem names the line, not a crash.
- **Decimal comma in a `,`-delimited unquoted file** — indistinguishable from an extra column by
  construction; documented, not silently "fixed".
- **`Fold` over-folding** — could merge two distinct headers into one key; only the six documented
  concepts are keys, later duplicates resolve to the first occurrence (header order preserved).
- **Public surface addition** — `CuttingListProblem`/`CuttingListException` are additive; `Load`'s
  signature and `InvalidDataException` subtype keep every existing caller compiling.
