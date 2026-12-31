using Argent.Domain;

namespace Argent.Domain.Tests;

public class MiterCommonCutTests
{
    private const int Samples = 360;

    /// <summary>
    /// Builds a 360-sample planar miter end profile on a 40x40 square tube (half-width 20 mm)
    /// cut at <paramref name="angleDeg"/> normal-vs-axis, sloped along <paramref name="slopeSign"/> * cos(theta).
    /// Left end has L(theta) >= 0 (inward from tMin); Right end has R(theta) <= 0 (inward from tMax).
    /// </summary>
    private static EndProfile MiterProfile(bool isLeft, double angleDeg, double slopeSign = 1.0, double halfWidthMm = 20.0)
    {
        double tan = Math.Tan(angleDeg * Math.PI / 180.0);
        double amplitude = halfWidthMm * tan; // 20 mm for 45 deg on a 40 mm tube (total flare 40 mm)
        var samples = new double[Samples];
        for (int i = 0; i < Samples; i++)
        {
            double th = 2.0 * Math.PI * i / Samples;
            double slope = slopeSign * amplitude * Math.Cos(th);
            // Shift so left is in [0, 2*amplitude] and right is in [-2*amplitude, 0].
            samples[i] = isLeft ? amplitude + slope : -amplitude + slope;
        }

        return EndProfile.FromSamples(samples);
    }

    private static ImportedPartDefinition MiterTube(
        string id,
        double lengthMm,
        EndCut leftEnd,
        EndCut rightEnd,
        EndProfile leftProfile,
        EndProfile rightProfile) =>
        new(
            new PartDefinitionId(id),
            id,
            id + ".step",
            TestSupport.Verified(SectionShape.RectangularTube, 40m, 40m, 4m),
            leftEnd,
            rightEnd,
            new ContourProof.Closed(TestSupport.SqContour),
            lengthMm,
            leftProfile,
            rightProfile);

    private static Job CreateTubeJob(
        IEnumerable<PartRequest> requests,
        double stockLengthMm = 6000,
        double startGapMm = 0,
        double interPartGapMm = 3,
        double kerfMm = 2,
        bool allowCommonCuts = true)
    {
        var identity = new CrossSectionIdentity(
            SectionShape.RectangularTube,
            new TubeProfileDimensions(40m, 40m, 4m),
            new ContourProof.Closed(TestSupport.SqContour));
        var settings = new JobSettings(
            stockLengthMm,
            startGapMm,
            interPartGapMm,
            rightClampDeadzoneMm: 0,
            allowCommonCuts: allowCommonCuts,
            kerfMm: kerfMm);
        return Job.Create(new JobId("MITER-JOB"), identity, settings, requests);
    }

    [Fact]
    public void SimpleEndCut_supports_optional_azimuth_while_preserving_single_arg_compatibility()
    {
        var legacy = new SimpleEndCut(45.0);
        Assert.Equal(45.0, legacy.NormalAngleDeg);
        Assert.Null(legacy.AzimuthDeg);
        Assert.Equal(new SimpleEndCut(45.0), legacy);

        var oriented = new SimpleEndCut(45.0, azimuthDeg: 90.0);
        Assert.Equal(45.0, oriented.NormalAngleDeg);
        Assert.Equal(90.0, oriented.AzimuthDeg);
        Assert.NotEqual(legacy, oriented);

        Assert.Throws<ArgumentException>(() => new SimpleEndCut(45.0, azimuthDeg: double.NaN));
        Assert.Throws<ArgumentException>(() => new SimpleEndCut(45.0, azimuthDeg: double.PositiveInfinity));
    }

    [Fact]
    public void ReverseAxial_is_an_involution_and_maps_right_end_to_left_end_under_180_Z_flip()
    {
        Assert.Same(EndProfile.Constant, EndProfileMath.ReverseAxial(EndProfile.Constant));

        // Right end R(theta) = -20 - 20 cos(theta) in [-40, 0].
        EndProfile right = MiterProfile(isLeft: false, angleDeg: 45.0, slopeSign: -1.0);
        // Under 180 deg Z flip: newLeft(theta) = -R(180 - theta) = +20 - 20 cos(theta) in [0, +40].
        EndProfile reversed = EndProfileMath.ReverseAxial(right);

        Assert.Equal(0.0, reversed.At(0), 6);
        Assert.Equal(20.0, reversed.At(90), 6);
        Assert.Equal(40.0, reversed.At(180), 6);
        Assert.Equal(20.0, reversed.At(270), 6);

        // Involution: reversing twice recovers the original profile.
        EndProfile roundTrip = EndProfileMath.ReverseAxial(reversed);
        for (int i = 0; i < Samples; i++)
            Assert.Equal(right.At(i), roundTrip.At(i), 9);
    }

