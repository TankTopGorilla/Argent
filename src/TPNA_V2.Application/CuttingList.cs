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
        out IReadOnlyList<CuttingListProblem> problems)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
            throw new FileNotFoundException($"cutting list not found: {path}", path);

        var issues = new List<CuttingListProblem>();
        rows = Array.Empty<CuttingListRow>();
        problems = issues;

        string[] lines = File.ReadAllLines(path, Encoding.UTF8);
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
