using OcctSharp;
using TPNA_V2.Domain;
using TPNA_V2.Geometry.Cad;
using TPNA_V2.Geometry.Export;
using TPNA_V2.Geometry.Mapping;
using TPNA_V2.Geometry.Recognition;

namespace TPNA_V2.Geometry.ImportTests;

/// <summary>
/// Real OCCT 3D verification for Phase 3 (complementary cope/saddle shared cuts):
/// builds genuine 3D coped round pipes, runs production recognition, nests with common cuts
/// enabled (discovering cyclic roll angles), exports via <see cref="PartExporter.WriteStock"/>,
/// and proves 0 mm³ 3D OCCT boolean intersection between consecutive exported solids.
/// Also verifies real customer fixtures (<c>32x2TubeProfileFrame</c> and <c>I Profile</c>).
/// </summary>
[Collection(RealFixtureCollection.Name)]
public sealed class CopeCommonCutExportTests : IDisposable
{
    private readonly ImportTestFiles files = new();

    public void Dispose() => files.Dispose();

    [Fact]
    public void Two_complementary_coped_round_pipes_with_arbitrary_cad_roll_share_cut_and_export_with_zero_3d_collision()
    {
        // Ø60x1.0 round pipe split by a perpendicular R=80 cylindrical cutter:
        // cope depth = 80 - sqrt(80^2 - 30^2) = 5.839 mm; wall bevel across 1 mm wall = 0.40 mm <= 0.5 mm.
        const double outerRadius = 30.0;
        const double innerRadius = 29.0;
        const double cutterRadius = 80.0;
        const double totalBlank = 1000.0;
        const double cutZ = 500.0;
        const double cadRollDeg = 37.0;
        const double kerfMm = 2.0;

        string pathA = files.At("pipe60x1-concave-cope.step");
        string pathB = files.At("pipe60x1-convex-cope-roll37.step");

        BuildComplementaryCopedPipes(outerRadius, innerRadius, cutterRadius, totalBlank, cutZ, cadRollDeg, pathA, pathB);

        IReadOnlyList<RecognitionOutcome> outcomes = PartRecognizer.RecognizeBatch(new[]
        {
            (new PartDefinitionId("PA"), "PA", pathA),
            (new PartDefinitionId("PB"), "PB", pathB),
        });

        RecognitionOutcome outA = outcomes[0];
        RecognitionOutcome outB = outcomes[1];
        Assert.NotNull(outA.Definition);
        Assert.NotNull(outB.Definition);
        Assert.Equal(SectionShape.RoundPipe, outA.Definition!.Profile.Measured.Shape);
        Assert.Equal(SectionShape.RoundPipe, outB.Definition!.Profile.Measured.Shape);

        // Both parts must carry a measured 360-bin BOUNDARY ComplexEndCut profile.
        Assert.True(outA.Definition.LeftEnd is ComplexEndCut || outA.Definition.RightEnd is ComplexEndCut);
        Assert.True(outB.Definition.LeftEnd is ComplexEndCut || outB.Definition.RightEnd is ComplexEndCut);
        Assert.True(!outA.Definition.LeftProfile.IsConstant || !outA.Definition.RightProfile.IsConstant);
        Assert.True(!outB.Definition.LeftProfile.IsConstant || !outB.Definition.RightProfile.IsConstant);

        var identity = outA.Definition.Contour is ContourProof contourProof
            ? new CrossSectionIdentity(outA.Definition.Profile.Measured.Shape, outA.Definition.Profile.Measured.Dimensions, contourProof)
            : throw new InvalidOperationException("Expected verified closed contour proof");

        var settings = new JobSettings(
            stockLengthMm: 6000,
            startGapMm: 0,
            interPartGapMm: 3,
            rightClampDeadzoneMm: 0,
            allowCommonCuts: true,
            kerfMm: kerfMm);

        var job = Job.Create(
            new JobId("COPE-PIPE-EXPORT"),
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
            Math.Abs(ordered[0].RollDegrees) > 1e-3 || Math.Abs(ordered[1].RollDegrees) > 1e-3,
            $"Expected non-zero cyclic roll discovery to undo {cadRollDeg}° CAD rotation, got ({ordered[0].RollDegrees}°, {ordered[1].RollDegrees}°)");

        ImportedPartDefinition def0 = ordered[0].InstanceId.Value.StartsWith("PA#", StringComparison.Ordinal) ? outA.Definition : outB.Definition;
        ImportedPartDefinition def1 = ordered[1].InstanceId.Value.StartsWith("PA#", StringComparison.Ordinal) ? outA.Definition : outB.Definition;
        string src0 = ordered[0].InstanceId.Value.StartsWith("PA#", StringComparison.Ordinal) ? pathA : pathB;
        string src1 = ordered[1].InstanceId.Value.StartsWith("PA#", StringComparison.Ordinal) ? pathA : pathB;

        (_, _, _, EndProfile effRight0) = EndProfileMath.TransformEnds(
            def0.LeftEnd, def0.RightEnd, def0.LeftProfile, def0.RightProfile,
            ordered[0].IsReversed, ordered[0].RollDegrees);
        (_, _, EndProfile effLeft1, _) = EndProfileMath.TransformEnds(
            def1.LeftEnd, def1.RightEnd, def1.LeftProfile, def1.RightProfile,
            ordered[1].IsReversed, ordered[1].RollDegrees);

        double adv = EndProfileMath.RequiredProfileAdvance(effRight0, effLeft1);
        Assert.True(adv < -5.0, $"Expected > 5 mm cope overlap recovery, got ProfileAdvanceMm={adv:F3}");

        var exportItems = new[]
        {
            new ExportPartInput(
                ordered[0].InstanceId.Value, src0, ordered[0].StartXMm, def0.LengthMm!.Value,
                ordered[0].IsReversed, AllowedOverlapBeforeMm: 0, RollDegrees: ordered[0].RollDegrees),
            new ExportPartInput(
                ordered[1].InstanceId.Value, src1, ordered[1].StartXMm, def1.LengthMm!.Value,
                ordered[1].IsReversed, AllowedOverlapBeforeMm: adv < 0 ? -adv : 0, RollDegrees: ordered[1].RollDegrees),
        };

        string stockStep = files.At("coped_pipes_shared_stock_001.step");
        ExportStockOutcome exportOutcome = PartExporter.WriteStock(1, "COPE-PIPE-EXPORT", stockStep, exportItems, stockLengthMm: 6000.0);

        Assert.Null(exportOutcome.FailureReason);
        Assert.Equal(ExportStockOutcome.Written, exportOutcome.Status);
        Assert.Equal(2, exportOutcome.SolidCount);

        AssertZeroPairwiseIntersection(stockStep, expectedSolidCount: 2);
    }

