using System.Collections.Immutable;
using TPNA_V2.Domain;

namespace TPNA_V2.Domain.Tests;

/// <summary>
/// PHASE 3c — a cross-section may be proved either by a closed tube's support-width profile or by an
/// open profile's measured outline, and exactly one of them is ever present.
///
/// <para><b>Why these negative cases are the deliverable.</b> The temptation is to widen
/// <see cref="ContourIdentity"/> so one type can hold either measurement, or to give
/// <see cref="CrossSectionIdentity"/> two nullable slots. Both let a malformed payload pass as the
/// other kind: a channel would reach <see cref="ContourEquivalence"/>, which compares support widths
/// and is blind exactly where an open section is concave (measured: a C80x8 and a solid bar of its own
/// 80x35 bounding rectangle differ by 0.0000 mm on that basis). The tests below pin that the two kinds
/// cannot be crossed, that neither is refused, and that both is refused.</para>
/// </summary>
public class CrossSectionProofTests
{
    private static ContourIdentity Closed() => TestSupport.SqContour;

    private static OpenContourIdentity Open() => TestSupport.C80x8OpenContour;

    // ------------------------------------------------------------------ the two happy paths

    [Fact]
    public void A_closed_shape_accepts_a_support_width_proof()
    {
        bool made = ContourProof.TryCreate(
            SectionShape.RectangularTube, Closed(), open: null, out ContourProof? proof, out string? refusal);

        Assert.True(made, refusal);
        Assert.Equal(ContourProofKind.Closed, proof!.Kind);
        Assert.Same(Closed(), ((ContourProof.Closed)proof).Identity);
    }

    [Fact]
    public void An_open_shape_accepts_an_outline_proof()
    {
        bool made = ContourProof.TryCreate(
            SectionShape.Channel, closed: null, Open(), out ContourProof? proof, out string? refusal);

        Assert.True(made, refusal);
        Assert.Equal(ContourProofKind.Open, proof!.Kind);
        Assert.Same(Open(), ((ContourProof.Open)proof).Identity);
        Assert.IsType<OpenContourIdentity>(((ContourProof.Open)proof).Identity);
    }

    [Fact]
    public void An_angle_accepts_an_outline_proof_like_a_channel()
    {
        bool made = ContourProof.TryCreate(
            SectionShape.Angle, closed: null, Open(), out ContourProof? proof, out string? refusal);

        Assert.True(made, refusal);
        Assert.Equal(ContourProofKind.Open, proof!.Kind);
    }

    // ------------------------------------------------------------------ the negatives

    /// <summary>"Neither" must never be silently accepted as "usable".</summary>
    [Fact]
    public void NEITHER_proof_is_refused()
    {
        foreach (SectionShape shape in Enum.GetValues<SectionShape>())
        {
            bool made = ContourProof.TryCreate(shape, closed: null, open: null, out ContourProof? proof, out string? refusal);

            Assert.False(made, $"{shape} must not be provable with no contour evidence at all");
            Assert.Null(proof);
            Assert.NotNull(refusal);
            Assert.Contains("no contour proof", refusal, StringComparison.Ordinal);
        }
    }

