using OcctSharp;

namespace Argent.Geometry.ImportTests;

/// <summary>
/// Files used by the import tests: three COMMITTED fixtures (see <c>fixtures/README.md</c>)
/// plus one generated single-solid STEP.
/// <para>Only the single-solid control is generated, because OcctSharp 8.0.1 exposes no STEP
/// writer unit control - the inch pins therefore read committed fixtures instead of writing
/// inch files. Readers still honour the declared units, which is what those fixtures prove.</para>
/// </summary>
internal sealed class ImportTestFiles : IDisposable
{
    public string Root { get; } = Path.Combine(
        Path.GetTempPath(), "argent-import-tests", Guid.NewGuid().ToString("N"));

    public ImportTestFiles() => Directory.CreateDirectory(Root);

    public string At(string name) => System.IO.Path.Combine(Root, name);

    public void Dispose()
    {
        try { Directory.Delete(Root, true); }
        catch (IOException) { }
    }

    /// <summary>Absolute path of a committed fixture copied next to the test assembly.</summary>
    public static string Fixture(string name) => System.IO.Path.Combine(AppContext.BaseDirectory, "fixtures", name);

    public static Shape Cube(double sizeMm) => ShapeFactory.CreateBox(sizeMm, sizeMm, sizeMm);

    public static void WriteStep(string path, Shape shape) => ShapeExchange.WriteStep(shape, path);

    public static (double X0, double Y0, double Z0, double X1, double Y1, double Z1) Bounds(Shape shape)
    {
        BoundingBox3d box = shape.GetBoundingBox();
        return (box.Minimum.X, box.Minimum.Y, box.Minimum.Z, box.Maximum.X, box.Maximum.Y, box.Maximum.Z);
    }

    public static double Volume(Shape shape) =>
        shape.InspectProperties(InspectionPropertyKind.Volume).Mass;
}
