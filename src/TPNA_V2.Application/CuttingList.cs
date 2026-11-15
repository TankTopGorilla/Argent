using System.Globalization;
using System.Text;

namespace TPNA_V2.Application;

/// <summary>One row of a PartTable cutting list. Values are EXPECTATIONS, never recognition answers.</summary>
public sealed record CuttingListRow(
    string FileName,
    string Profile,
    int Quantity,
    double LengthMm,
    string LeftEndCut,
    string RightEndCut);

/// <summary>One cutting-list row the reader could not bind, reported by line and column.</summary>
public sealed record CuttingListProblem(int Line, string Column, string Reason)
{
    /// <summary>Line 1 is the header; line 0 means the file as a whole.</summary>
    public override string ToString() => Line > 0
        ? (Column.Length > 0 ? $"line {Line}, column '{Column}': {Reason}" : $"line {Line}: {Reason}")
        : (Column.Length > 0 ? $"file, column '{Column}': {Reason}" : $"file: {Reason}");
}

/// <summary>
/// PartTable reader for the files a shop actually sends. Header cells are matched through one
/// alias table (English and Turkish, case-, accent- and whitespace-insensitive), the separator is
/// read from the header (<c>,</c> or <c>;</c>), and a decimal comma inside a numeric field is
/// accepted. <c>Profile</c> is optional: the tool derives the profile from the measured geometry.
///
/// <para><b>Never one error per run.</b> <see cref="TryLoad"/> reports every row it cannot bind by
/// line and column; <see cref="Load"/> throws a single <see cref="InvalidDataException"/> whose
/// message lists all of them, so an operator fixes the spreadsheet in one pass.</para>
/// </summary>
public static class CuttingList
{
    /// <summary>
    /// The ANSI codepages a shop file plausibly arrives in, in preference order after the host's
    /// own, so an unmatched header still lands on something sane. cp1254 is Turkish, which is what
    /// Excel's "CSV (Comma delimited)" writes on a Turkish Windows.
    /// </summary>
    private static readonly int[] AnsiCodepages = { 1254, 1252, 1250, 1251, 1253, 1257 };