    [Fact]
    public void Two_identical_double_saddle_round_pipes_discover_90deg_cyclic_roll_and_export_with_zero_3d_collision()
    {
        // Ø60x1.0 round pipe coped at BOTH ends by an R=100 perpendicular header:
        // cope depth = 100 - sqrt(100^2 - 30^2) = 4.606 mm; when rolled 90°/270°, two identical
        // saddles interlock with flatness < 0.5 mm and recover > 4 mm of overlap.
        const double outerRadius = 30.0;
        const double innerRadius = 29.0;
        const double headerRadius = 100.0;
        const double blankLength = 500.0;
        const double kerfMm = 2.0;

        string partStep = files.At("pipe60x1-double-saddle-r100.step");
        using (Shape saddlePipe = BuildDoubleSaddlePipe(outerRadius, innerRadius, headerRadius, blankLength))
        {
            ShapeExchange.WriteStep(saddlePipe, partStep);
        }

        IReadOnlyList<RecognitionOutcome> outcomes = PartRecognizer.RecognizeBatch(new[]
        {
            (new PartDefinitionId("SADDLE"), "SADDLE", partStep),
        });
        RecognitionOutcome recognized = Assert.Single(outcomes);
        Assert.NotNull(recognized.Definition);
        Assert.IsType<ComplexEndCut>(recognized.Definition!.LeftEnd);
        Assert.IsType<ComplexEndCut>(recognized.Definition.RightEnd);
        Assert.False(recognized.Definition.LeftProfile.IsConstant);
        Assert.False(recognized.Definition.RightProfile.IsConstant);

        var identity = recognized.Definition.Contour is ContourProof contourProof
            ? new CrossSectionIdentity(recognized.Definition.Profile.Measured.Shape, recognized.Definition.Profile.Measured.Dimensions, contourProof)
            : throw new InvalidOperationException("Expected verified closed contour proof");

        var settings = new JobSettings(
            stockLengthMm: 6000,
            startGapMm: 0,
            interPartGapMm: 3,
            rightClampDeadzoneMm: 0,
            allowCommonCuts: true,
            kerfMm: kerfMm);

        var job = Job.Create(
            new JobId("SADDLE-90-ROLL"),
            identity,
            settings,
            new[] { new PartRequest(recognized.Definition, 2) });

        NestOutcome nest = Nester.Nest(job, new NestingOptions { Strategy = NestStrategy.FirstFitDecreasing });
        Assert.True(nest.IsSuccess, nest.UnsupportedReason);
        Assert.Empty(NestPlanValidator.Validate(job, nest.Result!));

        StockResult stock = Assert.Single(nest.Result!.Stocks);
        Placement[] ordered = stock.Placements.OrderBy(p => p.StartXMm).ToArray();
        Assert.Equal(2, ordered.Length);
        Assert.NotNull(ordered[1].CommonCut);
        Assert.True(
            ordered[0].RollDegrees is 90.0 or 270.0 || ordered[1].RollDegrees is 90.0 or 270.0,
            $"Expected 90° or 270° cyclic roll between identical saddles, got ({ordered[0].RollDegrees}°, {ordered[1].RollDegrees}°)");

        (_, _, _, EndProfile effRight0) = EndProfileMath.TransformEnds(
            recognized.Definition.LeftEnd, recognized.Definition.RightEnd,
            recognized.Definition.LeftProfile, recognized.Definition.RightProfile,
            ordered[0].IsReversed, ordered[0].RollDegrees);
        (_, _, EndProfile effLeft1, _) = EndProfileMath.TransformEnds(
            recognized.Definition.LeftEnd, recognized.Definition.RightEnd,
            recognized.Definition.LeftProfile, recognized.Definition.RightProfile,
            ordered[1].IsReversed, ordered[1].RollDegrees);

        double adv = EndProfileMath.RequiredProfileAdvance(effRight0, effLeft1);
        Assert.True(adv < -3.5, $"Expected > 3.5 mm saddle overlap recovery, got {adv:F3}");

        var exportItems = new[]
        {
            new ExportPartInput(
                ordered[0].InstanceId.Value, partStep, ordered[0].StartXMm, recognized.Definition.LengthMm!.Value,
                ordered[0].IsReversed, AllowedOverlapBeforeMm: 0, RollDegrees: ordered[0].RollDegrees),
            new ExportPartInput(
                ordered[1].InstanceId.Value, partStep, ordered[1].StartXMm, recognized.Definition.LengthMm!.Value,
                ordered[1].IsReversed, AllowedOverlapBeforeMm: adv < 0 ? -adv : 0, RollDegrees: ordered[1].RollDegrees),
        };

        string stockStep = files.At("saddle_90_roll_stock_001.step");
        ExportStockOutcome exportOutcome = PartExporter.WriteStock(1, "SADDLE-90-ROLL", stockStep, exportItems, stockLengthMm: 6000.0);

        Assert.Null(exportOutcome.FailureReason);
        Assert.Equal(ExportStockOutcome.Written, exportOutcome.Status);
        Assert.Equal(2, exportOutcome.SolidCount);

        AssertZeroPairwiseIntersection(stockStep, expectedSolidCount: 2);
    }

