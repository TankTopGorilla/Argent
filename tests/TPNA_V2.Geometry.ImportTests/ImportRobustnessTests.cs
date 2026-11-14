using TPNA_V2.Geometry.Cad;

namespace TPNA_V2.Geometry.ImportTests;

[Collection(RealFixtureCollection.Name)]
public sealed class ImportRobustnessTests : IDisposable
{
    private readonly ImportTestFiles files = new();

    public void Dispose() => files.Dispose();

    [Fact]
    public void Step_written_in_inches_is_read_as_millimetres()
    {
        // Committed fixture: a 25.4 mm cube whose STEP header declares CONVERSION_BASED_UNIT('INCH').
        string path = ImportTestFiles.Fixture("box-inch.step");
        Assert.Contains("CONVERSION_BASED_UNIT('INCH'", File.ReadAllText(path));

        ImportedSolid? solid = CadImporter.TryImport(path, out string failure, out bool parsedButNoSolid);
        using (solid)
        {
            Assert.NotNull(solid);
            Assert.False(parsedButNoSolid, failure);
            var b = ImportTestFiles.Bounds(solid!.Shape);
            Assert.Equal(25.4, b.X1 - b.X0, 6);
            Assert.Equal(16387.064, ImportTestFiles.Volume(solid.Shape), 3);
        }
    }

    [Fact]
    public void Iges_written_with_the_inch_flag_is_read_as_millimetres()
    {
        // Committed fixture: the same cube with the IGES global section declaring inches (2HIN).
        string path = ImportTestFiles.Fixture("box-inch.igs");
        Assert.Contains("2HIN", File.ReadAllText(path));

        ImportedSolid? solid = CadImporter.TryImport(path, out string failure, out bool parsedButNoSolid);
        using (solid)
        {
            Assert.NotNull(solid);
            Assert.False(parsedButNoSolid, failure);
            var b = ImportTestFiles.Bounds(solid!.Shape);
            Assert.Equal(645.16, b.X1 - b.X0, 3);
        }
    }

    [Fact]
    public void A_single_solid_step_still_imports()
    {
        string path = files.At("one.step");
        using (OcctSharp.Shape cube = ImportTestFiles.Cube(20))
            ImportTestFiles.WriteStep(path, cube);

        ImportedSolid? solid = CadImporter.TryImport(path, out string failure, out bool parsedButNoSolid);
        using (solid)
        {
            Assert.NotNull(solid);
            Assert.False(parsedButNoSolid, failure);
            Assert.Equal(8000.0, ImportTestFiles.Volume(solid!.Shape), 3);
        }
    }

    [Fact]
    public void Two_solid_step_is_refused_with_a_named_reason()
    {
        // Committed fixture: a compound of two 20 mm cubes 30 mm apart.
        string path = ImportTestFiles.Fixture("two-solids.step");

        ImportedSolid? solid = CadImporter.TryImport(path, out string failure, out bool parsedButNoSolid);

        Assert.Null(solid);
        Assert.True(parsedButNoSolid);
        Assert.Contains("2 solids", failure);
        Assert.DoesNotContain("sewing", failure);
    }
}
