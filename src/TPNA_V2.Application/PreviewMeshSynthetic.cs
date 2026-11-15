using System.Collections.Immutable;
using TPNA_V2.Domain;
using TPNA_V2.Recognition.Isolation.Export;

namespace TPNA_V2.Application;

/// <summary>
/// The in-code 3D scene: one 40x40 box and two 40x40x4 square tubes on a 600 mm bar, with one shared
/// cut where the tubes meet. It exists so <c>--selftest</c> can render the preview screen with **no
/// CAD, no worker and no file** — a screen the smoke contract has to cover even on a machine where
/// the kernel never loads.
///
/// <para><b>Counts are part of the contract.</b> The geometry is a triangle soup of quads, so the
/// numbers are exact and asserted by a test and by the self-test itself: a box is 6 quads
/// (<see cref="BoxTriangles"/> = 12), a square tube is 16 quads one of which is the two end
/// annuli (<see cref="TubeTriangles"/> = 32), and the whole scene is
/// <see cref="TotalTriangles"/> = 76 triangles over <see cref="BodyCount"/> = 3 bodies.</para>
/// </summary>
public static class PreviewMeshSynthetic
{
    /// <summary>The bar the synthetic parts stand on (mm).</summary>
    public const double StockLengthMm = 600;

    /// <summary>The stock index and job id the synthetic result reports.</summary>
    public const int StockIndex = 1;

    /// <summary>The synthetic job id.</summary>
    public const string JobId = "synthetic";

    /// <summary>Bodies in the synthetic scene: one box and two tubes.</summary>
    public const int BodyCount = 3;

    /// <summary>Triangles of one closed box (six quads).</summary>
    public const int BoxTriangles = 12;

    /// <summary>Triangles of one square tube: 8 side quads plus 4 quads at each end annulus.</summary>
    public const int TubeTriangles = 32;

    /// <summary>Triangles in the whole synthetic scene.</summary>
    public const int TotalTriangles = BoxTriangles + (2 * TubeTriangles);

    /// <summary>Where the two tubes meet — the one shared cut the scene draws in red.</summary>
    public const double SharedCutXmm = 300;

    /// <summary>The outer half-extent of both sections (40 x 40 mm).</summary>
    public const double OuterHalfMm = 20;

    /// <summary>The bore half-extent of the tubes (40 - 2x4 mm wall).</summary>
    public const double BoreHalfMm = 16;

    /// <summary>Part ids, one per legend row.</summary>
    public const string BoxPartId = "BOX-40x40x4";

    /// <summary>Part id of the two tubes.</summary>
    public const string TubePartId = "TUBE-40x40x4";

    /// <summary>The synthetic payload: three bodies, stock-local millimetres, axis X.</summary>
    public static PreviewMeshFile CreateMesh()
    {
        var bodies = new[]
        {
            new PreviewBodyMesh($"{BoxPartId}#1", BoxPartId, PreviewPalette.ColourKeyFor(BoxPartId), 0, 120,
                Box(0, 120, OuterHalfMm, OuterHalfMm), Identity(BoxTriangles * 3)),
            new PreviewBodyMesh($"{TubePartId}#1", TubePartId, PreviewPalette.ColourKeyFor(TubePartId), 140, 160,
                Tube(140, SharedCutXmm, OuterHalfMm, BoreHalfMm), Identity(TubeTriangles * 3)),
            new PreviewBodyMesh($"{TubePartId}#2", TubePartId, PreviewPalette.ColourKeyFor(TubePartId), SharedCutXmm, 160,
                Tube(SharedCutXmm, SharedCutXmm + 160, OuterHalfMm, BoreHalfMm), Identity(TubeTriangles * 3)),
        };

        return PreviewMeshFile.Create(
            new PreviewStockMesh(JobId, StockIndex, "synthetic_001.step", StockLengthMm, bodies));
    }

    /// <summary>
    /// The result that goes with <see cref="CreateMesh"/>: three placements, the second of which
    /// shares its cut with the first at <see cref="SharedCutXmm"/>. This is where the preview's red
    /// marks come from — the same field the 2D bar reads.
    /// </summary>
    public static PrototypeResult CreateResult()
    {
        var rows = ImmutableArray.Create(
            new PlacedRow($"{BoxPartId}#1", BoxPartId, 120, 0, null),
            new PlacedRow($"{TubePartId}#1", TubePartId, 160, 140, null),
            new PlacedRow($"{TubePartId}#2", TubePartId, 160, SharedCutXmm, $"{TubePartId}#1"));

        var stock = new StockRow(
            StockIndex,
            rows,
            StockLengthMm - 120 - 160 - 160,
            CommonCutCount: 1);

        var job = new JobReport(
            JobId,
            "synthetic",
            ImmutableArray.Create(stock),
            ImmutableArray<UnplacedPart>.Empty,
            Utilization: (120 + 160 + 160) / StockLengthMm);

        return new PrototypeResult(
            new PrototypeRunSettings("ffd", StockLengthMm, 0, 4, 0, "STEP", 1),
            ImmutableArray<DefinitionReport>.Empty,
            ImmutableArray.Create(job),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);
    }