    /// <summary>UTF-8 that throws instead of substituting U+FFFD, so "is this really UTF-8?" is answerable.</summary>
    private static readonly UTF8Encoding StrictUtf8 =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    static CuttingList()
    {
        // The ANSI codepages are not in the default provider on .NET; CodePagesEncodingProvider
        // ships in the shared framework for net10.0, so this needs no NuGet package. Registering
        // is process-wide and idempotent, and must happen before the first GetEncoding(1254).
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    private enum Concept
    {
        FileName,
        Profile,
        Quantity,
        Length,
        LeftEndCut,
        RightEndCut,
    }

    /// <summary>A column the reader understands: what it means, the name errors use, whether it
    /// must be present, and every header spelling that maps to it.</summary>
    private sealed record ColumnSpec(Concept Concept, string Display, bool Required, string[] Aliases);

    // One table is the whole contract. A header cell that folds to nothing here is ignored —
    // real PartTables carry Notes, Price, Material and other columns the reader has no use for.
    private static readonly ColumnSpec[] ColumnSpecs =
    {
        new(Concept.FileName, "file name", true,
            new[] { "File Name", "Filename", "File", "Dosya Adı", "Dosya" }),
        new(Concept.Profile, "profile", false,
            new[] { "Profile", "Profil", "Profil Adı" }),
        new(Concept.Quantity, "quantity", true,
            new[] { "Quantity", "Qty", "Adet", "Adedi", "Adet (Adet)" }),
        new(Concept.Length, "part length", true,
            new[] { "Part Length", "Length", "Uzunluk", "Uzunluk (mm)", "Kesim Uzunluğu", "Part Length (mm)", "Length (mm)" }),
        new(Concept.LeftEndCut, "left end cut", true,
            new[] { "Left End Cut", "Sol Kesim", "Sol Uç" }),
        new(Concept.RightEndCut, "right end cut", true,
            new[] { "Right End Cut", "Sağ Kesim", "Sağ Uç" }),
    };

    private static readonly Dictionary<string, Concept> AliasIndex = BuildAliasIndex();

    /// <summary>Every row that binds and every row that does not; rows are partial when it fails.</summary>
    /// <returns><c>true</c> when the file binds completely.</returns>
    public static bool TryLoad(
        string path,
        out IReadOnlyList<CuttingListRow> rows,
        out IReadOnlyList<CuttingListProblem> problems) =>
        TryLoad(path, out rows, out problems, out _);

    /// <summary>
    /// As above, and reports the codepage the file was decoded with when it was NOT UTF-8
    /// (<c>null</c> for a UTF-8 file, with or without a BOM, and for UTF-16 via its BOM). A caller
    /// that surfaces it lets an operator diagnose "my file looks right in Excel" without a probe.
    /// </summary>
    /// <returns><c>true</c> when the file binds completely.</returns>
    public static bool TryLoad(
        string path,
        out IReadOnlyList<CuttingListRow> rows,
        out IReadOnlyList<CuttingListProblem> problems,
        out string? sourceEncoding)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
            throw new FileNotFoundException($"cutting list not found: {path}", path);

        var issues = new List<CuttingListProblem>();
        rows = Array.Empty<CuttingListRow>();
        problems = issues;

        // Decode by detection, never by assumption: the file a Turkish shop sends is Windows-1254,
        // and reading it as UTF-8 turns 'ı' and 'ğ' into U+FFFD so every Turkish alias misses.
        Encoding encoding = ResolveEncoding(File.ReadAllBytes(path), out sourceEncoding);
        string[] lines = File.ReadAllLines(path, encoding);
        if (lines.Length < 2)
        {
            issues.Add(new CuttingListProblem(0, string.Empty, "has no data rows"));
            return false;
        }

        string headerLine = lines[0].TrimStart('\uFEFF');
        char delimiter = DetectDelimiter(headerLine);
        string[] header = SplitCsv(headerLine, delimiter);

        var columns = new Dictionary<Concept, int>();
        for (int i = 0; i < header.Length; i++)
        {
            if (AliasIndex.TryGetValue(Fold(header[i]), out Concept concept))
                columns.TryAdd(concept, i); // a repeated header keeps its first column
        }

        bool headerFailed = false;
        foreach (ColumnSpec spec in ColumnSpecs)
        {
            if (!spec.Required || columns.ContainsKey(spec.Concept)) continue;
            issues.Add(new CuttingListProblem(
                1, spec.Display, "missing column; looked for " + string.Join(", ", spec.Aliases)));
            headerFailed = true;
        }

        if (headerFailed)
            return false;

        // Only the mapped columns have to exist on a row: a trailing Notes column may be omitted,
        // a row truncated before the last end cut may not.
        int requiredFields = 0;
        foreach (ColumnSpec spec in ColumnSpecs)
        {
            if (spec.Required && columns.TryGetValue(spec.Concept, out int index))
                requiredFields = Math.Max(requiredFields, index + 1);
        }

        var parsed = new List<(CuttingListRow Row, int Line)>(lines.Length - 1);

        for (int line = 1; line < lines.Length; line++)
        {
            if (string.IsNullOrWhiteSpace(lines[line])) continue;
            int lineNumber = line + 1;

            string[] fields = SplitCsv(lines[line], delimiter);
            if (fields.Length < requiredFields)
            {
                issues.Add(new CuttingListProblem(
                    lineNumber, string.Empty, $"expected at least {requiredFields} fields, got {fields.Length}"));
                continue;
            }

            string fileName = Field(fields, columns, Concept.FileName);
            if (fileName.Length == 0)
            {
                issues.Add(new CuttingListProblem(
                    lineNumber, HeaderText(header, columns, Concept.FileName), "file name is empty"));
                continue;
            }

            string quantityText = Field(fields, columns, Concept.Quantity);
            if (!TryParseQuantity(quantityText, out int quantity))
            {
                issues.Add(new CuttingListProblem(
                    lineNumber, HeaderText(header, columns, Concept.Quantity),
                    $"quantity must be a positive integer (got '{quantityText}')"));
                continue;
            }

            string lengthText = Field(fields, columns, Concept.Length);
            if (!TryParseLength(lengthText, out double length))
            {
                issues.Add(new CuttingListProblem(
                    lineNumber, HeaderText(header, columns, Concept.Length),
                    $"part length must be a positive number (got '{lengthText}')"));
                continue;
            }

            parsed.Add((new CuttingListRow(
                fileName,
                Field(fields, columns, Concept.Profile),
                quantity,
                length,
                Field(fields, columns, Concept.LeftEndCut),
                Field(fields, columns, Concept.RightEndCut)), lineNumber));
        }

        // The duplicate guard is a file-level property: two rows with the same stem would nest the
        // same CAD file twice under two quantities, so every repeat after the first is a problem.
        foreach (var group in parsed
                     .GroupBy(p => Path.GetFileNameWithoutExtension(p.Row.FileName), StringComparer.OrdinalIgnoreCase)
                     .Where(g => g.Count() > 1))
        {
            List<(CuttingListRow Row, int Line)> ordered = group.OrderBy(p => p.Line).ToList();
            for (int i = 1; i < ordered.Count; i++)
            {
                string stem = Path.GetFileNameWithoutExtension(ordered[i].Row.FileName);
                issues.Add(new CuttingListProblem(
                    ordered[i].Line,
                    HeaderText(header, columns, Concept.FileName),
                    $"duplicate part '{stem}' (first seen on line {ordered[0].Line})"));
            }
        }

        if (parsed.Count == 0 && issues.Count == 0)
            issues.Add(new CuttingListProblem(0, string.Empty, "has no usable rows"));

        rows = parsed.Select(p => p.Row).ToArray();
        return issues.Count == 0;
    }

