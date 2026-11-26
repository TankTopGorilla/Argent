using OcctSharp;
using TPNA_V2.Domain;
using TPNA_V2.Geometry.Cad;
using TPNA_V2.Geometry.Export;
using TPNA_V2.Geometry.Mapping;
using TPNA_V2.Geometry.Recognition;

namespace TPNA_V2.Geometry.ImportTests;

/// <summary>
/// Fast synthetic CAD verification for Phase 6: two 45°-mitered 60x40x4 rectangular tubes exported
/// via <see cref="PartExporter.WriteStock"/> with <c>IsReversed = true</c> and
/// <c>AllowedOverlapBeforeMm = 60</c> recover the triangular miter overlap while having ZERO 3D
/// pairwise intersection volume in the exported STEP compound.
/// </summary>
[Collection(RealFixtureCollection.Name)]
public sealed class MiterCommonCutExportTests : IDisposable
{
    private readonly ImportTestFiles files = new();

    public void Dispose() => files.Dispose();

    [Fact]
    public void PartExporter_writes_two_45deg_mitered_tubes_with_reversed_mate_and_zero_3d_collision()
    {
        const double wide = 60.0;
        const double thin = 40.0;
        const double wall = 4.0;
        const double length = 500.0;
        const double kerf = 2.0;

        string partStep = files.At("trapezoid-60x40x4-45deg.step");
        using (Shape trapezoid = BuildTrapezoidMiterTube(wide, thin, wall, length))
        {
            Assert.True(ParametricSectionReader.TryRead(trapezoid, out _, out string? paramWhy), paramWhy);
            ShapeExchange.WriteStep(trapezoid, partStep);
        }

        // Miter flare across the 60 mm wide face at 45 deg is 60 mm.
        // Axial kerf for a 2 mm blade at 45 deg is 2 / cos(45 deg) = 2.828427 mm.
        double axialKerf = kerf / Math.Cos(45.0 * Math.PI / 180.0);
        double secondStartMm = length - wide + axialKerf; // 242.828427 mm (< 300 mm!)

        var items = new[]
        {
            new ExportPartInput("M#1", partStep, StartMm: 0, ExpectedLengthMm: length, IsReversed: false, AllowedOverlapBeforeMm: 0),
            new ExportPartInput("M#2", partStep, StartMm: secondStartMm, ExpectedLengthMm: length, IsReversed: true, AllowedOverlapBeforeMm: wide),
        };

        string stockStep = files.At("miter_stock_001.step");
        ExportStockOutcome outcome = PartExporter.WriteStock(1, "MITER", stockStep, items, stockLengthMm: 6000.0);

        Assert.Null(outcome.FailureReason);
        Assert.Equal(ExportStockOutcome.Written, outcome.Status);
        Assert.Equal(2, outcome.SolidCount);
        Assert.True(File.Exists(stockStep));

        // Total axial span recovers the triangular miter overlap (542.828 mm instead of 600+ mm).
        Assert.Equal(0.0, outcome.BBoxXMin, 2);
        Assert.Equal(secondStartMm + length, outcome.BBoxXMax, 2);
        Assert.Equal(wide, outcome.BBoxYMax - outcome.BBoxYMin, 2);
        Assert.Equal(thin, outcome.BBoxZMax - outcome.BBoxZMin, 2);

        // Re-open the exported STEP compound and prove ZERO 3D pairwise intersection volume!
        using Shape compound = ShapeExchange.ReadStep(stockStep);
        Shape[] solids = compound.GetSubShapes(ShapeKind.Solid);
        Assert.Equal(2, solids.Length);
        try
        {
            Assert.True(VolumeOf(solids[0]) > 1000.0, "solid 0 should have positive tube volume");
            Assert.Equal(VolumeOf(solids[0]), VolumeOf(solids[1]), 1);

            using Shape common = solids[0].Common(solids[1]);
            double intersectionVolume = VolumeOf(common);
            Assert.True(
                intersectionVolume <= 1e-6,
                $"Expected zero 3D intersection between reversed miter-mated solids, got {intersectionVolume:F6} mm^3");
        }
        finally
        {
            foreach (Shape s in solids)
                s.Dispose();
        }
    }

