using OcctSharp;
using Argent.Domain;
using Argent.Geometry;
using Argent.Geometry.Cad;
using Argent.Geometry.Mapping;
using Argent.Recognition.Isolation.Export;

namespace Argent.Geometry.ImportTests;

/// <summary>
/// Phase 7A verification for <see cref="AssemblySplitter"/>: multi-body STEP assemblies with
/// identical parts at different 3D positions and rotations deduplicate into one STEP file per
/// unique geometry with accurate quantities, and every output STEP re-imports cleanly as 1 solid.
/// </summary>
[Collection(RealFixtureCollection.Name)]
public sealed class AssemblySplitterTests : IDisposable
{
    private readonly ImportTestFiles files = new();

    public void Dispose() => files.Dispose();

    [Fact]
    public void Splits_three_solid_weldment_and_deduplicates_rotated_identical_tubes()
    {
        string assemblyStep = files.At("weldment_3solids.step");
        string outputDir = files.At("split_out");

        // Build 3 solids:
        //  - Solid 1: 40x40x4x500 tube at origin along +Z
        //  - Solid 2: IDENTICAL 40x40x4x500 tube translated and arbitrarily rotated in 3D
        //  - Solid 3: DIFFERENT 40x40x4x800 tube translated away
        using (Shape tube500A = BuildSquareTube(40.0, 4.0, 500.0))
        using (Shape tube500Raw = BuildSquareTube(40.0, 4.0, 500.0))
        using (Shape tube500B = tube500Raw.Transformed(new ShapeTransform(250.0, -180.0, 90.0, 1.0 / Math.Sqrt(2.0), 1.0 / Math.Sqrt(2.0), 0.0, 0.82)))
        using (Shape tube800Raw = BuildSquareTube(40.0, 4.0, 800.0))
        using (Shape tube800 = tube800Raw.Transformed(ShapeTransform.CreateTranslation(-300.0, 400.0, 0.0)))
        using (Shape compound = ShapeFactory.CreateCompound(new[] { tube500A, tube500B, tube800 }))
        {
            ShapeExchange.WriteStep(compound, assemblyStep);
        }

        SplitAssemblyResult result = AssemblySplitter.Split(assemblyStep, outputDir);

        Assert.Null(result.FailureReason);
        Assert.True(result.Succeeded);
        Assert.Equal(3, result.TotalSolids);
        Assert.Equal(2, result.Parts.Length);

        SplitAssemblyPart first = result.Parts[0];
        SplitAssemblyPart second = result.Parts[1];
        Assert.Equal(2, first.Quantity);
        Assert.Equal(1, second.Quantity);
        Assert.Equal("weldment_3solids_Part_001", first.Name);
        Assert.Equal("weldment_3solids_Part_002", second.Name);
        Assert.True(first.VolumeMm3 > 0);
        Assert.True(first.SurfaceAreaMm2 > 0);
        Assert.InRange(first.LengthApproxMm, 500.0, 510.0);
        Assert.InRange(second.LengthApproxMm, 800.0, 810.0);

        foreach (SplitAssemblyPart part in result.Parts)
        {
            Assert.True(File.Exists(part.OutputPath), $"Expected STEP file at {part.OutputPath}");
            using Shape reloaded = ShapeExchange.ReadStep(part.OutputPath);
            Shape[] reloadedSolids = reloaded.GetSubShapes(ShapeKind.Solid);
            try
            {
                Assert.Single(reloadedSolids);
            }
            finally
            {
                foreach (Shape s in reloadedSolids)
                    s.Dispose();
            }

            // Confirm single-solid recovery via CadImporter as downstream recognition expects.
            using ImportedSolid? imported = CadImporter.TryImport(part.OutputPath, out string failure, out _);
            Assert.NotNull(imported);
            Assert.Equal(string.Empty, failure);
        }
    }

    [Fact]
    public void Fails_cleanly_when_file_has_zero_solids()
    {
        string faceOnlyStep = files.At("face_only.step");
        string outputDir = files.At("split_empty_out");

        using (Shape wire = ShapeFactory.CreatePolygonWire(new[]
        {
            new GpPoint(0, 0, 0),
            new GpPoint(40, 0, 0),
            new GpPoint(40, 40, 0),
            new GpPoint(0, 40, 0),
        }, close: true))
        using (Shape face = ShapeFactory.CreatePlanarFace(wire))
        {
            ShapeExchange.WriteStep(face, faceOnlyStep);
        }

        SplitAssemblyResult result = AssemblySplitter.Split(faceOnlyStep, outputDir);

        Assert.False(result.Succeeded);
        Assert.Equal(0, result.TotalSolids);
        Assert.Empty(result.Parts);
        Assert.False(string.IsNullOrWhiteSpace(result.FailureReason));
    }

