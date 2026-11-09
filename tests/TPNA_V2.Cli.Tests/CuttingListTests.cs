using TPNA_V2.Application;
using TPNA_V2.Cli;

namespace TPNA_V2.Cli.Tests;

public class CuttingListTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TPNA_V2.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("TPNA_V2.sln not found");
    }

    private static string SqList() => Path.Combine(
        RepoRoot(), "TestFiles", "40x40x4SquareTubeWorkbenchChasisParts", "naming",
        "PartTable 40x40x4.csv");

    [Fact]
    public void The_real_SQ_cutting_list_parses_with_exact_values()
    {
        IReadOnlyList<CuttingListRow> rows = CuttingList.Load(SqList());

        Assert.Equal(7, rows.Count);
        CuttingListRow first = rows[0];
        Assert.Equal("P1-40x40x4 x 2.SLDPRT", first.FileName);
        Assert.Equal("40x40x4", first.Profile);
        Assert.Equal(2, first.Quantity);
        Assert.Equal(260, first.LengthMm, 6);
        Assert.Equal(19, rows.Sum(r => r.Quantity));
    }

    [Fact]
    public void A_missing_required_column_is_rejected()
    {
        string path = Path.Combine(Path.GetTempPath(), "tpna-bad-" + Guid.NewGuid().ToString("N") + ".csv");
        File.WriteAllText(path, "File Name,Quantity\nA.step,1\n");
        try
        {
            Assert.Throws<InvalidDataException>(() => CuttingList.Load(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_non_positive_quantity_is_rejected()
    {
        string path = Path.Combine(Path.GetTempPath(), "tpna-bad-" + Guid.NewGuid().ToString("N") + ".csv");
        File.WriteAllText(path,
            "File Name,Profile,Quantity,Part Length,Left End Cut,Right End Cut\nA.step,40x40x4,0,100,90,90\n");
        try
        {
            Assert.Throws<InvalidDataException>(() => CuttingList.Load(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