    [Fact]
    public void Square_tubes_with_perpendicular_world_planes_canonicalize_roll_and_export_with_zero_3d_collision()
    {
        const double side = 40.0;
        const double wall = 4.0;
        const double lengthA = 500.0;
        const double lengthB = 400.0;
        const double kerf = 2.0;

        string pathA = files.At("sq40-xz-miter.step");
        string pathB = files.At("sq40-yz-rotated-miter.step");

        // Part A: along world +Z, bottom Square (z=0), top 45 deg miter sloped in XZ.
        using (Shape tubeA = BuildSingleMiterTubeXZ(side, wall, lengthA, miterAtTop: true))
        {
            Assert.True(ParametricSectionReader.TryRead(tubeA, out _, out string? why), why);
            ShapeExchange.WriteStep(tubeA, pathA);
        }

        // Part B: 45 deg miter at bottom, rolled 90 deg around tube axis (perpendicular miter plane)
        // AND tilted onto world +Y axis so SectionBasis(axis) completely differs from Part A!
        using (Shape rawB = BuildSingleMiterTubeXZ(side, wall, lengthB, miterAtTop: false))
        using (Shape rolledB = rawB.Transformed(new ShapeTransform(0, 0, 0, 0, 0, 1, Math.PI / 2)))
        using (Shape tiltedB = rolledB.Transformed(new ShapeTransform(0, 0, 0, 1, 0, 0, -Math.PI / 2)))
        {
            Assert.True(ParametricSectionReader.TryRead(tiltedB, out _, out string? why), why);
            ShapeExchange.WriteStep(tiltedB, pathB);
        }

        // Recognize both CAD parts through the real production pipeline (with EndProfile canonicalization).
        IReadOnlyList<RecognitionOutcome> outcomes = PartRecognizer.RecognizeBatch(new[]
        {
            (new PartDefinitionId("PA"), "PA", pathA),
            (new PartDefinitionId("PB"), "PB", pathB),
        });
        RecognitionOutcome outA = outcomes[0];
        RecognitionOutcome outB = outcomes[1];
        Assert.NotNull(outA.Definition);
        Assert.NotNull(outB.Definition);

        var identity = outA.Definition!.Contour is ContourProof contourProof
            ? new CrossSectionIdentity(outA.Definition.Profile.Measured.Shape, outA.Definition.Profile.Measured.Dimensions, contourProof)
            : throw new InvalidOperationException("Expected verified closed contour proof");

        var settings = new JobSettings(
            stockLengthMm: 6000,
            startGapMm: 0,
            interPartGapMm: 3,
            rightClampDeadzoneMm: 0,
            allowCommonCuts: true,
            kerfMm: kerf);

        var job = Job.Create(
            new JobId("SQ-ROLL-EXPORT"),
            identity,
            settings,
            new[] { new PartRequest(outA.Definition, 1), new PartRequest(outB.Definition, 1) });

        NestOutcome nest = Nester.Nest(job, new NestingOptions { Strategy = NestStrategy.FirstFitDecreasing });
        Assert.True(nest.IsSuccess, nest.UnsupportedReason);
        Assert.Empty(NestPlanValidator.Validate(job, nest.Result!));

        StockResult stock = Assert.Single(nest.Result!.Stocks);
        Placement[] ordered = stock.Placements.OrderBy(p => p.StartXMm).ToArray();
        Assert.Equal(2, ordered.Length);
        Assert.NotNull(ordered[1].CommonCut);
        Assert.True(
            ordered[0].RollDegrees is 90.0 or 270.0 || ordered[1].RollDegrees is 90.0 or 270.0,
            $"Expected 90° or 270° roll for perpendicular square miter planes, got ({ordered[0].RollDegrees}°, {ordered[1].RollDegrees}°)");

        // Miter overlap recovered across the 40 mm face.
        double adv = EndProfileMath.RequiredProfileAdvance(
            ordered[0].IsReversed
                ? EndProfileMath.ReverseAxial(EndProfileMath.RollAxial(
                    (ordered[0].InstanceId.Value.StartsWith("PA#") ? outA.Definition : outB.Definition)!.LeftProfile,
                    ordered[0].RollDegrees))
                : EndProfileMath.RollAxial(
                    (ordered[0].InstanceId.Value.StartsWith("PA#") ? outA.Definition : outB.Definition)!.RightProfile,
                    ordered[0].RollDegrees),
            ordered[1].IsReversed
                ? EndProfileMath.ReverseAxial(EndProfileMath.RollAxial(
                    (ordered[1].InstanceId.Value.StartsWith("PA#") ? outA.Definition : outB.Definition)!.RightProfile,
                    ordered[1].RollDegrees))
                : EndProfileMath.RollAxial(
                    (ordered[1].InstanceId.Value.StartsWith("PA#") ? outA.Definition : outB.Definition)!.LeftProfile,
                    ordered[1].RollDegrees));

        double len0 = ordered[0].InstanceId.Value.StartsWith("PA#") ? lengthA : lengthB;
        double len1 = ordered[1].InstanceId.Value.StartsWith("PA#") ? lengthA : lengthB;
        string src0 = ordered[0].InstanceId.Value.StartsWith("PA#") ? pathA : pathB;
        string src1 = ordered[1].InstanceId.Value.StartsWith("PA#") ? pathA : pathB;

        var exportItems = new[]
        {
            new ExportPartInput(
                ordered[0].InstanceId.Value, src0, ordered[0].StartXMm, len0,
                ordered[0].IsReversed, AllowedOverlapBeforeMm: 0, RollDegrees: ordered[0].RollDegrees),
            new ExportPartInput(
                ordered[1].InstanceId.Value, src1, ordered[1].StartXMm, len1,
                ordered[1].IsReversed, AllowedOverlapBeforeMm: adv < 0 ? -adv : 0, RollDegrees: ordered[1].RollDegrees),
        };

        string stockStep = files.At("rolled_miter_stock_001.step");
        ExportStockOutcome exportOutcome = PartExporter.WriteStock(1, "SQ-ROLL-EXPORT", stockStep, exportItems, stockLengthMm: 6000.0);

        Assert.Null(exportOutcome.FailureReason);
        Assert.Equal(ExportStockOutcome.Written, exportOutcome.Status);
        Assert.Equal(2, exportOutcome.SolidCount);

        using Shape compound = ShapeExchange.ReadStep(stockStep);
        Shape[] solids = compound.GetSubShapes(ShapeKind.Solid);
        Assert.Equal(2, solids.Length);
        try
        {
            using Shape common = solids[0].Common(solids[1]);
            double intersectionVolume = VolumeOf(common);
            Assert.True(
                intersectionVolume <= 1e-6,
                $"Expected zero 3D intersection between rolled miter-mated square tubes, got {intersectionVolume:F6} mm^3");
        }
        finally
        {
            foreach (Shape s in solids)
                s.Dispose();
        }
    }

