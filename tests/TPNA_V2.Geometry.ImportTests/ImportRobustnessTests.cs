using Occt;
using TPNA_V2.Geometry.Cad;

namespace TPNA_V2.Geometry.ImportTests;

public sealed class ImportRobustnessTests : IDisposable
{
    private readonly ImportTestFiles files = new();

    // Native resolution must be configured before the JIT compiles a method that mentions an
    // Occt type (the same rule as PartRecognizer/PartExporter).
    static ImportRobustnessTests() => NativeLoader.Configure();

    public void Dispose() => files.Dispose();

    [Fact]
    public void Step_written_in_inches_is_read_as_millimetres()
    {
        string path = files.At("inch.step");
        ImportTestFiles.WriteStep(path, ImportTestFiles.Cube(25.4), "INCH");
        Assert.Contains("CONVERSION_BASED_UNIT('INCH'", File.ReadAllText(path));

        ImportedSolid? solid = CadImporter.TryImport(path, out string failure, out bool parsedButNoSolid);

        Assert.NotNull(solid);
        Assert.False(parsedButNoSolid, failure);
        var b = ImportTestFiles.Bounds(solid!.Shape);
        Assert.Equal(25.4, b.X1 - b.X0, 6);
        Assert.Equal(16387.064, ImportTestFiles.Volume(solid.Shape), 3);
    }

    [Fact]
    public void Iges_written_with_the_inch_flag_is_read_as_millimetres()
    {
        string path = files.At("inch.igs");
        ImportTestFiles.WriteIgesWithInchFlag(path);

        ImportedSolid? solid = CadImporter.TryImport(path, out string failure, out bool parsedButNoSolid);

        Assert.NotNull(solid);
        Assert.False(parsedButNoSolid, failure);
        var b = ImportTestFiles.Bounds(solid!.Shape);
        Assert.Equal(645.16, b.X1 - b.X0, 3);
    }

    [Fact]
    public void A_single_solid_step_still_imports()
    {
        string path = files.At("one.step");
        ImportTestFiles.WriteStep(path, ImportTestFiles.Cube(20), null);

        ImportedSolid? solid = CadImporter.TryImport(path, out string failure, out bool parsedButNoSolid);

        Assert.NotNull(solid);
        Assert.False(parsedButNoSolid, failure);
        Assert.Equal(8000.0, ImportTestFiles.Volume(solid!.Shape), 3);
    }

    [Fact]
    public void Two_solid_step_is_refused_with_a_named_reason()
    {
        string path = files.At("two.step");
        ImportTestFiles.WriteTwoSolidStep(path);

        ImportedSolid? solid = CadImporter.TryImport(path, out string failure, out bool parsedButNoSolid);

        Assert.Null(solid);
        Assert.True(parsedButNoSolid);
        Assert.Contains("2 solids", failure);
        Assert.DoesNotContain("sewing", failure);
    }
}
