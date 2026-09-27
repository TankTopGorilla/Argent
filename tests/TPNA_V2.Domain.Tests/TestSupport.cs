using TPNA_V2.Domain;

namespace TPNA_V2.Domain.Tests;

/// <summary>
/// Shared builders mirroring the owner's real cutting lists
/// (docs/TPNA_V2_Phase01_Fixture_Manifest.csv). Quantities are the Phase-0.1 A3
/// checks: SQ = 7 definitions / 19 instances, RECT = 6 definitions / 12 instances.
/// End angles are the measured normal-vs-axis angles; the CSV saw angle is 90 − normal (B9).
/// </summary>
internal static class TestSupport
{
    public static readonly ContourIdentity SqContour = new("contour:40x40x4");
    public static readonly ContourIdentity RectContour = new("contour:60x40x3.2");
    public static readonly ContourIdentity SigmaContour = new("contour:sigma:60x40x3");
    public static readonly ContourIdentity FiftyContour = new("contour:50x50x3");

    public static ProfileData Verified(SectionShape shape, decimal widthMm, decimal heightMm, decimal wallMm) =>
        new(new MeasuredProfile(shape, new TubeProfileDimensions(widthMm, heightMm, wallMm)),
            correction: null,
            ProfileValidationStatus.Verified);

    public static ProfileData VerifiedPipe(decimal outsideDiameterMm, decimal wallMm) =>
        new(new MeasuredProfile(SectionShape.RoundPipe, new PipeProfileDimensions(outsideDiameterMm, wallMm)),
            correction: null,
            ProfileValidationStatus.Verified);

    public static ImportedPartDefinition Def(
        string id,
        string name,
        ProfileData profile,
        EndCut? left = null,
        EndCut? right = null,
        ContourIdentity? contour = null) =>
        new(new PartDefinitionId(id),
            name,
            sourceFileName: name + ".step",
            profile,
            left ?? new SquareEndCut(),
            right ?? new SquareEndCut(),
            contour);

    /// <summary>SQ list: profile 40x40x4 — P1×2, P2×2, P3×4, P4×2, P5×4, P6×1, P7×4 = 19.</summary>
    public static List<PartRequest> SqRequests()
    {
        ProfileData profile = Verified(SectionShape.RectangularTube, 40, 40, 4);
        var rows = new (string Id, string Name, int Qty, EndCut Left, EndCut Right)[]
        {
            ("SQ/P1", "P1-40x40x4 x 2", 2, new SquareEndCut(), new SquareEndCut()),          // saws 90/90
            ("SQ/P2", "P2-40x40x4 x 2", 2, new SimpleEndCut(45), new SimpleEndCut(45)),      // saws 45/45
            ("SQ/P3", "P3-40x40x4 x 4", 4, new SquareEndCut(), new SimpleEndCut(45)),        // saws 90/45
            ("SQ/P4", "P4-40x40x4 x 2", 2, new SimpleEndCut(45), new SimpleEndCut(45)),      // saws 45/45
            ("SQ/P5", "P5-40x40x4 x 4", 4, new SquareEndCut(), new SquareEndCut()),          // saws 90/90
            ("SQ/P6", "P6-40x40x4 x 1", 1, new SquareEndCut(), new SquareEndCut()),          // saws 90/90
            ("SQ/P7", "P7-40x40x4 x 4", 4, new SquareEndCut(), new SimpleEndCut(45)),        // saws 90/45
        };

        return rows
            .Select(r => new PartRequest(Def(r.Id, r.Name, profile, r.Left, r.Right, SqContour), r.Qty))
            .ToList();
    }

    /// <summary>
    /// RECT list: profile 60x40x3.2 (as-measured axes) — P1×2, P2×2, P3×2, P4×2, P5×2, P6×2 = 12.
    /// P6's right end is the Phase-0.1 COMPLEX_CUT: two planar regions
    /// 265.85 mm² @ 54.138° and 179.53 mm² @ 35.862° (normal-vs-axis); the CSV
    /// annotation "54.14 + 35.86" is never parsed as a single scalar angle.
    /// </summary>
    public static List<PartRequest> RectRequests()
    {
        ProfileData profile = Verified(SectionShape.RectangularTube, 60, 40, 3.2m);
        var complexP6Right = new ComplexEndCut(new[]
        {
            new CutFaceRegion(54.138, 265.85),
            new CutFaceRegion(35.862, 179.53),
        });
        var rows = new (string Id, string Name, int Qty, EndCut Left, EndCut Right)[]
        {
            ("RECT/P1", "P1-40x60x3.2 x 2", 2, new SquareEndCut(), new SquareEndCut()),                     // saws 90/90
            ("RECT/P2", "P2-40x60x3.2 x 2", 2, new SimpleEndCut(62.93), new SimpleEndCut(27.07)),           // saws 27.07/62.93
            ("RECT/P3", "P3-40x60x3.2 x 2", 2, new SquareEndCut(), new SimpleEndCut(27.07)),                // saws 90/62.93
            ("RECT/P4", "P4-40x60x3.2 x 2", 2, new SquareEndCut(), new SimpleEndCut(62.93)),                // saws 90/27.07
            ("RECT/P5", "P5-40x60x3.2 x 2", 2, new SimpleEndCut(35.86), new SimpleEndCut(35.86)),           // saws 54.14/54.14
            ("RECT/P6", "P6-40x60x3.2 x 2", 2, new SimpleEndCut(35.86), complexP6Right),                    // left saw 54.14; right "54.14 + 35.86"
        };

        return rows
            .Select(r => new PartRequest(Def(r.Id, r.Name, profile, r.Left, r.Right, RectContour), r.Qty))
            .ToList();
    }
}