    [Fact]
    public void Real_32x2_and_IBeam_fixtures_nest_safely_without_false_cope_merges_and_zero_3d_collision()
    {
        string repoRoot = FindRepoRoot();

        // 1. TestFiles/32x2TubeProfileFrame (P1, P2 mitered; P3 coped both ends).
        string pipeDir = Path.Combine(repoRoot, "TestFiles", "32x2TubeProfileFrame", "naming", "STEP");
        if (Directory.Exists(pipeDir))
        {
            string p1 = Path.Combine(pipeDir, "P1-32x2-TubeProfile.step");
            string p2 = Path.Combine(pipeDir, "P2-32x2-TubeProfile.step");
            string p3 = Path.Combine(pipeDir, "P3-32x2-TubeProfile.step");
            if (File.Exists(p1) && File.Exists(p2) && File.Exists(p3))
            {
                var pipeOutcomes = PartRecognizer.RecognizeBatch(new[]
                {
                    (new PartDefinitionId("P1"), "P1", p1),
                    (new PartDefinitionId("P2"), "P2", p2),
                    (new PartDefinitionId("P3"), "P3", p3),
                });
                Assert.All(pipeOutcomes, o => Assert.NotNull(o.Definition));

                var defs = pipeOutcomes.Select(o => o.Definition!).ToArray();
                var grouped = CrossSectionGrouper.Group(defs);
                var group = Assert.Single(grouped.Groups);
                var job = Job.Create(
                    new JobId("REAL-32X2"),
                    group.Identity,
                    new JobSettings(6000, 0, 3, 0, allowCommonCuts: true, kerfMm: 2),
                    defs.Select(d => new PartRequest(d, 1)).ToArray());

                NestOutcome nest = Nester.Nest(job);
                Assert.True(nest.IsSuccess, nest.UnsupportedReason);
                Assert.Empty(NestPlanValidator.Validate(job, nest.Result!));

                // Export and prove 0 mm³ 3D collision across all placed 32x2 pipes.
                StockResult stock = Assert.Single(nest.Result!.Stocks);
                string stockPath = files.At("real_32x2_stock.step");
                ExportStockOutcome exported = ExportStockResult(job, stock, stockPath);
                Assert.Equal(ExportStockOutcome.Written, exported.Status);
                AssertZeroPairwiseIntersection(stockPath, expectedSolidCount: stock.Placements.Length);
            }
        }

        // 2. TestFiles/I Profile (P1, P2, P3 with unmeasured complex end, P4).
        string ibeamDir = Path.Combine(repoRoot, "TestFiles", "I Profile", "STEP");
        if (Directory.Exists(ibeamDir))
        {
            string[] ibeamFiles =
            {
                Path.Combine(ibeamDir, "P1-Hea HE100A(1)[1].step"),
                Path.Combine(ibeamDir, "P2-Hea HE100A(1)[2].step"),
                Path.Combine(ibeamDir, "P3-Hea HE100A(1)[5].step"),
                Path.Combine(ibeamDir, "P4-Hea HE100A(1)[7].step"),
            };
            if (ibeamFiles.All(File.Exists))
            {
                var ibeamOutcomes = PartRecognizer.RecognizeBatch(new[]
                {
                    (new PartDefinitionId("P1"), "P1", ibeamFiles[0]),
                    (new PartDefinitionId("P2"), "P2", ibeamFiles[1]),
                    (new PartDefinitionId("P3"), "P3", ibeamFiles[2]),
                    (new PartDefinitionId("P4"), "P4", ibeamFiles[3]),
                });
                Assert.All(ibeamOutcomes, o => Assert.NotNull(o.Definition));

                var defs = ibeamOutcomes.Select(o => o.Definition!).ToArray();
                var grouped = CrossSectionGrouper.Group(defs);
                var group = Assert.Single(grouped.Groups);
                var job = Job.Create(
                    new JobId("REAL-IBEAM"),
                    group.Identity,
                    new JobSettings(6000, 0, 3, 0, allowCommonCuts: true, kerfMm: 2),
                    defs.Select(d => new PartRequest(d, 1)).ToArray());

                NestOutcome nest = Nester.Nest(job);
                Assert.True(nest.IsSuccess, nest.UnsupportedReason);
                Assert.Empty(NestPlanValidator.Validate(job, nest.Result!));

                // P3's unmeasured complex end must NEVER falsely share a cut with any neighbour.
                StockResult stock = Assert.Single(nest.Result!.Stocks);
                Placement[] ordered = stock.Placements.OrderBy(p => p.StartXMm).ToArray();
                for (int i = 1; i < ordered.Length; i++)
                {
                    if (ordered[i].CommonCut is not null)
                    {
                        var prevDef = defs.Single(d => ordered[i - 1].InstanceId.Value.StartsWith(d.Id.Value + "#", StringComparison.Ordinal));
                        var currDef = defs.Single(d => ordered[i].InstanceId.Value.StartsWith(d.Id.Value + "#", StringComparison.Ordinal));
                        (_, EndCut prevRight, _, EndProfile prevProf) = EndProfileMath.TransformEnds(
                            prevDef.LeftEnd, prevDef.RightEnd, prevDef.LeftProfile, prevDef.RightProfile,
                            ordered[i - 1].IsReversed, ordered[i - 1].RollDegrees);
                        (EndCut currLeft, _, EndProfile currProf, _) = EndProfileMath.TransformEnds(
                            currDef.LeftEnd, currDef.RightEnd, currDef.LeftProfile, currDef.RightProfile,
                            ordered[i].IsReversed, ordered[i].RollDegrees);
                        Assert.False(prevRight is ComplexEndCut && prevProf.IsConstant);
                        Assert.False(currLeft is ComplexEndCut && currProf.IsConstant);
                    }
                }

                string stockPath = files.At("real_ibeam_stock.step");
                ExportStockOutcome exported = ExportStockResult(job, stock, stockPath);
                Assert.Equal(ExportStockOutcome.Written, exported.Status);
                AssertZeroPairwiseIntersection(stockPath, expectedSolidCount: stock.Placements.Length);
            }
        }
    }

