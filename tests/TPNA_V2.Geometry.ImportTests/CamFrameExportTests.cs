using OcctSharp;
using TPNA_V2.Geometry.Export;
using TPNA_V2.Geometry.Recognition;
using TPNA_V2.Recognition.Isolation.Export;

namespace TPNA_V2.Geometry.ImportTests;

/// <summary>
/// Phase 7A verification for CAM export frame conventions (<see cref="ExportProtocol.FramePlusXStart"/>,
/// <see cref="ExportProtocol.FramePlusXEnd"/>, <see cref="ExportProtocol.FramePlusZStart"/>):
/// verifies exact exported bounding stations on disk AND verifies preview meshes remain in the
/// canonical stock frame.
/// </summary>
[Collection(RealFixtureCollection.Name)]
public sealed class CamFrameExportTests : IDisposable
{
    private readonly ImportTestFiles files = new();

    public void Dispose() => files.Dispose();

    [Fact]
    public void Plus_x_end_shifts_stock_to_negative_x_while_preview_mesh_stays_canonical()
    {
        const double length = 1000.0;
        const double stockLength = 6000.0;
        string partStep = WriteSquareTube(40.0, 4.0, length, "tube_40x40x4_1000.step");
        string stockStep = files.At("stock_plus_x_end.step");

        var items = new[] { new ExportPartInput("T#1", partStep, StartMm: 0.0, ExpectedLengthMm: length) };

        ExportStockOutcome outcome = PartExporter.WriteStock(
            1, "CAM", stockStep, items, stockLengthMm: stockLength,
            emitMesh: true, frameConvention: ExportProtocol.FramePlusXEnd);

        Assert.Null(outcome.FailureReason);
        Assert.Equal(ExportStockOutcome.Written, outcome.Status);
        Assert.Equal(1, outcome.SolidCount);

        // Exported BBox shifted by -stockLength: X in [-6000, -5000].
        Assert.Equal(-6000.0, outcome.BBoxXMin, 2);
        Assert.Equal(-5000.0, outcome.BBoxXMax, 2);
        Assert.Equal(-20.0, outcome.BBoxYMin, 2);
        Assert.Equal(20.0, outcome.BBoxYMax, 2);
        Assert.Equal(-20.0, outcome.BBoxZMin, 2);
        Assert.Equal(20.0, outcome.BBoxZMax, 2);

        // Verify the STEP bytes on disk carry the shifted coordinates.
        using Shape reloaded = ShapeExchange.ReadStep(stockStep);
        var (rx0, rx1) = SolidMeasurement.Stations(reloaded, (1, 0, 0));
        Assert.Equal(-6000.0, rx0, 2);
        Assert.Equal(-5000.0, rx1, 2);

        // Preview mesh MUST remain in canonical stock frame [0, 1000].
        Assert.Single(outcome.MeshBodies);
        double[] verts = outcome.MeshBodies[0].Vertices;
        double minMeshX = double.PositiveInfinity, maxMeshX = double.NegativeInfinity;
        for (int i = 0; i < verts.Length; i += 3)
        {
            if (verts[i] < minMeshX) minMeshX = verts[i];
            if (verts[i] > maxMeshX) maxMeshX = verts[i];
        }

        Assert.Equal(0.0, minMeshX, 1);
        Assert.Equal(1000.0, maxMeshX, 1);
    }

    [Fact]
    public void Plus_z_start_rotates_stock_to_plus_z_with_proper_rigid_transform()
    {
        const double length = 1000.0;
        const double stockLength = 6000.0;
        string partStep = WriteSquareTube(40.0, 4.0, length, "tube_40x40x4_1000_z.step");
        string stockStep = files.At("stock_plus_z_start.step");

        var items = new[] { new ExportPartInput("T#1", partStep, StartMm: 0.0, ExpectedLengthMm: length) };

        ExportStockOutcome outcome = PartExporter.WriteStock(
            1, "CAM", stockStep, items, stockLengthMm: stockLength,
            emitMesh: true, frameConvention: ExportProtocol.FramePlusZStart);

        Assert.Null(outcome.FailureReason);
        Assert.Equal(ExportStockOutcome.Written, outcome.Status);
        Assert.Equal(1, outcome.SolidCount);

        // Exported BBox rotated by (0,0,-1; 0,1,0; 1,0,0): Z in [0, 1000], X/Y in [-20, 20].
        Assert.Equal(-20.0, outcome.BBoxXMin, 2);
        Assert.Equal(20.0, outcome.BBoxXMax, 2);
        Assert.Equal(-20.0, outcome.BBoxYMin, 2);
        Assert.Equal(20.0, outcome.BBoxYMax, 2);
        Assert.Equal(0.0, outcome.BBoxZMin, 2);
        Assert.Equal(1000.0, outcome.BBoxZMax, 2);

        // Verify the STEP bytes on disk run along +Z from 0 to 1000 and preserve volume.
        using Shape reloaded = ShapeExchange.ReadStep(stockStep);
        var (rz0, rz1) = SolidMeasurement.Stations(reloaded, (0, 0, 1));
        Assert.Equal(0.0, rz0, 2);
        Assert.Equal(1000.0, rz1, 2);

        // Preview mesh MUST remain in canonical stock frame X in [0, 1000].
        Assert.Single(outcome.MeshBodies);
        double[] verts = outcome.MeshBodies[0].Vertices;
        double minMeshX = double.PositiveInfinity, maxMeshX = double.NegativeInfinity;
        for (int i = 0; i < verts.Length; i += 3)
        {
            if (verts[i] < minMeshX) minMeshX = verts[i];
            if (verts[i] > maxMeshX) maxMeshX = verts[i];
        }

        Assert.Equal(0.0, minMeshX, 1);
        Assert.Equal(1000.0, maxMeshX, 1);
    }

    [Fact]
    public void Unknown_frame_convention_fails_closed()
    {
        string partStep = WriteSquareTube(40.0, 4.0, 500.0, "tube_invalid_frame.step");
        string stockStep = files.At("stock_bad_frame.step");
        var items = new[] { new ExportPartInput("T#1", partStep, StartMm: 0.0, ExpectedLengthMm: 500.0) };

        ExportStockOutcome outcome = PartExporter.WriteStock(
            1, "CAM", stockStep, items, stockLengthMm: 6000.0,
            frameConvention: "minus-y-center");

        Assert.Equal(ExportStockOutcome.Failed, outcome.Status);
        Assert.Contains("unknown frame convention", outcome.FailureReason, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(stockStep));
    }

    private string WriteSquareTube(double size, double wall, double length, string fileName)
    {
        string path = files.At(fileName);
        using Shape outer = ShapeFactory.CreateBox(size, size, length)
            .Transformed(ShapeTransform.CreateTranslation(-size / 2.0, -size / 2.0, 0.0));
        using Shape inner = ShapeFactory.CreateBox(size - 2.0 * wall, size - 2.0 * wall, length + 20.0)
            .Transformed(ShapeTransform.CreateTranslation(-(size / 2.0 - wall), -(size / 2.0 - wall), -10.0));
        using Shape tube = outer.Cut(inner);
        ShapeExchange.WriteStep(tube, path);
        return path;
    }
}
