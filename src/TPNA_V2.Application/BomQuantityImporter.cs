using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace TPNA_V2.Application;

/// <summary>
/// A parsed BOM / cut-list quantity table before matching against imported CAD files.
/// Duplicate part stems in the source file are summed (matching SolidWorks BOMs that list
/// identical parts across sub-assemblies) and noted in <see cref="Warnings"/>.
/// </summary>
public sealed record BomTable(
    ImmutableDictionary<string, int> QuantitiesByStem,
    ImmutableArray<string> OrderedStems,
    ImmutableArray<string> Warnings,
    char Delimiter);

/// <summary>
/// The outcome of matching a parsed <see cref="BomTable"/> against the imported CAD part stems.
/// <see cref="QuantitiesByStem"/> contains only the matched stems (keyed case-insensitively using
/// the caller's canonical stem casing).
/// </summary>
public sealed record BomImportResult(
    ImmutableDictionary<string, int> QuantitiesByStem,
    ImmutableArray<string> MatchedStems,
    ImmutableArray<string> UnmatchedBomNames,
    ImmutableArray<string> Warnings);

/// <summary>
/// Imports optional per-part quantities from CSV, semicolon-delimited CSV (Turkish Excel default),
/// or tab-separated BOM exports.
///
/// <para><b>Encoding.</b> Detects UTF-8 (with or without BOM) and UTF-16 BOMs first; when a file
/// contains invalid UTF-8 byte sequences (typical of Turkish Windows/Excel ANSI CSV exports), falls
/// back automatically to Windows-1254 (cp1254) without requiring external encoding packages.</para>
///
/// <para><b>Duplicate stems.</b> When the same normalized stem appears on multiple BOM rows, their
/// quantities are summed and an informational warning is recorded so the operator can verify the
/// combined count.</para>
/// </summary>
public static class BomQuantityImporter
{
    private static readonly char[] CandidateDelimiters = [';', ',', '\t'];

    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    /// <summary>
    /// Normalized (lowercased, Turkish-diacritic-folded, single-space) aliases for the part name column.
    /// </summary>
    private static readonly HashSet<string> NameHeaderAliases = new(StringComparer.Ordinal)
    {
        "part",
        "part name",
        "partname",
        "part id",
        "partid",
        "name",
        "file",
        "filename",
        "file name",
        "dosya",
        "dosya adi",
        "parca",
        "parca adi",
        "isim",
    };

    /// <summary>
    /// Normalized (lowercased, Turkish-diacritic-folded, single-space) aliases for the quantity column.
    /// </summary>
    private static readonly HashSet<string> QuantityHeaderAliases = new(StringComparer.Ordinal)
    {
        "qty",
        "quantity",
        "count",
        "pieces",
        "pcs",
        "adet",
        "miktar",
        "sayi",
    };

    /// <summary>
    /// Windows-1254 (Turkish ANSI) Unicode code points for bytes 0x80..0x9F.
    /// Bytes 0xA0..0xFF match Unicode identity except the six Turkish letters handled in
    /// <see cref="DecodeWindows1254"/>.
    /// </summary>
    private static readonly char[] Windows1254ControlExtensions =
    [
        '\u20AC', '\u0081', '\u201A', '\u0192', '\u201E', '\u2026', '\u2020', '\u2021',
        '\u02C6', '\u2030', '\u0160', '\u2039', '\u0152', '\u008D', '\u008E', '\u008F',
        '\u0090', '\u2018', '\u2019', '\u201C', '\u201D', '\u2022', '\u2013', '\u2014',
        '\u02DC', '\u2122', '\u0161', '\u203A', '\u0153', '\u009D', '\u009E', '\u0178',
    ];

    /// <summary>
    /// Reads and parses a delimited BOM file from <paramref name="filePath"/>.
    /// </summary>
    /// <exception cref="FileNotFoundException">The BOM file does not exist.</exception>
    /// <exception cref="InvalidDataException">
    /// The file is empty or does not contain recognizable part-name and quantity header columns.
    /// </exception>
    public static BomTable Load(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        string fullPath = Path.GetFullPath(filePath);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"BOM file not found: {fullPath}", fullPath);