    private static ExportStockOutcome ExportStockResult(Job job, StockResult stock, string outputPath)
    {
        var defsByInstance = job.Instances.ToDictionary(
            i => i.Id,
            i => job.Requests.Single(r => r.Definition.Id == i.DefinitionId).Definition);

        Placement[] ordered = stock.Placements.OrderBy(p => p.StartXMm).ToArray();
        var items = new ExportPartInput[ordered.Length];
        EndProfile prevRight = EndProfile.Constant;

        for (int i = 0; i < ordered.Length; i++)
        {
            Placement p = ordered[i];
            ImportedPartDefinition def = defsByInstance[p.InstanceId];
            (_, _, EndProfile effLeft, EndProfile effRight) = EndProfileMath.TransformEnds(
                def.LeftEnd, def.RightEnd, def.LeftProfile, def.RightProfile,
                p.IsReversed, p.RollDegrees);

            double allowedOverlap = 0;
            if (i > 0 && p.CommonCut is not null)
            {
                double adv = EndProfileMath.RequiredProfileAdvance(prevRight, effLeft);
                if (adv < 0) allowedOverlap = -adv;
            }

            items[i] = new ExportPartInput(
                p.InstanceId.Value,
                def.SourceFileName!,
                p.StartXMm,
                def.LengthMm!.Value,
                p.IsReversed,
                allowedOverlap,
                p.RollDegrees);
            prevRight = effRight;
        }

        return PartExporter.WriteStock(stock.Index, job.Id.Value, outputPath, items, stock.StockLengthMm);
    }