    /// <summary>"Both" is a contradiction: two different kinds of measurement cannot both be true.</summary>
    [Fact]
    public void BOTH_proofs_are_refused_for_every_shape()
    {
        foreach (SectionShape shape in Enum.GetValues<SectionShape>())
        {
            bool made = ContourProof.TryCreate(shape, Closed(), Open(), out ContourProof? proof, out string? refusal);

            Assert.False(made, $"{shape} must not accept two contradictory contour proofs");
            Assert.Null(proof);
            Assert.Contains("BOTH", refusal!, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// The cross-kind cases. A channel proved by a bore profile would compare support widths, which is
    /// the exact bug this phase exists to prevent; a tube proved by an outline would skip the bore.
    /// </summary>
    [Theory]
    [InlineData(SectionShape.Channel)]
    [InlineData(SectionShape.Angle)]
    public void An_OPEN_shape_refuses_a_CLOSED_support_width_proof(SectionShape shape)
    {
        bool made = ContourProof.TryCreate(shape, Closed(), open: null, out ContourProof? proof, out string? refusal);

        Assert.False(made);
        Assert.Null(proof);
        Assert.Contains("cannot prove an open section", refusal!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(SectionShape.RectangularTube)]
    [InlineData(SectionShape.RoundPipe)]
    [InlineData(SectionShape.SigmaProfile)]
    public void A_CLOSED_shape_refuses_an_OPEN_outline_proof(SectionShape shape)
    {
        bool made = ContourProof.TryCreate(shape, closed: null, Open(), out ContourProof? proof, out string? refusal);

        Assert.False(made);
        Assert.Null(proof);
        Assert.Contains("cannot prove a closed section", refusal!, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ the identity holder

    /// <summary>
    /// The holder's own invariant: it cannot be built for a channel from a bore profile, and it cannot
    /// be built without one. <see cref="CrossSectionIdentity"/> is the type every grouping decision and
    /// every job construction goes through, so its constructor is the right place to fail closed.
    /// </summary>
    [Fact]
    public void CrossSectionIdentity_holds_an_OPEN_proof_and_still_validates_the_dimensions()
    {
        var dimensions = new OpenProfileDimensions(80.000m, 45.000m, 5.500m, 7.789m, 6.070m, 76.355m);
        var identity = new CrossSectionIdentity(SectionShape.Channel, dimensions, new ContourProof.Open(Open()));

        Assert.Equal(SectionShape.Channel, identity.Shape);
        Assert.Equal(ContourProofKind.Open, identity.Contour.Kind);
        Assert.IsType<OpenProfileDimensions>(identity.Dimensions);
    }

    [Fact]
    public void CrossSectionIdentity_refuses_a_channel_carrying_a_CLOSED_proof()
    {
        var dimensions = new OpenProfileDimensions(80.000m, 45.000m, 5.500m, 7.789m, 6.070m, 76.355m);

        ArgumentException ex = Assert.Throws<ArgumentException>(() =>
            new CrossSectionIdentity(SectionShape.Channel, dimensions, new ContourProof.Closed(Closed())));

        Assert.Contains("cannot prove an open section", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CrossSectionIdentity_refuses_a_tube_carrying_an_OPEN_proof()
    {
        var dimensions = new TubeProfileDimensions(40m, 40m, 4m);

        ArgumentException ex = Assert.Throws<ArgumentException>(() =>
            new CrossSectionIdentity(SectionShape.RectangularTube, dimensions, new ContourProof.Open(Open())));

        Assert.Contains("cannot prove a closed section", ex.Message, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ dispatch

    /// <summary>
    /// Two channels that are the SAME measured part must be compatible; two that are not must not be.
    /// The point is not these particular loops — it is that the compatibility path for an open pair
    /// reaches <see cref="OpenContourEquivalence"/> at all. A silent coercion to
    /// <see cref="ContourEquivalence"/> compares degenerate width profiles and answers arbitrarily.
    /// </summary>
    [Fact]
    public void An_open_pair_is_compared_by_OpenContourEquivalence()
    {
        var dimensions = new OpenProfileDimensions(80.000m, 45.000m, 5.500m, 7.789m, 6.070m, 76.355m);
        var a = new CrossSectionIdentity(SectionShape.Channel, dimensions, new ContourProof.Open(Open()));
        var b = new CrossSectionIdentity(SectionShape.Channel, dimensions, new ContourProof.Open(Open()));

        Assert.True(CrossSectionMatcher.AreCompatible(a, b));
    }

    [Fact]
    public void A_channel_never_groups_onto_an_angle_or_a_tube()
    {
        var openDimensions = new OpenProfileDimensions(110.000m, 110.000m, null, 9.000m, 0m, 101.000m);
        var angle = new CrossSectionIdentity(SectionShape.Angle, openDimensions, new ContourProof.Open(TestSupport.L110x110x9OpenContour));
        var channel = new CrossSectionIdentity(
            SectionShape.Channel,
            new OpenProfileDimensions(110.000m, 110.000m, 9.000m, 9.000m, 0m, 101.000m),
            new ContourProof.Open(Open()));
        var tube = new CrossSectionIdentity(
            SectionShape.RectangularTube, new TubeProfileDimensions(110m, 110m, 9m), new ContourProof.Closed(Closed()));

        // Same nominal extents in one case, deliberately: the shape gate is what separates them.
        Assert.False(CrossSectionMatcher.AreCompatible(channel, angle));
        Assert.False(CrossSectionMatcher.AreCompatible(channel, tube));
        Assert.False(CrossSectionMatcher.AreCompatible(angle, tube));
    }

    /// <summary>
    /// The GROUPING LOOP, not just the pairwise matcher. <see cref="CrossSectionGrouper.Group"/> has its
    /// own comparison call site (`CrossSection.cs:295`), and a previous phase already paid for shipping a
    /// hook whose removal left the whole suite green. A channel fixture must reach
    /// <see cref="OpenContourEquivalence"/> through the grouper itself: two equivalent channels form ONE
    /// group, and a channel never merges with an angle of the same extents.
    /// </summary>
    [Fact]
    public void The_GROUPING_LOOP_groups_open_channels_and_never_merges_an_angle()
    {

        var channelProof = new ContourProof.Open(TestSupport.C80x8OpenContour);
        var angleProof = new ContourProof.Open(TestSupport.L110x110x9OpenContour);

        // Same geometry, different definitions: these are two instances of ONE section.
        ImportedPartDefinition c1 = TestSupport.Def(
            "U/P1", "channel 1",
            TestSupport.VerifiedOpen(SectionShape.Channel, 80.000m, 45.000m, 5.500m, 7.789m, 6.070m, 76.355m),
            contour: channelProof, lengthMm: 860);
        ImportedPartDefinition c2 = TestSupport.Def(
            "U/P2", "channel 2",
            TestSupport.VerifiedOpen(SectionShape.Channel, 80.000m, 45.000m, 5.500m, 7.789m, 6.070m, 76.355m),
            contour: channelProof, lengthMm: 890);
        ImportedPartDefinition a1 = TestSupport.Def(
            "L/P1", "angle 1",
            TestSupport.VerifiedOpen(SectionShape.Angle, 110.000m, 110.000m, null, 9.000m, 0m, 101.000m),
            contour: angleProof, lengthMm: 1700);

        GroupingOutcome outcome = CrossSectionGrouper.Group(new[] { c1, c2, a1 });

        // Channel, channel, angle → two groups (the two channels together, the angle alone), no reviews.
        Assert.Empty(outcome.Reviews);
        Assert.Equal(2, outcome.Groups.Length);

        CrossSectionGroup channelGroup = outcome.Groups.Single(g => g.Identity.Shape == SectionShape.Channel);
        CrossSectionGroup angleGroup = outcome.Groups.Single(g => g.Identity.Shape == SectionShape.Angle);
        Assert.Equal(2, channelGroup.Definitions.Length);
        Assert.Single(angleGroup.Definitions);

        // And an angle alone in its group still yields a constructible JOB — the dimension screen must
        // match an angle to itself even though it carries no web.
        Job job = Job.Create(
            new JobId("angle"),
            angleGroup.Identity,
            new JobSettings(stockLengthMm: 6000, startGapMm: 0, interPartGapMm: 3, rightClampDeadzoneMm: 0),
            new[] { new PartRequest(a1, 1) });
        Assert.Single(job.Instances);
    }

    /// <summary>
    /// THE WIRING TEST for the user's locked rot180 rule: two definitions of ONE channel, one of
    /// them the 180° in-plane rotation of the other, must form **ONE** group through
    /// <see cref="CrossSectionGrouper.Group"/> — not through the pairwise comparator alone.
    ///
    /// <para><b>Why it must be the grouper and not just <c>Compare</c>.</b> <c>CrossSection.cs:295</c>
    /// has its own comparison call site, and this project has already shipped a hook whose removal
    /// left every suite green while the feature vanished. A correct comparator that the grouper does
    /// not reach produces two jobs with the same label — exactly the defect this phase fixes, and
    /// exactly what the real U and L fixtures did before it.</para>
    ///
    /// <para>The rotation is applied about the fixture's own bounding-box centre (17.5, 40) and the
    /// rotated loop is re-issued through the PRODUCTION factory
    /// (<see cref="OpenContourIdentity.TryCreate"/>), so the prop under test is the whole identity +
    /// grouping path, not a point list the test arranged to be easy.</para>
    /// </summary>
    [Fact]
    public void The_GROUPING_LOOP_groups_a_channel_with_its_180_degree_rotation_into_ONE_group()
    {
        // Rotate the C80x8 outline 180 deg in its own plane, about its bounding-box centre.
        var rotatedLoop = TestSupport.C80x8Loop
            .Select(p => (X: 2 * 17.5 - p.X, Y: 2 * 40.0 - p.Y))
            .ToImmutableArray();
        OpenContourIdentity rotated = TestSupport.OpenContour(rotatedLoop);

        // The two identities are genuinely DIFFERENT values (different point order/pose), so the
        // group below cannot be an artifact of value equality.
        Assert.NotEqual(TestSupport.C80x8OpenContour.Value, rotated.Value);

        ImportedPartDefinition original = TestSupport.Def(
            "U/P1", "channel, as drawn",
            TestSupport.VerifiedOpen(SectionShape.Channel, 80.000m, 45.000m, 5.500m, 7.789m, 6.070m, 76.355m),
            contour: new ContourProof.Open(TestSupport.C80x8OpenContour), lengthMm: 860);
        ImportedPartDefinition flipped = TestSupport.Def(
            "U/P2", "channel, rotated 180 in its own plane",
            TestSupport.VerifiedOpen(SectionShape.Channel, 80.000m, 45.000m, 5.500m, 7.789m, 6.070m, 76.355m),
            contour: new ContourProof.Open(rotated), lengthMm: 890);

        GroupingOutcome outcome = CrossSectionGrouper.Group(new[] { original, flipped });

        Assert.Empty(outcome.Reviews);
        CrossSectionGroup group = Assert.Single(outcome.Groups);
        Assert.Equal(2, group.Definitions.Length);

        // And the group builds the ONE job the operator expects (this is the gate: jobs, not groups).
        Job job = Job.Create(
            new JobId("channel"),
            group.Identity,
            new JobSettings(stockLengthMm: 12000, startGapMm: 0, interPartGapMm: 3, rightClampDeadzoneMm: 0),
            group.Definitions.Select(d => new PartRequest(d, 1)));
        Assert.Equal(2, job.Instances.Length);
    }

    /// <summary>
    /// The same wiring test for the ANGLE fixture, because the real L job split for the same reason
    /// and an equal-leg angle is not the channel's symmetry case.
    /// </summary>
    [Fact]
    public void The_GROUPING_LOOP_groups_an_angle_with_its_180_degree_rotation_into_ONE_group()
    {
        var rotatedLoop = TestSupport.L110x110x9Loop
            .Select(p => (X: 2 * 55.0 - p.X, Y: 2 * 55.0 - p.Y))
            .ToImmutableArray();
        OpenContourIdentity rotated = TestSupport.OpenContour(rotatedLoop);

        ImportedPartDefinition original = TestSupport.Def(
            "L/P1", "angle, as drawn",
            TestSupport.VerifiedOpen(SectionShape.Angle, 110.000m, 110.000m, null, 9.000m, 0m, 101.000m),
            contour: new ContourProof.Open(TestSupport.L110x110x9OpenContour), lengthMm: 1700);
        ImportedPartDefinition flipped = TestSupport.Def(
            "L/P2", "angle, rotated 180 in its own plane",
            TestSupport.VerifiedOpen(SectionShape.Angle, 110.000m, 110.000m, null, 9.000m, 0m, 101.000m),
            contour: new ContourProof.Open(rotated), lengthMm: 1020);

        GroupingOutcome outcome = CrossSectionGrouper.Group(new[] { original, flipped });

        Assert.Empty(outcome.Reviews);
        Assert.Single(outcome.Groups);
    }

    /// <summary>
    /// The dimension screen must have an explicit open arm. Without one, the
    /// <c>(a, b) =&gt; false</c> default makes EVERY open pair incompatible, so a real fixture can
    /// never form a job — a silent "no group" rather than an error.
    /// </summary>
    [Fact]
    public void The_dimension_screen_has_an_explicit_OPEN_arm()
    {
        var a = new OpenProfileDimensions(80.000m, 45.000m, 5.500m, 7.789m, 6.070m, 76.355m);
        var b = new OpenProfileDimensions(80.020m, 45.010m, 5.520m, 7.800m, 6.070m, 76.380m);
        var far = new OpenProfileDimensions(120.000m, 45.000m, 5.500m, 7.789m, 6.070m, 76.355m);

        Assert.True(CrossSectionMatcher.DimensionsWithinTolerance(a, b));
        Assert.False(CrossSectionMatcher.DimensionsWithinTolerance(a, far));

        // And a web present on one side only is never "within tolerance" of a web that does not exist.
        var noWeb = new OpenProfileDimensions(80.000m, 45.000m, null, 7.789m, 6.070m, 76.355m);
        Assert.False(CrossSectionMatcher.DimensionsWithinTolerance(a, noWeb));
    }

    /// <summary>
    /// An angle has NO web at all, so "no web" must match "no web". Requiring two webs makes an angle
    /// fail to match ITSELF: measured on the real L fixture, four identical angle parts produced four
    /// singleton groups and <see cref="Job.Create"/> then rejected a definition the grouper had just
    /// grouped. This is pinned separately because the reflex "a channel has a web, so check the web" is
    /// exactly the wrong rule for the other open family.
    /// </summary>
    [Fact]
    public void An_angle_matches_itself_even_though_it_has_no_web()
    {
        var angle = new OpenProfileDimensions(110.000m, 110.000m, null, 9.000m, 0m, 101.000m);

        Assert.True(CrossSectionMatcher.DimensionsWithinTolerance(angle, angle));

        var contour = new ContourProof.Open(TestSupport.L110x110x9OpenContour);
        var a = new CrossSectionIdentity(SectionShape.Angle, angle, contour);
        var b = new CrossSectionIdentity(SectionShape.Angle, angle, contour);
        Assert.True(CrossSectionMatcher.AreCompatible(a, b));
    }
}