    /// <summary>
    /// The strict form: the rows, or one <see cref="InvalidDataException"/> that lists every
    /// problem so a caller that cannot show a dry run still shows the whole file at once.
    /// </summary>
    public static IReadOnlyList<CuttingListRow> Load(string path)
    {
        if (TryLoad(path, out IReadOnlyList<CuttingListRow> rows, out IReadOnlyList<CuttingListProblem> problems))
            return rows;

        var message = new StringBuilder();
        message.Append($"cutting list '{path}' has {problems.Count} problem(s):");
        foreach (CuttingListProblem problem in problems)
            message.AppendLine().Append("  ").Append(problem);
        throw new InvalidDataException(message.ToString());
    }

    /// <summary>
    /// As above, and reports the codepage used when the file was not UTF-8; see
    /// <see cref="TryLoad(string, out IReadOnlyList{CuttingListRow}, out IReadOnlyList{CuttingListProblem}, out string?)"/>.
    /// </summary>
    public static IReadOnlyList<CuttingListRow> Load(string path, out string? sourceEncoding)
    {
        if (TryLoad(
                path,
                out IReadOnlyList<CuttingListRow> rows,
                out IReadOnlyList<CuttingListProblem> problems,
                out sourceEncoding))
        {
            return rows;
        }

        var message = new StringBuilder();
        message.Append($"cutting list '{path}' has {problems.Count} problem(s):");
        foreach (CuttingListProblem problem in problems)
            message.AppendLine().Append("  ").Append(problem);
        throw new InvalidDataException(message.ToString());
    }

