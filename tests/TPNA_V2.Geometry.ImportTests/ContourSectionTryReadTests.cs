using OcctSharp;
using TPNA_V2.Geometry.Cad;
using TPNA_V2.Geometry.Recognition;

namespace TPNA_V2.Geometry.ImportTests;

/// <summary>
/// Proves the CAD half of the contour reader — <see cref="ContourSectionReader.TryRead"/> on a REAL
/// solid — against the face census, on both formats of the same part.
///
/// <para><b>Why this file exists.</b> Phase E's audit found the contour ACCEPT branch had no committed
/// test: <c>ContourSectionReaderTests</c> only exercises <c>TryClassify</c> on hand-built loops, and
/// the sole proof that <c>TryRead</c> reproduces the census was a disposable scratch probe (deleted,
/// correctly, as cleanup). The real CAD path was therefore untested — and after commit <c>b992c9c</c>
/// fixed the IGES flat-fit offset the census accepts nearly every fixture, so the contour path is
/// taken rarely. A path that is rarely taken and never tested is a path that rots silently.</para>
///
/// <para><b>What it pins.</b> For a STEP part and its IGES twin, the contour cut and the face census
/// must agree on the section within a tolerance far tighter than the 0.1 mm acceptance gate. That is
/// the property the whole refactor rests on: two independent measurements of the same geometry, via
/// completely different code paths, agreeing.</para>
/// </summary>
[Collection(RealFixtureCollection.Name)]
public class ContourSectionTryReadTests
{
    /// <summary>
    /// Agreement tolerance between the contour cut and the face census (mm). Measured spread at the
    /// production sampling (approximate: true, samplesPerCurve: 64): pipe 6.6E-03 mm on the OD,
    /// square/rect <= 2.8E-14 mm. 0.02 mm is ~3x the pipe's chord sagitta and still 5x tighter than
    /// the product's 0.1 mm gate.
    /// </summary>
    private const double AgreementMm = 0.02;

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