    [Fact]
    public void Two_parallel_45_degree_miter_parts_merge_into_one_shared_cut_and_recover_overlap()
    {
        // Parallelogram parts /___/: Right R(theta) = -20 + 20 cos(theta), Left L(theta) = 20 + 20 cos(theta).
        // Difference d(theta) = R(theta) - L(theta) = -40 mm everywhere (perfectly parallel).
        EndProfile left = MiterProfile(isLeft: true, angleDeg: 45.0, slopeSign: +1.0);
        EndProfile right = MiterProfile(isLeft: false, angleDeg: 45.0, slopeSign: +1.0);

        ImportedPartDefinition def = MiterTube(
            "PARA",
            lengthMm: 500.0,
            new SimpleEndCut(45.0),
            new SimpleEndCut(45.0),
            left,
            right);

        Job job = CreateTubeJob(new[] { new PartRequest(def, 2) }, kerfMm: 2.0, interPartGapMm: 3.0);
        NestOutcome outcome = Nester.Nest(job, new NestingOptions { Strategy = NestStrategy.FirstFitDecreasing });

        Assert.True(outcome.IsSuccess);
        StockResult stock = Assert.Single(outcome.Result!.Stocks);
        Assert.Equal(2, stock.Placements.Length);

        Placement p0 = stock.Placements[0];
        Placement p1 = stock.Placements[1];
        Assert.False(p0.IsReversed);
        Assert.False(p1.IsReversed);
        Assert.NotNull(p1.CommonCut);
        Assert.Equal(p0.InstanceId, p1.CommonCut!.PartnerId);

        // Start of part 2 recovers the 40 mm miter overlap minus axial kerf (2 / cos(45 deg) = 2.828427 mm).
        double expectedAxialKerf = 2.0 / Math.Cos(45.0 * Math.PI / 180.0);
        double expectedStartB = 500.0 - 40.0 + expectedAxialKerf;
        Assert.True(p1.StartXMm < p0.StartXMm + 500.0, "Miter common cut should recover miter overlap (start_B < end_A)");
        Assert.Equal(expectedStartB, p1.StartXMm, 6);

        // Independent validator certifies the plan with zero violations.
        Assert.Empty(NestPlanValidator.Validate(job, outcome.Result));
    }

    [Fact]
    public void Two_opposite_slope_45_degree_miter_parts_automatically_flip_part_B_to_mate_flush()
    {
        // Trapezoid parts /___\: Left L(theta) = 20 + 20 cos(theta), Right R(theta) = -20 - 20 cos(theta).
        // Unflipped facing ends form a V (flatness = 80 mm) and cannot mate; flipping part B 180 deg
        // turns it into \___/, making the facing miters parallel (d = -40 mm, flatness = 0 mm).
        EndProfile left = MiterProfile(isLeft: true, angleDeg: 45.0, slopeSign: +1.0);
        EndProfile right = MiterProfile(isLeft: false, angleDeg: 45.0, slopeSign: -1.0);

        ImportedPartDefinition def = MiterTube(
            "TRAP",
            lengthMm: 500.0,
            new SimpleEndCut(45.0),
            new SimpleEndCut(45.0),
            left,
            right);

        Job job = CreateTubeJob(new[] { new PartRequest(def, 3) }, kerfMm: 2.0, interPartGapMm: 3.0);
        NestOutcome outcome = Nester.Nest(job, new NestingOptions { Strategy = NestStrategy.FirstFitDecreasing });

        Assert.True(outcome.IsSuccess);
        StockResult stock = Assert.Single(outcome.Result!.Stocks);
        Assert.Equal(3, stock.Placements.Length);

        Placement p0 = stock.Placements[0];
        Placement p1 = stock.Placements[1];
        Placement p2 = stock.Placements[2];

        // Alternating orientations: unflipped, flipped, unflipped — both boundaries share a miter cut!
        Assert.False(p0.IsReversed);
        Assert.True(p1.IsReversed);
        Assert.False(p2.IsReversed);

        Assert.NotNull(p1.CommonCut);
        Assert.Equal(p0.InstanceId, p1.CommonCut!.PartnerId);
        Assert.NotNull(p2.CommonCut);
        Assert.Equal(p1.InstanceId, p2.CommonCut!.PartnerId);

        double expectedAxialKerf = 2.0 / Math.Cos(45.0 * Math.PI / 180.0);
        double expectedStart1 = 500.0 - 40.0 + expectedAxialKerf;
        double expectedStart2 = expectedStart1 + 500.0 - 40.0 + expectedAxialKerf;
        Assert.Equal(expectedStart1, p1.StartXMm, 6);
        Assert.Equal(expectedStart2, p2.StartXMm, 6);

        // Reversed transform is proper 180 deg Z-rotation with Tx = start + length.
        Assert.Equal(-1.0, p1.Transform.M11, 9);
        Assert.Equal(-1.0, p1.Transform.M22, 9);
        Assert.Equal(1.0, p1.Transform.M33, 9);
        Assert.Equal(p1.StartXMm + 500.0, p1.Transform.TxMm, 6);

        Assert.Empty(NestPlanValidator.Validate(job, outcome.Result));
    }

