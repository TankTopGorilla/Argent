using TPNA_V2.Application;
using TPNA_V2.Cli;

namespace TPNA_V2.Cli.Tests;

public class PartFileResolverTests
{
    private static string SqStepDir() => Path.Combine(
        RepoRoot(), "TestFiles", "40x40x4SquareTubeWorkbenchChasisParts", "naming", "STEP");

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TPNA_V2.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("TPNA_V2.sln not found");
    }

    [Fact]
    public void A_cutting_list_SLDPRT_name_resolves_to_the_matching_STEP_file()
    {
        string path = PartFileResolver.Resolve(SqStepDir(), "P3-40x40x4 x 4.SLDPRT", "STEP");

        Assert.Equal("P3-40x40x4 x 4.step", Path.GetFileName(path));
    }

    [Fact]
    public void A_missing_file_reports_the_searched_stem()
    {
        FileNotFoundException error = Assert.Throws<FileNotFoundException>(
            () => PartFileResolver.Resolve(SqStepDir(), "NOPE.SLDPRT", "STEP"));

        Assert.Contains("NOPE", error.Message);
    }
}