    private static void AssertZeroPairwiseIntersection(string stockStep, int expectedSolidCount)
    {
        using Shape compound = ShapeExchange.ReadStep(stockStep);
        Shape[] solids = compound.GetSubShapes(ShapeKind.Solid);
        Assert.Equal(expectedSolidCount, solids.Length);
        try
        {
            for (int i = 0; i < solids.Length; i++)
            {
                Assert.True(VolumeOf(solids[i]) > 100.0, $"solid[{i}] must have positive volume");
                for (int j = i + 1; j < solids.Length; j++)
                {
                    using Shape common = solids[i].Common(solids[j]);
                    double intersectionVolume = VolumeOf(common);
                    Assert.True(
                        intersectionVolume <= 1e-6,
                        $"Expected 0 mm^3 3D intersection between exported solids[{i}] and [{j}], got {intersectionVolume:F6} mm^3");
                }
            }
        }
        finally
        {
            foreach (Shape s in solids)
                s.Dispose();
        }
    }

    private static Shape BuildSplitRoundPipe(double outerRadius, double innerRadius, double length)
    {
        using Shape outer = ShapeFactory.CreateCylinder(outerRadius, length);
        using Shape inner = ShapeFactory.CreateCylinder(innerRadius, length + 40.0)
            .Transformed(ShapeTransform.CreateTranslation(0, 0, -20.0));
        using Shape full = outer.Cut(inner);

        double span = outerRadius * 4;
        using Shape posHalf = ShapeFactory.CreateBox(span, span, length + 40.0)
            .Transformed(ShapeTransform.CreateTranslation(-span / 2, 0, -20.0));
        using Shape negHalf = ShapeFactory.CreateBox(span, span, length + 40.0)
            .Transformed(ShapeTransform.CreateTranslation(-span / 2, -span, -20.0));

        using Shape h1 = full.Common(posHalf);
        using Shape h2 = full.Common(negHalf);
        return h1.Fuse(h2);
    }