    /// <summary>The identity index list a triangle soup needs: 0,1,2,3,...</summary>
    private static int[] Identity(int count)
    {
        var indices = new int[count];
        for (int i = 0; i < count; i++) indices[i] = i;
        return indices;
    }

    /// <summary>A closed box between two X stations, section ±halfY by ±halfZ. 12 triangles.</summary>
    internal static double[] Box(double x0, double x1, double halfY, double halfZ)
    {
        var vertices = new List<double>(BoxTriangles * 9);
        double y = halfY;
        double z = halfZ;

        // +X and -X caps.
        Quad(vertices, (x1, -y, -z), (x1, -y, z), (x1, y, z), (x1, y, -z));
        Quad(vertices, (x0, -y, -z), (x0, y, -z), (x0, y, z), (x0, -y, z));
        // -Y and +Y walls.
        Quad(vertices, (x0, -y, -z), (x1, -y, -z), (x1, -y, z), (x0, -y, z));
        Quad(vertices, (x0, y, -z), (x0, y, z), (x1, y, z), (x1, y, -z));
        // -Z and +Z walls.
        Quad(vertices, (x0, -y, -z), (x0, y, -z), (x1, y, -z), (x1, -y, -z));
        Quad(vertices, (x0, -y, z), (x1, -y, z), (x1, y, z), (x0, y, z));

        return vertices.ToArray();
    }

    /// <summary>
    /// An open-ended square tube: four outer walls, four bore walls and an annulus at each end.
    /// 16 quads = 32 triangles.
    /// </summary>
    internal static double[] Tube(double x0, double x1, double outer, double bore)
    {
        var vertices = new List<double>(TubeTriangles * 9);
        double o = outer;
        double i = bore;

        // Outer walls (outside faces).
        Quad(vertices, (x0, -o, -o), (x1, -o, -o), (x1, -o, o), (x0, -o, o));
        Quad(vertices, (x0, o, -o), (x0, o, o), (x1, o, o), (x1, o, -o));
        Quad(vertices, (x0, -o, -o), (x0, o, -o), (x1, o, -o), (x1, -o, -o));
        Quad(vertices, (x0, -o, o), (x1, -o, o), (x1, o, o), (x0, o, o));
        // Bore walls (seen through the ends; the renderer draws back faces too).
        Quad(vertices, (x0, -i, -i), (x0, -i, i), (x1, -i, i), (x1, -i, -i));
        Quad(vertices, (x0, i, -i), (x1, i, -i), (x1, i, i), (x0, i, i));
        Quad(vertices, (x0, -i, -i), (x1, -i, -i), (x1, i, -i), (x0, i, -i));
        Quad(vertices, (x0, -i, i), (x0, i, i), (x1, i, i), (x1, -i, i));
        // End annuli: four trapezoids per end.
        Annulus(vertices, x0, o, i);
        Annulus(vertices, x1, o, i);

        return vertices.ToArray();
    }

    private static void Annulus(List<double> vertices, double x, double outer, double bore)
    {
        double o = outer;
        double i = bore;

        Quad(vertices, (x, -o, -o), (x, o, -o), (x, i, -i), (x, -i, -i));
        Quad(vertices, (x, o, -o), (x, o, o), (x, i, i), (x, i, -i));
        Quad(vertices, (x, o, o), (x, -o, o), (x, -i, i), (x, i, i));
        Quad(vertices, (x, -o, o), (x, -o, -o), (x, -i, -i), (x, -i, i));
    }

    private static void Quad(
        List<double> vertices,
        (double X, double Y, double Z) a,
        (double X, double Y, double Z) b,
        (double X, double Y, double Z) c,
        (double X, double Y, double Z) d)
    {
        Append(vertices, a);
        Append(vertices, b);
        Append(vertices, c);
        Append(vertices, a);
        Append(vertices, c);
        Append(vertices, d);
    }

    private static void Append(List<double> vertices, (double X, double Y, double Z) point)
    {
        vertices.Add(point.X);
        vertices.Add(point.Y);
        vertices.Add(point.Z);
    }
}
