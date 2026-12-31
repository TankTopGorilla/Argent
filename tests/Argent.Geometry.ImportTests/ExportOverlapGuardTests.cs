using System.Runtime.CompilerServices;
using OcctSharp;
using Argent.Domain;
using Argent.Geometry.Export;
using Argent.Geometry.Mapping;
using Argent.Geometry.Recognition;
using Argent.Recognition.Isolation.Export;

namespace Argent.Geometry.ImportTests;

/// <summary>
/// Regression suite for the Cluster C export overlap guards:
/// <list type="bullet">
/// <item><see cref="ExportStationCheck.Validate"/> rejects length-swallowing
/// <c>AllowedOverlapBeforeMm &gt;= min(lenA, lenB)</c>.</item>
/// <item><see cref="PartExporter.WriteStock"/> runs an in-memory OCCT 3D boolean intersection check
/// on any 1D-overlapping pair even on <c>--format step</c> (default), failing closed and deleting
/// all stock artifacts when solids collide.</item>
/// <item>Legitimate 45° shared miters (<c>P2-40x40x4</c>) and 90°-rolled saddle interlocks
/// (<c>P3-32x2</c>) still pass with <c>Status == Written</c> and 0 mm³ intersection.</item>
/// </list>
/// </summary>
[Collection(RealFixtureCollection.Name)]
public sealed class ExportOverlapGuardTests : IDisposable
{
    private readonly ImportTestFiles files = new();

    public void Dispose() => files.Dispose();

    // ------------------------------------------------------------------ ExportStationCheck (pure)

    [Fact]
    public void ExportStation_rejects_length_swallowing_allowed_overlap()
    {
        // Equal to min(lenA, lenB) must be rejected.
        var equalSameLen = new[]
        {
            ("A#1", 0.0, 260.0, 0.0),
            ("A#2", 100.0, 260.0, 260.0),
        };
        string[] equalErrors = ExportStationCheck.Validate(equalSameLen, 6000.0);
        Assert.Contains(equalErrors, e =>
            e.Contains("A#2", StringComparison.Ordinal) &&
            e.Contains("allowed overlap", StringComparison.OrdinalIgnoreCase));

        // Greater than min(lenA, lenB) must be rejected even when stations do not overlap.
        var greaterNonOverlapping = new[]
        {
            ("A#1", 0.0, 260.0, 0.0),
            ("A#2", 300.0, 260.0, 300.0),
        };
        string[] greaterErrors = ExportStationCheck.Validate(greaterNonOverlapping, 6000.0);
        Assert.Contains(greaterErrors, e =>
            e.Contains("A#2", StringComparison.Ordinal) &&
            e.Contains("allowed overlap", StringComparison.OrdinalIgnoreCase));

        // Asymmetric lengths: allowance >= min(lenA, lenB) is rejected regardless of which neighbour is shorter.
        var shorterRight = new[]
        {
            ("Long#1", 0.0, 500.0, 0.0),
            ("Short#1", 400.0, 120.0, 120.0),
        };
        Assert.Contains(ExportStationCheck.Validate(shorterRight, 6000.0), e =>
            e.Contains("Short#1", StringComparison.Ordinal) &&
            e.Contains("allowed overlap", StringComparison.OrdinalIgnoreCase));

        var shorterLeft = new[]
        {
            ("Short#1", 0.0, 120.0, 0.0),
            ("Long#1", 10.0, 500.0, 120.0),
        };
        Assert.Contains(ExportStationCheck.Validate(shorterLeft, 6000.0), e =>
            e.Contains("Long#1", StringComparison.Ordinal) &&
            e.Contains("allowed overlap", StringComparison.OrdinalIgnoreCase));

        // Strictly below min(lenA, lenB) passes the pure 1D station arithmetic (3D guard catches steel overlap).
        var subLength = new[]
        {
            ("P1#1", 0.0, 260.0, 0.0),
            ("P1#2", 105.0, 260.0, 160.0),
        };
        Assert.Empty(ExportStationCheck.Validate(subLength, 6000.0));
    }

    // ------------------------------------------------------------------ Tampered plan spoofs (--format step)