    private static void BuildComplementaryCopedPipes(
        double outerRadius,
        double innerRadius,
        double cutterRadius,
        double totalBlank,
        double cutZ,
        double cadRollDeg,
        string pathA,
        string pathB)
    {
        using Shape pipe = BuildSplitRoundPipe(outerRadius, innerRadius, totalBlank);

        using Shape upperBox = ShapeFactory.CreateBox(outerRadius * 6, outerRadius * 6, totalBlank)
            .Transformed(ShapeTransform.CreateTranslation(-outerRadius * 3, -outerRadius * 3, cutZ));
        using Shape rawCyl = ShapeFactory.CreateCylinder(cutterRadius, outerRadius * 6);
        using Shape horizCyl = rawCyl
            .Transformed(ShapeTransform.CreateTranslation(0, 0, -outerRadius * 3))
            .Transformed(new ShapeTransform(0, 0, cutZ, 0, 1, 0, Math.PI / 2));
        using Shape tool = upperBox.Fuse(horizCyl);

        using Shape partA = pipe.Cut(tool);
        using Shape rawPartB = pipe.Common(tool);
        using Shape partB = rawPartB.Transformed(
            new ShapeTransform(0, 0, -cutZ + cutterRadius, 0, 0, 1, cadRollDeg * Math.PI / 180.0));

        Assert.True(ParametricSectionReader.TryRead(partA, out _, out string? whyA), whyA);
        Assert.True(ParametricSectionReader.TryRead(partB, out _, out string? whyB), whyB);

        ShapeExchange.WriteStep(partA, pathA);
        ShapeExchange.WriteStep(partB, pathB);
    }

    private static Shape BuildDoubleSaddlePipe(
        double outerRadius,
        double innerRadius,
        double headerRadius,
        double blankLength)
    {
        using Shape pipe = BuildSplitRoundPipe(outerRadius, innerRadius, blankLength);

        // Overshoot 2 mm inside both ends so the flat end caps are completely removed (no coplanar tangency).
        double clearOffset = Math.Sqrt(headerRadius * headerRadius - outerRadius * outerRadius) - 2.0;

        using Shape rawTop = ShapeFactory.CreateCylinder(headerRadius, outerRadius * 6);
        using Shape topHeader = rawTop
            .Transformed(ShapeTransform.CreateTranslation(0, 0, -outerRadius * 3))
            .Transformed(new ShapeTransform(0, 0, blankLength + clearOffset, 0, 1, 0, Math.PI / 2));

        using Shape rawBottom = ShapeFactory.CreateCylinder(headerRadius, outerRadius * 6);
        using Shape bottomHeader = rawBottom
            .Transformed(ShapeTransform.CreateTranslation(0, 0, -outerRadius * 3))
            .Transformed(new ShapeTransform(0, 0, -clearOffset, 0, 1, 0, Math.PI / 2));

        using Shape cutTop = pipe.Cut(topHeader);
        Shape cutBoth = cutTop.Cut(bottomHeader);
        Assert.True(ParametricSectionReader.TryRead(cutBoth, out _, out string? why), why);
        return cutBoth;
    }

    private static string FindRepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "TPNA_V2.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not locate TPNA_V2.sln above " + AppContext.BaseDirectory);
    }

    private static double VolumeOf(Shape shape)
    {
        if (shape.GetSubShapes(ShapeKind.Solid).Length == 0)
            return 0;
        double mass = shape.InspectProperties(InspectionPropertyKind.Volume).Mass;
        return double.IsFinite(mass) ? Math.Abs(mass) : 0;
    }
}
