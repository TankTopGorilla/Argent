using System.Globalization;

namespace TPNA_V2.Geometry.ImportTests;

/// <summary>
/// Fixture access for the Gap-4 export tests: the APPROVED CAD fixtures under
/// <c>TestFiles/&lt;group&gt;/naming</c> and their cutting list, read from the repo the tests
/// run in (never copied, never modified).
/// </summary>
internal static class Gap4Fixtures
{
    public const string SquareGroup = "40x40x4SquareTubeWorkbenchChasisParts";
    public const string SquareCsv = "PartTable 40x40x4.csv";

    public const string RectGroup = "60x40x3.2RectangularTubeStairChasisParts";
    public const string RectCsv = "PartTable 60x40x3.2 .csv";

    public const string PipeGroup = "32x2TubeProfileFrame";
    public const string PipeCsv = "PartTable.csv";

    public static string RepoRoot { get; } = FindRepoRoot();

    /// <summary>One row of a PartTable: the part, how many, and the cut length.</summary>
    public sealed record Row(string Prefix, int Quantity, double LengthMm);

    /// <summary>Absolute path of <c>&lt;group&gt;/naming/STEP/&lt;prefix&gt;*.step</c>.</summary>
    public static string Step(string group, string prefix)
    {
        string dir = Path.Combine(RepoRoot, "TestFiles", group, "naming", "STEP");
        return Directory.GetFiles(dir, "*.step")
            .Single(p => Path.GetFileName(p).StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The group's cutting list, in file order (the same record the nesting job reads).</summary>
    public static IReadOnlyList<Row> PartTable(string group, string csvName)
    {
        string path = Path.Combine(RepoRoot, "TestFiles", group, "naming", csvName);
        var rows = new List<Row>();
        foreach (string line in File.ReadAllLines(path).Skip(1))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            string[] cells = line.Split(',');
            string file = cells[0].Trim().TrimStart('\uFEFF');
            // "P1-40x40x4 x 2.SLDPRT" -> "P1-40x40x4"; the STEP file is "P1-40x40x4 x 2.step".
            string prefix = Path.GetFileNameWithoutExtension(file).Split(' ')[0];
            rows.Add(new Row(
                prefix,
                int.Parse(cells[2].Trim(), CultureInfo.InvariantCulture),
                double.Parse(cells[3].Trim(), CultureInfo.InvariantCulture)));
        }

        return rows;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "TPNA_V2.sln"))) return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException("TPNA_V2.sln not found above " + AppContext.BaseDirectory);
    }
}