    private static Shape BuildSingleMiterTubeXZ(double side, double wall, double length, bool miterAtTop)
    {
        using Shape outerBox = ShapeFactory.CreateBox(side, side, length)
            .Transformed(ShapeTransform.CreateTranslation(-side / 2, -side / 2, 0));
        using Shape innerBox = ShapeFactory.CreateBox(side - 2 * wall, side - 2 * wall, length + 20)
            .Transformed(ShapeTransform.CreateTranslation(-(side / 2 - wall), -(side / 2 - wall), -10));
        using Shape rawTube = outerBox.Cut(innerBox);

        if (miterAtTop)
        {
            double topAtRightOver = length - 2.0 * side;
            using Shape topWedge = Prism(new[]
            {
                new GpPoint(-side / 2, -side, length),
                new GpPoint(1.5 * side, -side, length + side),
                new GpPoint(1.5 * side, -side, topAtRightOver),
            }, GpVec.Create(0, 2 * side, 0));
            return rawTube.Cut(topWedge);
        }

        double bottomAtRightOver = 2.0 * side;
        using Shape bottomWedge = Prism(new[]
        {
            new GpPoint(-side / 2, -side, 0),
            new GpPoint(1.5 * side, -side, bottomAtRightOver),
            new GpPoint(1.5 * side, -side, -side),
        }, GpVec.Create(0, 2 * side, 0));
        return rawTube.Cut(bottomWedge);
    }

    /// <summary>
    /// Builds a 60x40x4 rectangular tube extruded along +Z (0..length), with symmetric 45° miters
    /// cut across the wide (X) face at both ends (trapezoid shape /___\ in the Z-X plane):
    /// at X = -wide/2 the tube spans [0, length]; at X = +wide/2 it spans [wide, length - wide].
    /// </summary>
    private static Shape BuildTrapezoidMiterTube(double wide, double thin, double wall, double length)
    {
        using Shape outerBox = ShapeFactory.CreateBox(wide, thin, length)
            .Transformed(ShapeTransform.CreateTranslation(-wide / 2, -thin / 2, 0));
        using Shape innerBox = ShapeFactory.CreateBox(wide - 2 * wall, thin - 2 * wall, length + 20)
            .Transformed(ShapeTransform.CreateTranslation(-(wide / 2 - wall), -(thin / 2 - wall), -10));
        using Shape rawTube = outerBox.Cut(innerBox);

        // Top 45 deg miter plane: z = (length - wide/2) - x, so at x = -wide/2 => z = length
        // and at x = +wide/2 => z = length - wide. Overshoot the cutting prism past +x and +z
        // to avoid coplanar boolean tangencies.
        double topAtRightOver = length - 2.0 * wide; // at x = +1.5*wide
        using Shape topWedge = Prism(new[]
        {
            new GpPoint(-wide / 2, -thin, length),
            new GpPoint(1.5 * wide, -thin, length + wide),
            new GpPoint(1.5 * wide, -thin, topAtRightOver),
        }, GpVec.Create(0, 2 * thin, 0));

        // Bottom 45 deg miter plane: z = wide/2 + x, so at x = -wide/2 => z = 0
        // and at x = +wide/2 => z = wide.
        double bottomAtRightOver = 2.0 * wide; // at x = +1.5*wide
        using Shape bottomWedge = Prism(new[]
        {
            new GpPoint(-wide / 2, -thin, 0),
            new GpPoint(1.5 * wide, -thin, bottomAtRightOver),
            new GpPoint(1.5 * wide, -thin, -wide),
        }, GpVec.Create(0, 2 * thin, 0));

        using Shape afterTop = rawTube.Cut(topWedge);
        return afterTop.Cut(bottomWedge);
    }

    private static Shape Prism(IReadOnlyList<GpPoint> polygon, GpVec direction)
    {
        using Shape wire = ShapeFactory.CreatePolygonWire(polygon, close: true);
        using Shape face = ShapeFactory.CreatePlanarFace(wire);
        return face.Extrude(direction);
    }

    private static double VolumeOf(Shape shape)
    {
        if (shape.GetSubShapes(ShapeKind.Solid).Length == 0)
            return 0;
        double mass = shape.InspectProperties(InspectionPropertyKind.Volume).Mass;
        return double.IsFinite(mass) ? Math.Abs(mass) : 0;
    }
}
