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
    public static readonly ContourIdentity SqContour = SyntheticContour(1);
    public static readonly ContourIdentity RectContour = SyntheticContour(2);
    public static readonly ContourIdentity SigmaContour = SyntheticContour(3);
    public static readonly ContourIdentity FiftyContour = SyntheticContour(4);
    public static readonly ContourIdentity ContourA = SyntheticContour(5);
    public static readonly ContourIdentity ContourB = SyntheticContour(6);
    public static readonly ContourIdentity ContourT = SyntheticContour(7);
    public static readonly ContourIdentity ContourTSettings = SyntheticContour(8);
    public static readonly ContourIdentity ContourC = SyntheticContour(9);
    public static readonly ContourIdentity ContourRect = SyntheticContour(10);
    public static readonly ContourIdentity ContourShared = SyntheticContour(11);
    public static readonly ContourIdentity ContourPipe269 = SyntheticContour(12);
    public static readonly ContourIdentity ContourX = SyntheticContour(13);

    // ---- PHASE 3c: OPEN profile fixtures -------------------------------------------------------
    // Synthetic outlines, the same literal geometry the Phase 1 identity tests use. Issued through
    // the production factory, so the fixtures cannot drift from what the domain accepts.
    // The real customer parts are measured through the CAD path; these are for the pure-domain rules.

    /// <summary>C 80x8 channel outline in mm: 80 tall, 35 flange, 8 thick, CCW from the web corner.</summary>
    public static readonly OpenContourIdentity C80x8OpenContour = OpenContour(C80x8Loop);

    /// <summary>L 110x110x9 equal-leg angle outline in mm, 9 thick, CCW from the corner.</summary>
    public static readonly OpenContourIdentity L110x110x9OpenContour = OpenContour(L110x110x9Loop);

    /// <summary>The C 80x8 outline as a point list.</summary>
    public static System.Collections.Immutable.ImmutableArray<(double X, double Y)> C80x8Loop =>
        Loop(0, 0, 35, 0, 35, 8, 8, 8, 8, 72, 35, 72, 35, 80, 0, 80);

    /// <summary>The L 110x110x9 outline as a point list.</summary>
    public static System.Collections.Immutable.ImmutableArray<(double X, double Y)> L110x110x9Loop =>
        Loop(0, 0, 110, 0, 110, 9, 9, 9, 9, 110, 0, 110);

    /// <summary>Issues an open identity from an outline, failing the TEST (not the caller) on refusal.</summary>
    public static OpenContourIdentity OpenContour(
        System.Collections.Immutable.ImmutableArray<(double X, double Y)> loop)
    {
        if (!OpenContourIdentity.TryCreate(
                System.Collections.Immutable.ImmutableArray.Create(loop),
                out OpenContourIdentity? identity, out string? refusal))
        {
            throw new InvalidOperationException("test fixture outline refused: " + refusal);
        }

        return identity;
    }

    /// <summary>Verified OPEN profile data for a channel or angle of the given measured dimensions.</summary>
    public static ProfileData VerifiedOpen(
        SectionShape shape, decimal heightMm, decimal widthMm, decimal? webMm,
        decimal flangeMm, decimal taperDeg, decimal clearSpanMm) =>
        new(new MeasuredProfile(shape, new OpenProfileDimensions(
                heightMm, widthMm, webMm, flangeMm, taperDeg, clearSpanMm)),
            correction: null,
            ProfileValidationStatus.Verified);

    private static System.Collections.Immutable.ImmutableArray<(double X, double Y)> Loop(params double[] xy)
    {
        var builder = System.Collections.Immutable.ImmutableArray.CreateBuilder<(double X, double Y)>(xy.Length / 2);
        for (int i = 0; i < xy.Length; i += 2) builder.Add((xy[i], xy[i + 1]));
        return builder.MoveToImmutable();
    }

    /// <summary>
    /// TEST-ONLY synthetic section contour. The integer discriminator shifts the whole
    /// support-width profile by exactly that many millimetres, so two different
    /// discriminators can never coincide within the 0.1 mm contour tolerance, while the same
    /// discriminator is always byte-identical. This is synthetic geometry for tests, not a
    /// production identity rule: real identities are issued only by the CAD adapter from
    /// measured sections (internal constructor, no public string factory).
    /// </summary>
    public static ContourIdentity SyntheticContour(int discriminator)
    {
        double offset = discriminator;
        var outer = new double[360];
        var inner = new double[360];
        for (int i = 0; i < 360; i++)
        {
            double lobe = Math.Abs(Math.Cos(i * Math.PI / 180));
            outer[i] = 40 + 12 * lobe + offset;
            inner[i] = 32 + 8 * lobe + offset;
        }

        return new ContourIdentity(outer, inner);
    }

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
        ContourProof? contour = null,
        double? lengthMm = null,
        EndProfile? leftProfile = null,
        EndProfile? rightProfile = null) =>
        new(new PartDefinitionId(id),
            name,
            sourceFileName: name + ".step",
            profile,
            left ?? new SquareEndCut(),
            right ?? new SquareEndCut(),
            contour,
            lengthMm,
            leftProfile,
            rightProfile);

    /// <summary>
    /// A length job whose definitions carry explicit end profiles (one instance per definition).
    /// Placement arithmetic stays independent of CAD measurement, so a profile-aware plan can be
    /// asserted to the micrometre. Stock left is X = 0.
    /// </summary>
    public static Job ProfiledJob(
        double stockLengthMm,
        double interPartGapMm,
        params (string Id, double Length, EndProfile Left, EndProfile Right)[] parts) =>
        ProfiledJob(stockLengthMm, interPartGapMm, startGapMm: 0, parts);

    /// <inheritdoc cref="ProfiledJob(double, double, (string, double, EndProfile, EndProfile)[])"/>
    public static Job ProfiledJob(
        double stockLengthMm,
        double interPartGapMm,
        double startGapMm,
        params (string Id, double Length, EndProfile Left, EndProfile Right)[] parts)
    {
        ProfileData profile = Verified(SectionShape.RectangularTube, 40, 40, 4);
        return Job.Create(
            new JobId("PROF"),
            new CrossSectionIdentity(
                SectionShape.RectangularTube, new TubeProfileDimensions(40, 40, 4), SqContour),
            new JobSettings(
                stockLengthMm: stockLengthMm,
                startGapMm: startGapMm,
                interPartGapMm: interPartGapMm,
                rightClampDeadzoneMm: 0),
            parts.Select(p => new PartRequest(
                Def(p.Id, p.Id, profile, contour: SqContour, lengthMm: p.Length,
                    leftProfile: p.Left, rightProfile: p.Right),
                1)));
    }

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

    /// <summary>
    /// A job built from explicit lengths, so placement arithmetic is exact and independent
    /// of any CAD measurement. All definitions share one synthetic verified contour.
    /// </summary>
    public static Job LengthJob(
        double stockLengthMm,
        double interPartGapMm,
        params (string Id, double? Length, int Qty)[] parts) =>
        BuildLengthJob(stockLengthMm, interPartGapMm, allowCommonCuts: false, parts);

    /// <summary>Same as <see cref="LengthJob"/> with the common-cut flag set.</summary>
    public static Job LengthJobAllowCommonCuts(
        double stockLengthMm,
        double interPartGapMm,
        params (string Id, double? Length, int Qty)[] parts) =>
        BuildLengthJob(stockLengthMm, interPartGapMm, allowCommonCuts: true, parts);

    /// <summary>Same as <see cref="LengthJob"/> with an explicit cut kerf.</summary>
    public static Job LengthJobWithKerf(
        double stockLengthMm,
        double interPartGapMm,
        double kerfMm,
        bool allowCommonCuts,
        params (string Id, double? Length, int Qty)[] parts) =>
        BuildLengthJob(stockLengthMm, interPartGapMm, allowCommonCuts, parts, kerfMm);

    /// <summary>A length job whose usable window is the real stock frame [startGap, L − clamp].</summary>
    public static Job LengthJobInWindow(
        double stockLengthMm,
        double startGapMm,
        double interPartGapMm,
        double rightClampDeadzoneMm,
        params (string Id, double? Length, int Qty)[] parts)
    {
        ProfileData profile = Verified(SectionShape.RectangularTube, 40, 40, 4);
        return Job.Create(
            new JobId("LEN"),
            new CrossSectionIdentity(
                SectionShape.RectangularTube, new TubeProfileDimensions(40, 40, 4), SqContour),
            new JobSettings(stockLengthMm, startGapMm, interPartGapMm, rightClampDeadzoneMm),
            parts.Select(p => new PartRequest(
                Def(p.Id, p.Id, profile, contour: SqContour, lengthMm: p.Length), p.Qty)));
    }

    private static Job BuildLengthJob(
        double stockLengthMm,
        double interPartGapMm,
        bool allowCommonCuts,
        (string Id, double? Length, int Qty)[] parts,
        double kerfMm = 0)
    {
        ProfileData profile = Verified(SectionShape.RectangularTube, 40, 40, 4);
        return Job.Create(
            new JobId("LEN"),
            new CrossSectionIdentity(
                SectionShape.RectangularTube, new TubeProfileDimensions(40, 40, 4), SqContour),
            new JobSettings(
                stockLengthMm: stockLengthMm,
                startGapMm: 0,
                interPartGapMm: interPartGapMm,
                rightClampDeadzoneMm: 0,
                allowCommonCuts: allowCommonCuts,
                kerfMm: kerfMm),
            parts.Select(p => new PartRequest(
                Def(p.Id, p.Id, profile, contour: SqContour, lengthMm: p.Length),
                p.Qty)));
    }
}