    /// <summary>
    /// Which encoding these bytes are in. A byte order mark is honoured exactly; otherwise the
    /// bytes are UTF-8 if they decode as UTF-8 without one invalid sequence, which covers ASCII
    /// and every existing fixture. Anything else is an ANSI codepage, and the codepage is chosen
    /// by <b>which one makes the file's own header readable</b> — the host's ANSI codepage is NOT
    /// good enough: on an en-US machine that is windows-1252, where cp1254's 0xFD decodes to 'ý'
    /// (y-acute) instead of the 'ı' (dotless i) the shop wrote, so 'Dosya Adı' would arrive as
    /// 'Dosya Adý' and the alias would still miss. Scoring the candidates against the same alias
    /// table the reader matches with makes the decision self-validating.
    /// </summary>
    /// <param name="codepage">The WebName when the ANSI fallback fired; <c>null</c> for a BOM or valid UTF-8.</param>
    private static Encoding ResolveEncoding(byte[] bytes, out string? codepage)
    {
        codepage = null;

        // 1. A byte order mark is a statement of fact: never second-guess it.
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode;
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return Encoding.BigEndianUnicode;

        // 2. No BOM and valid UTF-8 (ASCII included): it is UTF-8, so nothing changes for the
        //    files that already worked.
        if (IsValidUtf8(bytes)) return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        // 3. Not UTF-8, so it is an ANSI codepage — pick the one that reads this file's headers.
        Encoding best = SystemAnsiEncoding();
        int bestScore = HeaderScore(best, bytes);
        foreach (int candidate in AnsiCodepages)
        {
            Encoding encoding;
            try { encoding = Encoding.GetEncoding(candidate); }
            catch (ArgumentException) { continue; } // codepage not installed in this framework
            if (encoding.CodePage == best.CodePage) continue;

            int score = HeaderScore(encoding, bytes);
            if (score > bestScore)
            {
                best = encoding;
                bestScore = score;
            }
        }

        // All candidates scored zero: the headers are not readable under any of them, so decode
        // with the host codepage and let the ordinary "missing column" report explain the file.
        codepage = best.WebName;
        return best;
    }

    /// <summary>The codepage this host reports as ANSI, or UTF-8 when the host is not on a legacy codepage.</summary>
    private static Encoding SystemAnsiEncoding()
    {
        try
        {
            Encoding ansi = Encoding.GetEncoding(0);
            if (ansi.CodePage != Encoding.UTF8.CodePage) return ansi;
        }
        catch (ArgumentException)
        {
            // No ANSI codepage on this host (invariant globalization); fall through.
        }

        return Encoding.GetEncoding(1252);
    }

    private static bool IsValidUtf8(byte[] bytes)
    {
        try
        {
            StrictUtf8.GetCharCount(bytes);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    /// <summary>
    /// How many distinct concepts this codepage makes readable in the first line: the header is
    /// decoded, split with the same delimiter detector and the same quote-aware splitter the
    /// reader uses, and every cell is folded and looked up in the one alias table. Distinct
    /// concepts, so a header that repeats a column cannot inflate the score.
    /// </summary>
    private static int HeaderScore(Encoding encoding, byte[] bytes)
    {
        int length = HeaderByteLength(bytes);
        if (length == 0) return 0;

        string headerLine = encoding.GetString(bytes, 0, length).TrimStart('\uFEFF');
        char delimiter = DetectDelimiter(headerLine);
        var concepts = new HashSet<Concept>();

        foreach (string cell in SplitCsv(headerLine, delimiter))
        {
            if (AliasIndex.TryGetValue(Fold(cell), out Concept concept))
                concepts.Add(concept);
        }

        return concepts.Count;
    }

    /// <summary>The header line's byte length: up to the first carriage return or line feed.</summary>
    private static int HeaderByteLength(byte[] bytes)
    {
        for (int i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] is 0x0D or 0x0A) return i;
        }

        return bytes.Length;
    }

    private static Dictionary<string, Concept> BuildAliasIndex()
    {
        var index = new Dictionary<string, Concept>(StringComparer.Ordinal);
        foreach (ColumnSpec spec in ColumnSpecs)
        {
            foreach (string alias in spec.Aliases)
                index.TryAdd(Fold(alias), spec.Concept);
        }

        return index;
    }

