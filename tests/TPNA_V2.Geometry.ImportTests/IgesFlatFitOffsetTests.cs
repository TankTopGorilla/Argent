using OcctSharp;
using TPNA_V2.Geometry.Cad;
using TPNA_V2.Geometry.Recognition;

namespace TPNA_V2.Geometry.ImportTests;

/// <summary>
/// Regression for the IGES square fixtures that the face census measured as
/// 2036×4636 mm / 36 mm walls on a 40×40×4 tube (a 50× error, caught by
/// <c>RealFixtureTests.Measured_section_matches_the_cutting_list_profile</c> and
/// <c>Step_and_iges_twins_agree_on_every_measurement</c>).
///
/// <para><b>Cause.</b> IGES stores a saw-cut plane as a <c>BSplineSurface</c>, so the census reaches
/// the flat-fit fallback in <c>ClassifySurface</c>. That fallback canonicalised the fitted NORMAL
/// (flipping it when its dominant component was negative) but stored the offset computed from the
/// UNFLIPPED normal. The pair <c>(n, d)</c> then describes a different plane, and
/// <c>TryPlaneSection</c> read a span that included the part's axial length instead of the wall.</para>
///
/// <para>These tests are pure-CAD (no domain), so they live in the fast ImportTests project.</para>
/// </summary>
[Collection(RealFixtureCollection.Name)]
public class IgasFlatFitOffsetTests
{
    private static string IgesDir => Path.Combine(RepoRoot,
        "TestFiles", "40x40x4SquareTubeWorkbenchChasisParts", "naming", "IGES");

    private static string RepoRoot
    {
        get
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

    /// <summary>
    /// Every approved 40×40×4 IGES part must measure 40×40 with a 4 mm wall. Four of the seven
    /// previously measured 2036×4636 / 376×3636 / 376×2036 with 36 mm walls.
    /// </summary>
    [Theory]
    [InlineData("P1")]
    [InlineData("P2")]
    [InlineData("P3")]
    [InlineData("P4")]
    [InlineData("P5")]
    [InlineData("P6")]
    [InlineData("P7")]
    public void Every_iges_square_part_measures_40x40x4(string part)
    {
        string dir = IgesDir;
        if (!Directory.Exists(dir))
        {
            return; // fixture set not present in this checkout
        }

        string path = Directory.GetFiles(dir, "*.igs")
            .Single(p => Path.GetFileName(p).StartsWith(part + "-", StringComparison.OrdinalIgnoreCase));

        using ImportedSolid? solid = CadImporter.TryImport(path, out string failure, out _);
        Assert.True(solid is not null, $"import failed for {Path.GetFileName(path)}: {failure}");

        bool ok = ParametricSectionReader.TryRead(solid!.Shape, out ParametricSection? section, out string? why);
        Assert.True(ok, $"{Path.GetFileName(path)}: the census refused this part ({why}); a 40x40x4 " +
                        "tube is the most ordinary prismatic section there is");

        // The section is 40 x 40 (either order) with a 4 mm wall on both axes.
        double d1 = section!.D1Mm, d2 = section.D2Mm;
        double minD = Math.Min(d1, d2), maxD = Math.Max(d1, d2);
        Assert.True(Math.Abs(minD - 40) <= 0.05 && Math.Abs(maxD - 40) <= 0.05,
            $"{Path.GetFileName(path)}: measured {d1:F4}x{d2:F4} mm, expected 40x40 (+-0.05). " +
            "A span in the thousands means the axial LENGTH leaked into the section width.");

        Assert.True(Math.Abs(section.Wall1Mm - 4) <= 0.05,
            $"{Path.GetFileName(path)}: wall1 {section.Wall1Mm:F4} mm, expected 4");
        Assert.True(Math.Abs(section.Wall2Mm - 4) <= 0.05,
            $"{Path.GetFileName(path)}: wall2 {section.Wall2Mm:F4} mm, expected 4");

        Assert.Equal("Square", section.Family);
    }
}