    [Fact]
    public async Task IsolatedAssemblySplitter_runs_worker_process_end_to_end()
    {
        string? workerPath = FindReleaseWorker();
        if (workerPath is null)
            return;

        string assemblyStep = files.At("isolated_weldment.step");
        string outputDir = files.At("isolated_split_out");

        using (Shape a = BuildSquareTube(40.0, 4.0, 500.0))
        using (Shape bRaw = BuildSquareTube(40.0, 4.0, 500.0))
        using (Shape b = bRaw.Transformed(new ShapeTransform(100.0, 200.0, 300.0, 0.0, 1.0, 0.0, Math.PI / 2.0)))
        using (Shape c = BuildSquareTube(40.0, 4.0, 800.0))
        using (Shape compound = ShapeFactory.CreateCompound(new[] { a, b, c }))
        {
            ShapeExchange.WriteStep(compound, assemblyStep);
        }

        var splitter = new IsolatedAssemblySplitter(new AssemblySplitOptions
        {
            WorkerPath = workerPath,
            Timeout = TimeSpan.FromMinutes(2),
        });

        AssemblySplitResponse response = await splitter.SplitAsync(assemblyStep, outputDir);

        Assert.True(response.Succeeded, response.FailureReason);
        Assert.Equal(AssemblySplitProtocol.ProtocolVersion, response.ProtocolVersion);
        Assert.Equal(3, response.TotalSolids);
        Assert.Equal(2, response.Parts.Length);
        Assert.Equal(2, response.Parts[0].Quantity);
        Assert.Equal(1, response.Parts[1].Quantity);
        Assert.All(response.Parts, p => Assert.True(File.Exists(p.OutputPath)));
    }

    [Fact]
    public void Splits_touching_layered_iges_weldment_without_fusing_adjacent_tubes()
    {
        string assemblyIges = files.At("layered_touching_weldment.igs");
        string outputDir = files.At("layered_iges_split_out");

        // Three square tubes where tube A and tube B TOUCH flush along X = +20 mm (0.000 mm gap)
        // with shared edges, mimicking a SolidWorks weldment exported as default Type-144 IGES
        // where each body carries its own IGES layer (Level 0, 1, 2).
        using (Shape tube500A = BuildSquareTube(40.0, 4.0, 500.0))
        using (Shape tube500BRaw = BuildSquareTube(40.0, 4.0, 500.0))
        using (Shape tube500B = tube500BRaw.Transformed(ShapeTransform.CreateTranslation(40.0, 0.0, 0.0)))
        using (Shape tube800Raw = BuildSquareTube(40.0, 4.0, 800.0))
        using (Shape tube800 = tube800Raw.Transformed(ShapeTransform.CreateTranslation(80.0, 0.0, 0.0)))
        using (XdeDocument doc = XdeDocument.Create())
        {
            using (XdeTransaction tx = doc.BeginTransaction("add-layered-tubes"))
            {
                AddFreeFacesOnLayer(doc, tube500A, layer: null);
                AddFreeFacesOnLayer(doc, tube500B, layer: "1");
                AddFreeFacesOnLayer(doc, tube800, layer: "2");
                tx.Commit();
            }

            doc.WriteIges(assemblyIges);
        }

        SplitAssemblyResult result = AssemblySplitter.Split(assemblyIges, outputDir);

        Assert.True(result.Succeeded, result.FailureReason);
        Assert.Null(result.FailureReason);
        Assert.Equal(3, result.TotalSolids);
        Assert.Equal(2, result.Parts.Length);
        Assert.Equal(2, result.Parts[0].Quantity);
        Assert.Equal(1, result.Parts[1].Quantity);

        // Verify downstream recognition measures both exported STEP parts accurately.
        RecognitionOutcome firstRec = PartRecognizer.Recognize(
            new PartDefinitionId("IGES_P1"), result.Parts[0].Name, result.Parts[0].OutputPath);
        RecognitionOutcome secondRec = PartRecognizer.Recognize(
            new PartDefinitionId("IGES_P2"), result.Parts[1].Name, result.Parts[1].OutputPath);

        Assert.Equal(RecognitionStatus.Observed, firstRec.Observation.Status);
        Assert.Equal(RecognitionStatus.Observed, secondRec.Observation.Status);
        Assert.NotNull(firstRec.Definition);
        Assert.NotNull(secondRec.Definition);
        Assert.Equal(SectionShape.RectangularTube, firstRec.Definition!.Profile.Measured.Shape);
        Assert.Equal(SectionShape.RectangularTube, secondRec.Definition!.Profile.Measured.Shape);
        Assert.Equal(500.0, firstRec.Observation.LengthMm!.Value, precision: 2);
        Assert.Equal(800.0, secondRec.Observation.LengthMm!.Value, precision: 2);
    }

