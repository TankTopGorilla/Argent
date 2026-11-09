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

/// <summary>
/// Minimal, strict PartTable CSV reader. Header names are matched case-insensitively and
/// may appear in any order. Anything missing or unparseable throws <see cref="InvalidDataException"/>
/// with the line number — never a silent default.
/// </summary>
public static class CuttingList
{
    private static readonly string[] RequiredColumns =
    {
        "File Name", "Profile", "Quantity", "Part Length", "Left End Cut", "Right End Cut",
    };

    public static IReadOnlyList<CuttingListRow> Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
            throw new FileNotFoundException($"cutting list not found: {path}", path);

        string[] lines = File.ReadAllLines(path, Encoding.UTF8);
        if (lines.Length < 2)
            throw new InvalidDataException($"cutting list '{path}' has no data rows");

        string[] header = SplitCsv(lines[0].TrimStart('\uFEFF'));
        var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < header.Length; i++)
            index[header[i].Trim()] = i;

        foreach (string column in RequiredColumns)
        {
            if (!index.ContainsKey(column))
                throw new InvalidDataException($"cutting list '{path}' is missing the column '{column}'");
        }

        var rows = new List<CuttingListRow>(lines.Length - 1);
        for (int line = 1; line < lines.Length; line++)
        {
            if (string.IsNullOrWhiteSpace(lines[line])) continue;

            string[] fields = SplitCsv(lines[line]);
            if (fields.Length < RequiredColumns.Length)
                throw new InvalidDataException($"line {line + 1}: expected at least {RequiredColumns.Length} fields, got {fields.Length}");

            string fileName = Field(fields, index, "File Name");
            string profile = Field(fields, index, "Profile");

            if (!int.TryParse(Field(fields, index, "Quantity"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int quantity) || quantity < 1)
                throw new InvalidDataException($"line {line + 1}: quantity must be a positive integer");

            if (!double.TryParse(Field(fields, index, "Part Length"), NumberStyles.Float, CultureInfo.InvariantCulture, out double length) || length <= 0)
                throw new InvalidDataException($"line {line + 1}: part length must be a positive number");

            if (string.IsNullOrWhiteSpace(fileName))
                throw new InvalidDataException($"line {line + 1}: file name is empty");

            rows.Add(new CuttingListRow(
                fileName,
                profile,
                quantity,
                length,
                Field(fields, index, "Left End Cut"),
                Field(fields, index, "Right End Cut")));
        }

        if (rows.Count == 0)
            throw new InvalidDataException($"cutting list '{path}' has no usable rows");

        var duplicates = rows
            .GroupBy(r => Path.GetFileNameWithoutExtension(r.FileName), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();
        if (duplicates.Count > 0)
            throw new InvalidDataException("duplicate cutting-list rows: " + string.Join(", ", duplicates));

        return rows;
    }

    private static string Field(string[] fields, IReadOnlyDictionary<string, int> index, string column) =>
        index[column] < fields.Length ? fields[index[column]].Trim() : string.Empty;

    private static string[] SplitCsv(string line)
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

            if (c == ',' && !inQuotes)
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