    [Fact]
    public void Non_matching_miter_angles_or_non_parallel_profiles_do_not_merge()
    {
        EndProfile right45 = MiterProfile(isLeft: false, angleDeg: 45.0, slopeSign: +1.0);
        EndProfile left30 = MiterProfile(isLeft: true, angleDeg: 30.0, slopeSign: +1.0);
        EndProfile left45Opposite = MiterProfile(isLeft: true, angleDeg: 45.0, slopeSign: -1.0);

        // Different angles (45 vs 30) must fail closed.
        MiterMatingResult diffAngle = EndProfileMath.TryCheckMiterMating(
            new SimpleEndCut(45.0), right45, new SimpleEndCut(30.0), left30, kerfMm: 2.0);
        Assert.False(diffAngle.CanMate);

        // Same angle (45 vs 45) but opposite slope (non-parallel) must fail closed.
        MiterMatingResult nonParallel = EndProfileMath.TryCheckMiterMating(
            new SimpleEndCut(45.0), right45, new SimpleEndCut(45.0), left45Opposite, kerfMm: 2.0);
        Assert.False(nonParallel.CanMate);
        Assert.True(nonParallel.FlatnessErrorMm > 0.5);

        // End-to-end in Nester: 45 deg and 30 deg parts never share a cut. They keep TWO separate cuts at
        // the exact gap + kerf clearance on top of the real end-profile advance, so the angled ends
        // interlock (tuck) instead of being clamped to a square-face 505 mm station.
        // (Previously asserted 505 mm: non-shared boundaries clamped a negative reqAdv to 0.)
        ImportedPartDefinition a = MiterTube("A", 500, new SquareEndCut(), new SimpleEndCut(45.0), EndProfile.Constant, right45);
        ImportedPartDefinition b = MiterTube("B", 400, new SimpleEndCut(30.0), new SquareEndCut(), left30, EndProfile.Constant);
        Job job = CreateTubeJob(new[] { new PartRequest(a, 1), new PartRequest(b, 1) }, kerfMm: 2.0, interPartGapMm: 3.0);

        NestOutcome outcome = Nester.Nest(job, new NestingOptions { Strategy = NestStrategy.FirstFitDecreasing });
        Assert.True(outcome.IsSuccess);
        StockResult stock = Assert.Single(outcome.Result!.Stocks);
        Placement[] ordered = stock.Placements.OrderBy(p => p.StartXMm).ToArray();
        Assert.Null(ordered[1].CommonCut);
        ImportedPartDefinition first = ordered[0].InstanceId.Value.StartsWith("A", StringComparison.Ordinal) ? a : b;
        ImportedPartDefinition second = ReferenceEquals(first, a) ? b : a;
        (_, _, _, EndProfile prevRight) = EndProfileMath.TransformEnds(
            first.LeftEnd, first.RightEnd, first.LeftProfile, first.RightProfile, ordered[0].IsReversed, ordered[0].RollDegrees);
        (_, _, EndProfile currLeft, _) = EndProfileMath.TransformEnds(
            second.LeftEnd, second.RightEnd, second.LeftProfile, second.RightProfile, ordered[1].IsReversed, ordered[1].RollDegrees);
        double reqAdv = EndProfileMath.RequiredProfileAdvance(prevRight, currLeft);
        Assert.True(reqAdv < 0);
        Assert.Equal(ordered[0].StartXMm + first.LengthMm!.Value + reqAdv + 5.0, ordered[1].StartXMm, 6);
        Assert.True(ordered[1].StartXMm < 505.0);
        Assert.Empty(NestPlanValidator.Validate(job, outcome.Result));
    }