    [Fact]
    public void PartExporter_rejects_tampered_non_shared_overlap_on_step_export_and_leaves_no_artifacts()
    {
        string p1 = FixturePath(
            Path.Combine("40x40x4SquareTubeWorkbenchChasisParts", "naming", "STEP", "P1-40x40x4 x 2.step"));

        var items = new[]
        {
            new ExportPartInput("P1#1", p1, StartMm: 0.0, ExpectedLengthMm: 260.0, AllowedOverlapBeforeMm: 0.0),
            new ExportPartInput("P1#2", p1, StartMm: 105.0, ExpectedLengthMm: 260.0, AllowedOverlapBeforeMm: 160.0),
        };

        string stockStep = files.At("spoof_non_shared_stock_001.step");
        string staleGCode = files.At("spoof_non_shared_stock_001.nc");
        string staleJson = files.At("spoof_non_shared_stock_001.toolpath.json");
        // Seed pre-existing stale artifacts to prove fail-closed deletion of all stock artifacts.
        File.WriteAllText(stockStep, "stale step");
        File.WriteAllText(stockStep + ".tmp", "stale step tmp");
        File.WriteAllText(staleGCode, "stale gcode");
        File.WriteAllText(staleJson, "stale json");

        ExportStockOutcome outcome = PartExporter.WriteStock(
            index: 1,
            jobId: "SPOOF-NONSHARED",
            path: stockStep,
            items: items,
            stockLengthMm: 6000.0,
            exportFormat: ExportProtocol.FormatStep,
            gcodePath: staleGCode,
            toolpathJsonPath: staleJson);

        Assert.Equal(ExportStockOutcome.Failed, outcome.Status);
        Assert.Null(outcome.Path);
        Assert.NotNull(outcome.FailureReason);
        Assert.Contains("P1#1", outcome.FailureReason, StringComparison.Ordinal);
        Assert.Contains("P1#2", outcome.FailureReason, StringComparison.Ordinal);
        Assert.Contains("mm³", outcome.FailureReason, StringComparison.Ordinal);
        Assert.False(File.Exists(stockStep), "failed stock must not leave a .step file on disk");
        Assert.False(File.Exists(stockStep + ".tmp"), "failed stock must not leave a .step.tmp file on disk");
        Assert.False(File.Exists(staleGCode), "failed stock must remove stale .nc artifact");
        Assert.False(File.Exists(staleJson), "failed stock must remove stale .toolpath.json artifact");
    }

    [Fact]
    public void PartExporter_rejects_spoofed_3mm_shared_cut_steel_overlap_on_step_export_and_leaves_no_step()
    {
        string p1 = FixturePath(
            Path.Combine("40x40x4SquareTubeWorkbenchChasisParts", "naming", "STEP", "P1-40x40x4 x 2.step"));

        var items = new[]
        {
            new ExportPartInput("P1#1", p1, StartMm: 0.0, ExpectedLengthMm: 260.0, AllowedOverlapBeforeMm: 0.0),
            new ExportPartInput(
                "P1#2", p1, StartMm: 257.0, ExpectedLengthMm: 260.0,
                AllowedOverlapBeforeMm: 5.0, CommonCutPartnerId: "P1#1"),
        };

        string stockStep = files.At("spoof_3mm_shared_stock_001.step");
        ExportStockOutcome outcome = PartExporter.WriteStock(
            index: 1,
            jobId: "SPOOF-3MM",
            path: stockStep,
            items: items,
            stockLengthMm: 6000.0,
            exportFormat: ExportProtocol.FormatStep);

        Assert.Equal(ExportStockOutcome.Failed, outcome.Status);
        Assert.Null(outcome.Path);
        Assert.NotNull(outcome.FailureReason);
        Assert.Contains("P1#1", outcome.FailureReason, StringComparison.Ordinal);
        Assert.Contains("P1#2", outcome.FailureReason, StringComparison.Ordinal);
        Assert.Contains("mm³", outcome.FailureReason, StringComparison.Ordinal);
        Assert.False(File.Exists(stockStep), "failed stock must not leave a .step file on disk");
        Assert.False(File.Exists(stockStep + ".tmp"), "failed stock must not leave a .step.tmp file on disk");
    }

    // ------------------------------------------------------------------ Legitimate overlapping geometry passes