        byte[] bytes = File.ReadAllBytes(fullPath);
        string text = DecodeText(bytes);
        return Parse(text);
    }

    /// <summary>
    /// Parses delimited BOM text into a <see cref="BomTable"/>.
    /// </summary>
    /// <exception cref="InvalidDataException">
    /// The text is empty or does not contain recognizable part-name and quantity header columns.
    /// </exception>
    public static BomTable Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        string cleaned = text.Length > 0 && text[0] == '\uFEFF' ? text[1..] : text;
        if (string.IsNullOrWhiteSpace(cleaned))
            throw new InvalidDataException("BOM file is empty.");

        char? explicitDelimiter = TryStripSepDirective(ref cleaned);
        if (string.IsNullOrWhiteSpace(cleaned))
            throw new InvalidDataException("BOM file contains no header or data rows.");

        char delimiter = explicitDelimiter ?? DetectDelimiter(cleaned);
        List<ParsedRecord> records = ParseRecords(cleaned, delimiter);

        int headerRecordIndex = -1;
        for (int i = 0; i < records.Count; i++)
        {
            if (!IsBlankRecord(records[i].Fields))
            {
                headerRecordIndex = i;
                break;
            }
        }

        if (headerRecordIndex < 0)
            throw new InvalidDataException("BOM file is empty.");

        List<string> headerFields = records[headerRecordIndex].Fields;
        if (!TryFindHeaderColumns(headerFields, out int nameColumn, out int qtyColumn))
        {
            throw new InvalidDataException(
                "Could not find recognizable part name and quantity columns in the BOM header. " +
                "Expected headers such as 'Part Name'/'Parça Adı' and 'Qty'/'Adet'.");
        }

        var quantities = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var orderedStems = ImmutableArray.CreateBuilder<string>();
        var warnings = ImmutableArray.CreateBuilder<string>();

        for (int i = headerRecordIndex + 1; i < records.Count; i++)
        {
            ParsedRecord record = records[i];
            if (IsBlankRecord(record.Fields))
                continue;

            string rawName = nameColumn < record.Fields.Count ? record.Fields[nameColumn].Trim() : string.Empty;
            string rawQty = qtyColumn < record.Fields.Count ? record.Fields[qtyColumn].Trim() : string.Empty;

            if (string.IsNullOrWhiteSpace(rawName))
            {
                if (!string.IsNullOrWhiteSpace(rawQty))
                {
                    warnings.Add(FormattableString.Invariant(
                        $"Row {record.LineNumber}: missing part name — skipped."));
                }

                continue;
            }

            string stem = NormalizeStem(rawName);
            if (string.IsNullOrWhiteSpace(stem))
            {
                warnings.Add(FormattableString.Invariant(
                    $"Row {record.LineNumber} ('{rawName}'): empty part name stem — skipped."));
                continue;
            }

            if (qtyColumn >= record.Fields.Count || string.IsNullOrWhiteSpace(rawQty))
            {
                warnings.Add(FormattableString.Invariant(
                    $"Row {record.LineNumber} ('{rawName}'): missing quantity — skipped."));
                continue;
            }

            if (!int.TryParse(rawQty, NumberStyles.Integer, CultureInfo.InvariantCulture, out int qty))
            {
                warnings.Add(FormattableString.Invariant(
                    $"Row {record.LineNumber} ('{rawName}'): invalid quantity '{rawQty}' — skipped."));
                continue;
            }

            if (qty < 0)
            {
                warnings.Add(FormattableString.Invariant(
                    $"Row {record.LineNumber} ('{rawName}'): negative quantity {qty} — skipped."));
                continue;
            }

            if (quantities.TryGetValue(stem, out int existing))
            {
                long summed = (long)existing + qty;
                if (summed > int.MaxValue)
                {
                    warnings.Add(FormattableString.Invariant(
                        $"Row {record.LineNumber} ('{stem}'): quantity overflow when summing duplicate entries — skipped."));
                    continue;
                }

                int total = (int)summed;
                quantities[stem] = total;
                warnings.Add(FormattableString.Invariant(
                    $"Row {record.LineNumber} ('{stem}'): duplicate part entry summed ({existing} + {qty} = {total})."));
            }
            else
            {
                quantities[stem] = qty;
                orderedStems.Add(stem);
            }
        }

        return new BomTable(
            quantities.ToImmutableDictionary(StringComparer.OrdinalIgnoreCase),
            orderedStems.ToImmutable(),
            warnings.ToImmutable(),
            delimiter);
    }

    /// <summary>
    /// Matches a parsed <see cref="BomTable"/> against the available imported CAD part stems.
    /// Matching is case-insensitive on the normalized stem; <see cref="BomImportResult.MatchedStems"/>
    /// and <see cref="BomImportResult.QuantitiesByStem"/> use the caller's canonical stem casing.
    /// </summary>
    public static BomImportResult Match(BomTable table, IEnumerable<string> availableStems)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(availableStems);

        var canonicalByStem = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string rawStem in availableStems)
        {
            if (string.IsNullOrWhiteSpace(rawStem))
                continue;

            string trimmed = rawStem.Trim();
            canonicalByStem.TryAdd(trimmed, trimmed);
        }

        var matchedQuantities = ImmutableDictionary.CreateBuilder<string, int>(StringComparer.OrdinalIgnoreCase);
        var matchedStems = ImmutableArray.CreateBuilder<string>();
        var unmatchedNames = ImmutableArray.CreateBuilder<string>();

        IEnumerable<string> stemsToProcess = table.OrderedStems.IsDefaultOrEmpty
            ? table.QuantitiesByStem.Keys
            : table.OrderedStems;

        foreach (string bomStem in stemsToProcess)
        {
            if (!table.QuantitiesByStem.TryGetValue(bomStem, out int qty))
                continue;

            if (canonicalByStem.TryGetValue(bomStem, out string? canonicalStem))
            {
                if (!matchedQuantities.ContainsKey(canonicalStem))
                    matchedStems.Add(canonicalStem);

                matchedQuantities[canonicalStem] = qty;
            }
            else
            {
                unmatchedNames.Add(bomStem);
            }
        }

        return new BomImportResult(
            matchedQuantities.ToImmutable(),
            matchedStems.ToImmutable(),
            unmatchedNames.ToImmutable(),
            table.Warnings.IsDefault ? ImmutableArray<string>.Empty : table.Warnings);
    }

    /// <summary>
    /// Decodes raw file bytes as UTF-8 (strict) or UTF-16 (when BOM-tagged), falling back to
    /// Windows-1254 (cp1254) when invalid UTF-8 byte sequences are encountered.
    /// </summary>
    internal static string DecodeText(byte[] bytes)
    {
        if (bytes.Length == 0)
            return string.Empty;

        // UTF-8 BOM
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            try
            {
                return StrictUtf8.GetString(bytes, 3, bytes.Length - 3);
            }
            catch (DecoderFallbackException)
            {
                return DecodeWindows1254(bytes.AsSpan(3));
            }
        }

        // UTF-16 LE BOM
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);

        // UTF-16 BE BOM
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);

        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return DecodeWindows1254(bytes);
        }
    }

    /// <summary>
    /// Decodes Windows-1254 (Turkish ANSI / cp1254) bytes directly using the exact single-byte
    /// Unicode mapping table.
    /// </summary>
    internal static string DecodeWindows1254(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
            return string.Empty;

        char[] chars = new char[bytes.Length];
        for (int i = 0; i < bytes.Length; i++)
        {
            byte b = bytes[i];
            chars[i] = b switch
            {
                < 0x80 => (char)b,
                <= 0x9F => Windows1254ControlExtensions[b - 0x80],
                0xD0 => '\u011E', // Ğ
                0xDD => '\u0130', // İ
                0xDE => '\u015E', // Ş
                0xF0 => '\u011F', // ğ
                0xFD => '\u0131', // ı
                0xFE => '\u015F', // ş
                _ => (char)b,
            };
        }

        return new string(chars);
    }

    private static char? TryStripSepDirective(ref string text)
    {
        int lineEnd = text.IndexOfAny(['\r', '\n']);
        string firstLine = (lineEnd >= 0 ? text[..lineEnd] : text).Trim();

        if (firstLine.Length == 5
            && firstLine.StartsWith("sep=", StringComparison.OrdinalIgnoreCase)
            && CandidateDelimiters.Contains(firstLine[4]))
        {
            char sep = firstLine[4];
            if (lineEnd < 0)
            {
                text = string.Empty;
            }
            else
            {
                int next = lineEnd + 1;
                if (text[lineEnd] == '\r' && next < text.Length && text[next] == '\n')
                    next++;

                text = text[next..];
            }

            return sep;
        }

        return null;
    }

    private static char DetectDelimiter(string text)
    {
        char bestDelimiter = ',';
        int bestScore = int.MinValue;

        foreach (char candidate in CandidateDelimiters)
        {
            List<ParsedRecord> sample = ParseRecords(text, candidate, maxNonBlankRecords: 10);
            List<List<string>> nonBlank = sample
                .Where(r => !IsBlankRecord(r.Fields))
                .Select(r => r.Fields)
                .ToList();

            if (nonBlank.Count == 0)
                continue;

            List<string> header = nonBlank[0];
            bool headerRecognized = TryFindHeaderColumns(header, out _, out _);
            int headerColumns = header.Count;

            int consistentRows = 0;
            for (int i = 1; i < nonBlank.Count; i++)
            {
                if (nonBlank[i].Count == headerColumns && headerColumns > 1)
                    consistentRows++;
            }

            // Strongly prefer a delimiter whose split header actually recognizes both Name and Qty.
            int score = (headerRecognized ? 100_000 : 0)
                + (headerColumns > 1 ? 1_000 : 0)
                + (consistentRows * 100)
                + headerColumns;

            if (score > bestScore)
            {
                bestScore = score;
                bestDelimiter = candidate;
            }
        }

        return bestDelimiter;
    }

    private static bool TryFindHeaderColumns(
        IReadOnlyList<string> headerFields,
        out int nameColumn,
        out int qtyColumn)
    {
        nameColumn = -1;
        qtyColumn = -1;

        for (int i = 0; i < headerFields.Count; i++)
        {
            string normalized = NormalizeHeader(headerFields[i]);
            if (normalized.Length == 0)
                continue;

            if (nameColumn < 0 && NameHeaderAliases.Contains(normalized))
                nameColumn = i;
            else if (qtyColumn < 0 && QuantityHeaderAliases.Contains(normalized))
                qtyColumn = i;
        }

        return nameColumn >= 0 && qtyColumn >= 0;
    }

    private static string NormalizeHeader(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var sb = new StringBuilder(raw.Length);
        bool pendingSpace = false;

        foreach (char ch in raw)
        {
            if (ch == '\uFEFF')
                continue;

            if (char.IsWhiteSpace(ch))
            {
                if (sb.Length > 0)
                    pendingSpace = true;

                continue;
            }

            if (pendingSpace)
            {
                sb.Append(' ');
                pendingSpace = false;
            }

            sb.Append(FoldHeaderChar(ch));
        }

        return sb.ToString();
    }

    private static char FoldHeaderChar(char ch) => ch switch
    {
        '\u0130' or 'I' or '\u0131' => 'i', // İ, I, ı -> i
        'Ç' or 'ç' => 'c',
        'Ğ' or 'ğ' => 'g',
        'Ö' or 'ö' => 'o',
        'Ş' or 'ş' => 's',
        'Ü' or 'ü' => 'u',
        _ => char.ToLowerInvariant(ch),
    };

    private static string NormalizeStem(string rawName)
    {
        string trimmed = rawName.Trim();
        // Normalize alternate slashes so Unix or Windows paths in BOMs yield the same file stem.
        string unified = trimmed.Replace('\\', '/');
        int lastSlash = unified.LastIndexOf('/');
        string fileName = lastSlash >= 0 ? unified[(lastSlash + 1)..] : unified;
        return Path.GetFileNameWithoutExtension(fileName).Trim();
    }

    private static bool IsBlankRecord(IReadOnlyList<string> fields)
    {
        for (int i = 0; i < fields.Count; i++)
        {
            if (!string.IsNullOrWhiteSpace(fields[i]))
                return false;
        }

        return true;
    }

    private static List<ParsedRecord> ParseRecords(
        string text, char delimiter, int maxNonBlankRecords = int.MaxValue)
    {
        var records = new List<ParsedRecord>();
        var currentFields = new List<string>();
        var field = new StringBuilder();

        bool inQuotes = false;
        int lineNumber = 1;
        int recordStartLine = 1;
        int nonBlankCount = 0;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];

            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    if (c == '\r')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '\n')
                            i++;

                        field.Append('\n');
                        lineNumber++;
                    }
                    else if (c == '\n')
                    {
                        field.Append('\n');
                        lineNumber++;
                    }
                    else
                    {
                        field.Append(c);
                    }
                }

                continue;
            }

            if (c == '"' && IsAllWhitespace(field))
            {
                field.Clear();
                inQuotes = true;
            }
            else if (c == delimiter)
            {
                currentFields.Add(field.ToString());
                field.Clear();
            }
            else if (c == '\r' || c == '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                    i++;

                currentFields.Add(field.ToString());
                field.Clear();

                records.Add(new ParsedRecord(recordStartLine, currentFields));
                if (!IsBlankRecord(currentFields))
                {
                    nonBlankCount++;
                    if (nonBlankCount >= maxNonBlankRecords)
                        return records;
                }

                currentFields = new List<string>();
                lineNumber++;
                recordStartLine = lineNumber;
            }
            else
            {
                field.Append(c);
            }
        }

        if (field.Length > 0 || currentFields.Count > 0)
        {
            currentFields.Add(field.ToString());
            records.Add(new ParsedRecord(recordStartLine, currentFields));
        }

        return records;
    }

    private static bool IsAllWhitespace(StringBuilder sb)
    {
        for (int i = 0; i < sb.Length; i++)
        {
            if (!char.IsWhiteSpace(sb[i]))
                return false;
        }

        return true;
    }

    private readonly record struct ParsedRecord(int LineNumber, List<string> Fields);
}