    /// <summary>
    /// One header cell, one key: whitespace is dropped, Turkish letters fold to ASCII (so an
    /// ALL-CAPS 'DOSYA ADI' still matches 'Dosya Adı') and casing is removed. A trailing '.' or
    /// ':' is spreadsheet noise, never part of the name.
    /// </summary>
    private static string Fold(string headerCell)
    {
        var folded = new StringBuilder(headerCell.Length);
        foreach (char c in headerCell)
        {
            if (char.IsWhiteSpace(c)) continue;
            folded.Append(c switch
            {
                'İ' or 'I' or 'ı' => 'i',
                'Ş' or 'ş' => 's',
                'Ğ' or 'ğ' => 'g',
                'Ü' or 'ü' => 'u',
                'Ö' or 'ö' => 'o',
                'Ç' or 'ç' => 'c',
                _ => char.ToLowerInvariant(c),
            });
        }

        int end = folded.Length;
        while (end > 0 && folded[end - 1] is '.' or ':' or '*') end--;
        return folded.ToString(0, end);
    }

    /// <summary>
    /// Excel writes ';' in a European locale and ',' in an English one, and either character can
    /// legitimately appear inside a header cell. Whichever candidate produces more quote-aware
    /// fields wins; ',' wins a tie, so one file always resolves to one delimiter.
    /// </summary>
    private static char DetectDelimiter(string headerLine) =>
        SplitCsv(headerLine, ';').Length > SplitCsv(headerLine, ',').Length ? ';' : ',';

    private static string Field(string[] fields, IReadOnlyDictionary<Concept, int> columns, Concept concept) =>
        columns.TryGetValue(concept, out int index) && index < fields.Length
            ? fields[index].Trim()
            : string.Empty;

    /// <summary>The header cell as the customer wrote it, so an error points at their own sheet.</summary>
    private static string HeaderText(string[] header, IReadOnlyDictionary<Concept, int> columns, Concept concept) =>
        columns.TryGetValue(concept, out int index) && index < header.Length ? header[index].Trim() : string.Empty;

    /// <summary>One numeric field, never the whole line: replacing ',' in a line would destroy a
    /// comma-delimited file.</summary>
    private static string NormaliseNumber(string raw)
    {
        var digits = new StringBuilder(raw.Length);
        foreach (char c in raw)
        {
            if (!char.IsWhiteSpace(c)) digits.Append(c); // 1 234,56 — space is a group separator too
        }

        string text = digits.ToString();
        int comma = text.LastIndexOf(',');
        if (comma < 0) return text;

        int dot = text.LastIndexOf('.');
        if (dot < 0) return text.Replace(',', '.');           // 54,14    -> 54.14
        return comma > dot
            ? text.Replace(".", string.Empty).Replace(',', '.') // 1.234,56 -> 1234.56
            : text.Replace(",", string.Empty);                  // 1,234.56 -> 1234.56
    }

    private static bool TryParseQuantity(string raw, out int value)
    {
        value = 0;
        if (!double.TryParse(NormaliseNumber(raw), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
            return false;
        if (!double.IsFinite(parsed) || parsed < 1 || parsed > int.MaxValue || Math.Floor(parsed) != parsed)
            return false;

        value = (int)parsed;
        return true;
    }

    private static bool TryParseLength(string raw, out double value) =>
        double.TryParse(NormaliseNumber(raw), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
        && double.IsFinite(value) && value > 0;

    private static string[] SplitCsv(string line, char delimiter)
    {
        var fields = new List<string>();
        var current = new StringBuilder();
        bool inQuotes = false;

        foreach (char c in line)
        {
            if (c == '"')
            {
                inQuotes = !inQuotes;
                continue;
            }

            if (c == delimiter && !inQuotes)
            {
                fields.Add(current.ToString());
                current.Clear();
                continue;
            }

            current.Append(c);
        }

        fields.Add(current.ToString());
        return fields.ToArray();
    }
}
