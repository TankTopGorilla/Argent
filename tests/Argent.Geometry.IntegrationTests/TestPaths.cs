using System.Globalization;

namespace Argent.Geometry.IntegrationTests;

/// <summary>
/// The approved fixture set, read from the COMMITTED fixture manifest
/// (docs/Argent_Phase01_Fixture_Manifest.csv) — the expectations come from project
/// records, never from hand-built domain objects. Cutting-list saw angles are converted
/// to the product convention (normal-vs-axis = 90 − saw) exactly as documented in the
/// Phase-0.1 report (B9, 13/13).
/// </summary>
public static class TestPaths
{
    public static readonly string RepoRoot = FindRepoRoot();
    public static readonly string TestFilesDir = Path.Combine(RepoRoot, "TestFiles");
    public static readonly string ManifestPath = Path.Combine(RepoRoot, "docs", "Argent_Phase01_Fixture_Manifest.csv");

    public sealed record ManifestRow(
        string Group, string Part, string Format, string FileName, string Path,
        double LengthMm, string LeftCut, string RightCut);

    public static IReadOnlyList<ManifestRow> ManifestRows { get; } = LoadManifest();

    public static IEnumerable<ManifestRow> RowsFor(string group, string part) =>
        ManifestRows.Where(r => r.Group == group && r.Part == part);

    public static IEnumerable<(string Group, string Part)> PartKeys =>
        ManifestRows.Select(r => (r.Group, r.Part)).Distinct();

    /// <summary>Expected end evidence from one cutting-list saw-angle cell.</summary>
    public sealed record EndSpec(bool Square, double[] Normals)
    {
        public static EndSpec FromSawAngles(string cell)
        {
            var saws = cell.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                           .Select(s => double.Parse(s, CultureInfo.InvariantCulture))
                           .ToArray();
            if (saws.Length == 1 && Math.Abs(saws[0] - 90) < 1e-9)
                return new EndSpec(true, Array.Empty<double>());
            return new EndSpec(false, saws.Select(s => Math.Abs(90 - s)).ToArray());
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Argent.sln"))) return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException("Argent.sln not found above " + AppContext.BaseDirectory);
    }

    private static IReadOnlyList<ManifestRow> LoadManifest()
    {
        var rows = new List<ManifestRow>();
        foreach (string line in File.ReadAllLines(ManifestPath).Skip(1))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var fields = SplitCsv(line);
            string resolvedPath = Path.IsPathRooted(fields[4])
                ? fields[4]
                : Path.GetFullPath(Path.Combine(RepoRoot, fields[4]));
            rows.Add(new ManifestRow(
                fields[0], fields[1], fields[2], fields[3], resolvedPath,
                double.Parse(fields[10], CultureInfo.InvariantCulture),
                fields[11], fields[12]));
        }

        return rows;
    }

    private static string[] SplitCsv(string line)
    {
        var fields = new List<string>();
        var current = new System.Text.StringBuilder();
        bool inQuotes = false;
        foreach (char c in line)
        {
            if (c == '"') { inQuotes = !inQuotes; continue; }
            if (c == ',' && !inQuotes) { fields.Add(current.ToString()); current.Clear(); continue; }
            current.Append(c);
        }

        fields.Add(current.ToString());
        return fields.ToArray();
    }
}