    [Fact]
    public void Splits_disjoint_flat_iges_assembly_and_rejects_unclosed_surface_iges()
    {
        string disjointIges = files.At("disjoint_flat.igs");
        string disjointOut = files.At("disjoint_flat_out");

        using (Shape tubeA = BuildSquareTube(40.0, 4.0, 500.0))
        using (Shape tubeBRaw = BuildSquareTube(40.0, 4.0, 500.0))
        using (Shape tubeB = tubeBRaw.Transformed(ShapeTransform.CreateTranslation(200.0, 0.0, 0.0)))
        using (Shape compound = ShapeFactory.CreateCompound(new[] { tubeA, tubeB }))
        {
            ShapeExchange.WriteIges(compound, disjointIges);
        }

        SplitAssemblyResult ok = AssemblySplitter.Split(disjointIges, disjointOut);
        Assert.True(ok.Succeeded, ok.FailureReason);
        Assert.Equal(2, ok.TotalSolids);
        SplitAssemblyPart part = Assert.Single(ok.Parts);
        Assert.Equal(2, part.Quantity);

        // Open single planar face exported as IGES must fail closed with an actionable message.
        string openIges = files.At("open_face.igs");
        string openOut = files.At("open_face_out");
        using (Shape wire = ShapeFactory.CreatePolygonWire(new[]
        {
            new GpPoint(0, 0, 0),
            new GpPoint(40, 0, 0),
            new GpPoint(40, 40, 0),
            new GpPoint(0, 40, 0),
        }, close: true))
        using (Shape face = ShapeFactory.CreatePlanarFace(wire))
        {
            ShapeExchange.WriteIges(face, openIges);
        }

        SplitAssemblyResult bad = AssemblySplitter.Split(openIges, openOut);
        Assert.False(bad.Succeeded);
        Assert.Equal(0, bad.TotalSolids);
        Assert.Empty(bad.Parts);
        Assert.False(string.IsNullOrWhiteSpace(bad.FailureReason));
    }

    private static void AddFreeFacesOnLayer(XdeDocument doc, Shape solid, string? layer)
    {
        Shape[] faces = solid.GetSubShapes(ShapeKind.Face);
        try
        {
            string[] layers = string.IsNullOrEmpty(layer) ? Array.Empty<string>() : new[] { layer };
            foreach (Shape face in faces)
            {
                doc.AddPart(face, new XdePartMetadata("FACE", null, layers, null));
            }
        }
        finally
        {
            foreach (Shape f in faces)
                f.Dispose();
        }
    }

    private static Shape BuildSquareTube(double size, double wall, double length)
    {
        using Shape outer = ShapeFactory.CreateBox(size, size, length)
            .Transformed(ShapeTransform.CreateTranslation(-size / 2.0, -size / 2.0, 0.0));
        using Shape inner = ShapeFactory.CreateBox(size - 2.0 * wall, size - 2.0 * wall, length + 20.0)
            .Transformed(ShapeTransform.CreateTranslation(-(size / 2.0 - wall), -(size / 2.0 - wall), -10.0));
        return outer.Cut(inner);
    }

    private static string? FindReleaseWorker()
    {
        DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(
                dir.FullName, "src", "Argent.Recognition.Worker", "bin", "Release", "net10.0-windows",
                "Argent.Recognition.Worker.exe");
            if (File.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }

        return null;
    }
}