    private static string Fixture(string group, string format, string part) =>
        Directory.GetFiles(Path.Combine(RepoRoot, "TestFiles", group, "naming", format), "*.*")
            .Single(p => Path.GetFileName(p).StartsWith(part + "-", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Runs the contour cut on a real solid and returns what it measured, or fails with the reason.
    /// </summary>
    private static ParametricSection CutContour(string path)
    {
        using ImportedSolid? solid = CadImporter.TryImport(path, out string failure, out _);
        Assert.True(solid is not null, $"import failed for {Path.GetFileName(path)}: {failure}");

        var axis = SolidMeasurement.DetectAxis(solid!.Shape, out _);
        var (tMin, tMax) = SolidMeasurement.Stations(solid.Shape, axis);

        bool read = ContourSectionReader.TryRead(
            solid.Shape, axis, tMin + 0.5 * (tMax - tMin),
            out SectionContour? contour, out string? readReason);
        Assert.True(read,
            $"{Path.GetFileName(path)}: the contour cut refused this part ({readReason}); the cut is " +
            "the safety net for every part the face census cannot classify");

        Assert.NotNull(contour);
        Assert.True(contour!.Loops.Length >= 2,
            $"{Path.GetFileName(path)}: a tube section needs an outer contour and a bore, got " +
            $"{contour.Loops.Length} loop(s)");

        bool classified = ContourSectionReader.TryClassify(
            contour, axis, 0, tMax - tMin,
            out ParametricSection? section, out string? classifyReason);
        Assert.True(classified,
            $"{Path.GetFileName(path)}: a clean {contour.Loops.Length}-loop tube section must " +
            $"classify, refused with: {classifyReason}");

        return section!;
    }

    /// <summary>Runs the production face census on the same solid.</summary>
    private static ParametricSection? TryCensus(string path)
    {
        using ImportedSolid? solid = CadImporter.TryImport(path, out _, out _);
        Assert.True(solid is not null, $"import failed for {Path.GetFileName(path)}");

        return ParametricSectionReader.TryRead(solid!.Shape, out ParametricSection? section, out _)
            ? section
            : null;
    }

    /// <summary>
    /// The contour cut must reproduce the face census on a Ø32x2 pipe, in STEP and IGES. This is the
    /// case whose CAD half was previously proved only by a deleted scratch probe.
    /// </summary>
    [Theory]
    [InlineData("STEP")]
    [InlineData("IGES")]
    public void The_cut_agrees_with_the_census_on_a_round_pipe(string format)
    {
        string path = Fixture("32x2TubeProfileFrame", format, "P1");
        ParametricSection cut = CutContour(path);

        Assert.Equal("RoundPipe", cut.Family);
        Assert.Equal(32.0, cut.D1Mm, AgreementMm);
        Assert.Equal(32.0, cut.D2Mm, AgreementMm);
        Assert.Equal(2.0, cut.Wall1Mm, AgreementMm);
        Assert.Equal(2.0, cut.Wall2Mm, AgreementMm);

        // 360-sample support profile in the SHARED basis: a Ø32 tube reads 32.0, not the 16 mm radius.
        Assert.Equal(360, cut.OuterWidthsMm.Length);
        Assert.Equal(360, cut.InnerWidthsMm.Length);
        Assert.All(cut.OuterWidthsMm, w => Assert.Equal(32.0, w, 0.05));
        Assert.All(cut.InnerWidthsMm, w => Assert.Equal(28.0, w, 0.05));

        ParametricSection? census = TryCensus(path);
        if (census is not null)
        {
            Assert.Equal(census.Family, cut.Family);
            Assert.Equal(census.D1Mm, cut.D1Mm, AgreementMm);
            Assert.Equal(census.Wall1Mm, cut.Wall1Mm, AgreementMm);
        }
    }

    /// <summary>
    /// Same agreement on a 45x45x2 square tube. Both IGES and STEP arrive with rounded corners
    /// (R4 outer / R2 inner), so this also proves the corner-fillet handling survives the cut.
    /// </summary>
    [Theory]
    [InlineData("STEP")]
    [InlineData("IGES")]
    public void The_cut_agrees_with_the_census_on_a_square_tube(string format)
    {
        string path = Fixture("45x45x2SquareTubeFrame", format, "P1");
        ParametricSection cut = CutContour(path);

        Assert.Equal("Square", cut.Family);
        Assert.Equal(45.0, cut.D1Mm, AgreementMm);
        Assert.Equal(45.0, cut.D2Mm, AgreementMm);
        Assert.Equal(2.0, cut.Wall1Mm, AgreementMm);
        Assert.Equal(2.0, cut.Wall2Mm, AgreementMm);

        ParametricSection? census = TryCensus(path);
        if (census is not null)
        {
            Assert.Equal(census.Family, cut.Family);
            Assert.Equal(census.D1Mm, cut.D1Mm, AgreementMm);
            Assert.Equal(census.D2Mm, cut.D2Mm, AgreementMm);
            Assert.Equal(census.Wall1Mm, cut.Wall1Mm, AgreementMm);
        }
    }

    /// <summary>
    /// A rectangular section, where the two axes differ — proving the classifier does not simply
    /// assume a square.
    /// </summary>
    [Fact]
    public void The_cut_reads_a_rectangular_section_as_two_different_axes()
    {
        string path = Fixture("60x40x3.2RectangularTubeStairChasisParts", "STEP", "P1");
        ParametricSection cut = CutContour(path);

        Assert.Equal("RectangularTube", cut.Family);
        Assert.Equal(60.0, Math.Max(cut.D1Mm, cut.D2Mm), AgreementMm);
        Assert.Equal(40.0, Math.Min(cut.D1Mm, cut.D2Mm), AgreementMm);
        Assert.Equal(3.2, cut.Wall1Mm, AgreementMm);
        Assert.Equal(3.2, cut.Wall2Mm, AgreementMm);
    }

    /// <summary>
    /// The cut must REFUSE a multi-interval section by loop count rather than inventing a tube.
    /// Sigma cannot be laser cut, so this is the product's semantic verdict — and it must come from
    /// geometry, not from a face count that a format change could defeat.
    /// </summary>
    [Fact]
    public void The_cut_refuses_a_multi_interval_section_by_loop_count()
    {
        string path = Fixture("45x45SigmaProfileFrame", "STEP", "P1");

        using ImportedSolid? solid = CadImporter.TryImport(path, out string failure, out _);
        Assert.True(solid is not null, $"import failed: {failure}");

        var axis = SolidMeasurement.DetectAxis(solid!.Shape, out _);
        var (tMin, tMax) = SolidMeasurement.Stations(solid.Shape, axis);

        bool read = ContourSectionReader.TryRead(
            solid.Shape, axis, tMin + 0.5 * (tMax - tMin),
            out SectionContour? contour, out _);
        Assert.True(read, "the cut should still produce loops for a T-slot profile");

        bool classified = ContourSectionReader.TryClassify(
            contour!, axis, 0, tMax - tMin, out ParametricSection? section, out string? reason);

        Assert.False(classified, "a 6-loop T-slot section is not a tube and must be refused");
        Assert.Null(section);
        Assert.NotNull(reason);
        Assert.Contains("multi-interval", reason);
    }
}