    [Fact]
    public void PartExporter_allows_legitimate_45deg_shared_miter_P2_40x40x4_with_zero_3d_intersection()
    {
        string p2 = FixturePath(
            Path.Combine("40x40x4SquareTubeWorkbenchChasisParts", "naming", "STEP", "P2-40x40x4 x 2.step"));

        IReadOnlyList<RecognitionOutcome> recognized = PartRecognizer.RecognizeBatch(new[]
        {
            (new PartDefinitionId("P2"), "P2", p2),
        });
        ImportedPartDefinition def = Assert.Single(recognized).Definition!;
        var identity = def.Contour is ContourProof contourProof
            ? new CrossSectionIdentity(def.Profile.Measured.Shape, def.Profile.Measured.Dimensions, contourProof)
            : throw new InvalidOperationException("Expected verified closed contour proof for P2-40x40x4");

        var job = Job.Create(
            new JobId("MITER-P2-40X40X4"),
            identity,
            new JobSettings(
                stockLengthMm: 6000,
                startGapMm: 0,
                interPartGapMm: 3,
                rightClampDeadzoneMm: 0,
                allowCommonCuts: true,
                kerfMm: 2.0),
            new[] { new PartRequest(def, 2) });

        NestOutcome nest = Nester.Nest(job, new NestingOptions { Strategy = NestStrategy.FirstFitDecreasing });
        Assert.True(nest.IsSuccess, nest.UnsupportedReason);
        Assert.Empty(NestPlanValidator.Validate(job, nest.Result!));

        StockResult stock = Assert.Single(nest.Result!.Stocks);
        Placement[] ordered = stock.Placements.OrderBy(p => p.StartXMm).ToArray();
        Assert.Equal(2, ordered.Length);
        Assert.NotNull(ordered[1].CommonCut);

        (_, _, _, EndProfile effRight0) = EndProfileMath.TransformEnds(
            def.LeftEnd, def.RightEnd, def.LeftProfile, def.RightProfile,
            ordered[0].IsReversed, ordered[0].RollDegrees);
        (_, _, EndProfile effLeft1, _) = EndProfileMath.TransformEnds(
            def.LeftEnd, def.RightEnd, def.LeftProfile, def.RightProfile,
            ordered[1].IsReversed, ordered[1].RollDegrees);

        double adv = EndProfileMath.RequiredProfileAdvance(effRight0, effLeft1);
        Assert.True(adv < -35.0, $"Expected ~40 mm 45° miter overlap on P2-40x40x4, got {adv:F3} mm");
        Assert.True(
            ordered[1].StartXMm < ordered[0].StartXMm + def.LengthMm!.Value - ExportStationCheck.EpsilonMm,
            "Expected genuine 1D axial overlap so the 3D intersection guard actually executes on this pair");

        var items = new[]
        {
            new ExportPartInput(
                ordered[0].InstanceId.Value, p2, ordered[0].StartXMm, def.LengthMm!.Value,
                ordered[0].IsReversed, AllowedOverlapBeforeMm: 0, RollDegrees: ordered[0].RollDegrees),
            new ExportPartInput(
                ordered[1].InstanceId.Value, p2, ordered[1].StartXMm, def.LengthMm!.Value,
                ordered[1].IsReversed, AllowedOverlapBeforeMm: -adv, RollDegrees: ordered[1].RollDegrees,
                CommonCutPartnerId: ordered[0].InstanceId.Value),
        };

        string stockStep = files.At("legit_p2_40x40x4_miter_stock_001.step");
        ExportStockOutcome outcome = PartExporter.WriteStock(
            index: 1,
            jobId: "MITER-P2-40X40X4",
            path: stockStep,
            items: items,
            stockLengthMm: 6000.0,
            exportFormat: ExportProtocol.FormatStep);

        Assert.Null(outcome.FailureReason);
        Assert.Equal(ExportStockOutcome.Written, outcome.Status);
        Assert.Equal(2, outcome.SolidCount);
        Assert.True(File.Exists(stockStep));
        AssertZeroPairwiseIntersection(stockStep, expectedSolidCount: 2);
    }