    [Fact]
    public void Chiral_angle_profile_never_flips_to_mate_opposite_slope_miters()
    {
        EndProfile left = MiterProfile(isLeft: true, angleDeg: 45.0, slopeSign: +1.0);
        EndProfile right = MiterProfile(isLeft: false, angleDeg: 45.0, slopeSign: -1.0);

        var openDims = new OpenProfileDimensions(110m, 110m, null, 9m, 0m, 101m);
        var identity = new CrossSectionIdentity(
            SectionShape.Angle,
            openDims,
            new ContourProof.Open(TestSupport.L110x110x9OpenContour));

        var anglePart = new ImportedPartDefinition(
            new PartDefinitionId("L1"),
            "L1",
            "L1.step",
            TestSupport.VerifiedOpen(SectionShape.Angle, 110m, 110m, null, 9m, 0m, 101m),
            new SimpleEndCut(45.0),
            new SimpleEndCut(45.0),
            new ContourProof.Open(TestSupport.L110x110x9OpenContour),
            lengthMm: 500.0,
            leftProfile: left,
            rightProfile: right);

        var settings = new JobSettings(6000, 0, 3, 0, allowCommonCuts: true, kerfMm: 2);
        Job job = Job.Create(new JobId("ANGLE-JOB"), identity, settings, new[] { new PartRequest(anglePart, 2) });

        NestOutcome outcome = Nester.Nest(job, new NestingOptions { Strategy = NestStrategy.FirstFitDecreasing });
        Assert.True(outcome.IsSuccess);
        StockResult stock = Assert.Single(outcome.Result!.Stocks);
        Assert.All(stock.Placements, p => Assert.False(p.IsReversed));
        Assert.Null(stock.Placements[1].CommonCut);
        Assert.Equal(505.0, stock.Placements[1].StartXMm, 6);
        Assert.Empty(NestPlanValidator.Validate(job, outcome.Result));
    }

    [Fact]
    public void StockFrameBuilder_reversed_produces_proper_orthonormal_frame_swapping_station_min_and_max()
    {
        var axis = (X: 0.0, Y: 1.0, Z: 0.0);
        var u = (X: 0.0, Y: 0.0, Z: 1.0);
        var v = (X: 1.0, Y: 0.0, Z: 0.0);
        double stationMin = 100.0;
        double stationMax = 600.0; // length 500
        double startMm = 250.0;

        RigidTransform3D frame = StockFrameBuilder.Build(
            axis, u, v, thinDirectionAngleDeg: 0.0, stationMin, startMm,
            reversed: true, stationMaxMm: stationMax);

        // Verify orthonormal rows and det = +1.
        double[] r =
        {
            frame.M11, frame.M12, frame.M13,
            frame.M21, frame.M22, frame.M23,
            frame.M31, frame.M32, frame.M33,
        };
        for (int i = 0; i < 3; i++)
        {
            for (int j = 0; j < 3; j++)
            {
                double dot = r[i * 3] * r[j * 3] + r[i * 3 + 1] * r[j * 3 + 1] + r[i * 3 + 2] * r[j * 3 + 2];
                Assert.Equal(i == j ? 1.0 : 0.0, dot, 9);
            }
        }

        double det = r[0] * (r[4] * r[8] - r[5] * r[7])
                     - r[1] * (r[3] * r[8] - r[5] * r[6])
                     + r[2] * (r[3] * r[7] - r[4] * r[6]);
        Assert.Equal(1.0, det, 9);

        // stationMax maps to startMm; stationMin maps to startMm + length.
        var atMax = frame.ApplyTo(0, stationMax, 0);
        var atMin = frame.ApplyTo(0, stationMin, 0);
        Assert.Equal(startMm, atMax.X, 9);
        Assert.Equal(startMm + (stationMax - stationMin), atMin.X, 9);

        // Thin direction (+Z in world because u=(0,0,1), angle=0) stays mapped to +Z in stock.
        var atThin = frame.ApplyTo(0, stationMax, 10);
        Assert.Equal(10.0, atThin.Z, 9);
    }
}