    [Fact]
    public void PartExporter_allows_legitimate_90deg_rolled_P3_32x2_saddle_interlock_with_zero_3d_intersection()
    {
        string p3 = FixturePath(
            Path.Combine("32x2TubeProfileFrame", "naming", "STEP", "P3-32x2-TubeProfile.step"));

        IReadOnlyList<RecognitionOutcome> recognized = PartRecognizer.RecognizeBatch(new[]
        {
            (new PartDefinitionId("P3"), "P3", p3),
        });
        ImportedPartDefinition def = Assert.Single(recognized).Definition!;
        (_, _, _, EndProfile effRight0) = EndProfileMath.TransformEnds(
            def.LeftEnd, def.RightEnd, def.LeftProfile, def.RightProfile, false, 0);
        (_, _, EndProfile effLeft90, _) = EndProfileMath.TransformEnds(
            def.LeftEnd, def.RightEnd, def.LeftProfile, def.RightProfile, false, 90);
        double allowed = -EndProfileMath.RequiredProfileAdvance(effRight0, effLeft90);
        Assert.True(allowed > 28.0, $"Expected deep P3 saddle interlock allowance, got {allowed:F3} mm");

        double length = def.LengthMm!.Value;
        double secondStart = length - allowed + 3.0 + 1.0; // gap 3 mm + kerf 1 mm
        Assert.True(
            secondStart < length - ExportStationCheck.EpsilonMm,
            "Expected genuine 1D axial overlap so the 3D intersection guard actually executes on this pair");

        var items = new[]
        {
            new ExportPartInput("P3#1", p3, StartMm: 0.0, ExpectedLengthMm: length, IsReversed: false, AllowedOverlapBeforeMm: 0.0, RollDegrees: 0.0),
            new ExportPartInput("P3#2", p3, StartMm: secondStart, ExpectedLengthMm: length, IsReversed: false, AllowedOverlapBeforeMm: allowed, RollDegrees: 90.0),
        };

        string stockStep = files.At("legit_p3_32x2_interlock_stock_001.step");
        ExportStockOutcome outcome = PartExporter.WriteStock(
            index: 1,
            jobId: "INTERLOCK-P3-32X2",
            path: stockStep,
            items: items,
            stockLengthMm: 6000.0,
            exportFormat: ExportProtocol.FormatStep);

        Assert.Null(outcome.FailureReason);
        Assert.Equal(ExportStockOutcome.Written, outcome.Status);
        Assert.Equal(2, outcome.SolidCount);
        Assert.True(File.Exists(stockStep));
        AssertZeroPairwiseIntersection(stockStep, expectedSolidCount: 2);
    }

    // ------------------------------------------------------------------ helpers

    private static void AssertZeroPairwiseIntersection(string stockStep, int expectedSolidCount)
    {
        using Shape compound = ShapeExchange.ReadStep(stockStep);
        Shape[] solids = compound.GetSubShapes(ShapeKind.Solid);
        Assert.Equal(expectedSolidCount, solids.Length);
        try
        {
            for (int i = 0; i < solids.Length; i++)
            {
                for (int j = i + 1; j < solids.Length; j++)
                {
                    using Shape common = solids[i].Common(solids[j]);
                    double intersectionVolume = VolumeOf(common);
                    Assert.True(
                        intersectionVolume <= 1e-6,
                        FormattableString.Invariant(
                            $"Expected 0 mm³ 3D intersection between exported solids[{i}] and [{j}], got {intersectionVolume:F6} mm³"));
                }
            }
        }
        finally
        {
            foreach (Shape s in solids)
                s.Dispose();
        }
    }

    private static double VolumeOf(Shape shape)
    {
        Shape[] solids = shape.GetSubShapes(ShapeKind.Solid);
        try
        {
            if (solids.Length == 0)
                return 0.0;
        }
        finally
        {
            foreach (Shape s in solids)
                s.Dispose();
        }

        double mass;
        try
        {
            mass = shape.InspectProperties(InspectionPropertyKind.Volume).Mass;
        }
        catch (OcctException)
        {
            try
            {
                mass = shape.InspectAdaptiveProperties(InspectionPropertyKind.Volume, 1e-3).Properties.Mass;
            }
            catch (OcctException)
            {
                return double.PositiveInfinity;
            }
        }

        return double.IsFinite(mass) ? Math.Abs(mass) : double.PositiveInfinity;
    }

    private static string FixturePath(string relativeUnderTestFiles, [CallerFilePath] string sourceFile = "")
    {
        foreach (string? start in new[] { AppContext.BaseDirectory, Path.GetDirectoryName(sourceFile) })
        {
            DirectoryInfo? dir = string.IsNullOrEmpty(start) ? null : new DirectoryInfo(start);
            while (dir is not null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "Argent.sln")))
                {
                    string path = Path.Combine(dir.FullName, "TestFiles", relativeUnderTestFiles);
                    Assert.True(File.Exists(path), $"fixture missing: {path}");
                    return path;
                }

                dir = dir.Parent;
            }
        }

        throw new InvalidOperationException("Could not locate Argent.sln above " + AppContext.BaseDirectory);
    }
}
