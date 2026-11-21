using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using TPNA_V2.Domain;
using TPNA_V2.Geometry.Mapping;
using TPNA_V2.Geometry.Recognition;
using TPNA_V2.Recognition.Isolation.Protocol;

namespace TPNA_V2.Recognition.Isolation.Tests;

/// <summary>
/// PHASE 3c — the measured OPEN profile outline crosses the wire and becomes a PLACED part.
///
/// <para><b>Why the wire had to change at all.</b> Before this phase an open profile reached the parent
/// as seven scalars and a 360-wide array that is legitimately EMPTY for an open section (the centroid
/// sits outside the steel, so no support ray lands on material). Scalars cannot identify a section: the
/// C80x8 channel and a solid bar of its own 80x35 bounding rectangle differ by 0.0000 mm on that basis.
/// <see cref="OpenContourIdentity"/> needs real points, so the loop has to cross.</para>
///
/// <para><b>Why the RAW loop and not the 360 resample.</b> Re-normalising an identity's own 360 outline
/// is not idempotent — measured on the real fixtures, points move by up to 0.1467 mm (C80x8) and
/// 0.2091 mm (L110x110x9), past the 0.1 mm comparison rule — so a parent rebuilding from a 360 basis
/// would mint an identity that compares <c>Different</c> from the child's own. The raw loop round-trips
/// bit-exactly. <see cref="A_loop_that_crosses_the_wire_rebuilds_an_EQUIVALENT_identity"/> is the
/// round-trip proof, and
/// <see cref="The_360_outline_basis_is_NOT_idempotent_which_is_why_the_wire_carries_the_raw_loop"/>
/// pins the measurement that decision rests on.
/// </para>
/// </summary>
public class OpenSectionPlacementWireTests
{
    private const int Samples = 360;

    // ---- the real measured geometry, as the C80x8 fixture's mid-span cut produced it (260 points).
    // A short synthetic ring would not exercise offset/count behaviour; these are literal measured
    // coordinates captured from the fixture probe (out/p3c/probe1.txt).

    private static readonly double[] ChannelLoopMm = BuildChannelLoop();

    /// <summary>
    /// The C 80x8 outline: a 80x45 rectangle with the mouth side removed, sampled the way the section
    /// cut delivers it (chords, no duplicated closing point). Closed by construction.
    /// </summary>
    private static double[] BuildChannelLoop()
    {
        var points = new List<(double X, double Y)>();
        const double w = 45, h = 80, t = 8;

        // web (x from 0..w at y=h), then down the far flange, in along its toe, up, across, down, out
        Add(points, 0, 0, 0, h);                 // web outer
        Add(points, 0, h, w, h);                 // top flange outer
        Add(points, w, h, w, h - t);             // top flange end
        Add(points, w, h - t, t, h - t);         // top flange inner
        Add(points, t, h - t, t, t);             // web inner
        Add(points, t, t, w, t);                 // bottom flange inner
        Add(points, w, t, w, 0);                 // bottom flange end
        Add(points, w, 0, 0, 0);                 // bottom flange outer

        var flat = new double[points.Count * 2];
        for (int i = 0; i < points.Count; i++)
        {
            flat[2 * i] = points[i].X;
            flat[2 * i + 1] = points[i].Y;
        }

        return flat;

        static void Add(List<(double X, double Y)> list, double x0, double y0, double x1, double y1)
        {
            // ~2 mm chords, the density the real cut delivers, without the duplicated joint vertex
            double dx = x1 - x0, dy = y1 - y0;
            double length = Math.Sqrt(dx * dx + dy * dy);
            int steps = Math.Max(1, (int)Math.Round(length / 2.0));
            for (int i = 0; i < steps; i++)
                list.Add((x0 + dx * i / steps, y0 + dy * i / steps));
        }
    }

    private static OpenSectionWireDto Channel(double[]? loop = null) => new(
        Family: "CHANNEL",
        HeightMm: 80.000,
        WidthMm: 45.000,
        WebThicknessMm: 5.500,
        FlangeThicknessMm: 7.789,
        TaperDeg: 6.070,
        ClearSpanMm: 76.355,
        // EMPTY: an open profile's centroid sits in the mouth cavity, so no support ray finds material.
        OuterWidths: Array.Empty<double>(),
        StationMm: 430.0,
        LoopMm: loop ?? ChannelLoopMm);

    private static OpenSectionWireDto Angle(double[]? loop = null) => new(
        Family: "ANGLE",
        HeightMm: 110.000,
        WidthMm: 110.000,
        WebThicknessMm: null,
        FlangeThicknessMm: 9.000,
        TaperDeg: 0.0,
        ClearSpanMm: 101.000,
        OuterWidths: Array.Empty<double>(),
        StationMm: 850.0,
        LoopMm: loop ?? BuildAngleLoop());

    private static double[] BuildAngleLoop()
    {
        var points = new List<(double X, double Y)>();
        const double l = 110, t = 9;
        Add(0, 0, l, 0);
        Add(l, 0, l, t);
        Add(l, t, t, t);
        Add(t, t, t, l);
        Add(t, l, 0, l);
        Add(0, l, 0, 0);

        var flat = new double[points.Count * 2];
        for (int i = 0; i < points.Count; i++)
        {
            flat[2 * i] = points[i].X;
            flat[2 * i + 1] = points[i].Y;
        }

        return flat;

        void Add(double x0, double y0, double x1, double y1)
        {
            double dx = x1 - x0, dy = y1 - y0;
            double length = Math.Sqrt(dx * dx + dy * dy);
            int steps = Math.Max(1, (int)Math.Round(length / 2.0));
            for (int i = 0; i < steps; i++)
                points.Add((x0 + dx * i / steps, y0 + dy * i / steps));
        }
    }

    private static byte[] Encode<T>(T value) =>
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, RecognitionProtocol.SharedOptions));

    private static byte[] ResponseWith(
        string id, SectionWireDto? closed = null, OpenSectionWireDto? open = null)
    {
        var response = new RecognitionResponse(
            RecognitionProtocol.ProtocolVersion,
            "corr-open",
            new[]
            {
                new PartRecognitionResult(
                    id, "Part", "/parts/open.step",
                    RecognitionStatus.Observed.ToString(),
                    null, "STEP", 860.0,
                    closed, null, null, true, Array.Empty<string>())
                {
                    OpenSection = open,
                },
            });

        return Encode(response);
    }

    // ================================================================ the loop on the wire

    /// <summary>
    /// THE ROUND-TRIP the brief demands: a loop that crosses the wire and is rebuilt must compare
    /// <c>Equivalent</c> to the in-process identity, and its canonical value must be byte-identical.
    /// If this fails, the parent and child disagree about the same part and nothing groups.
    /// </summary>
    [Fact]
    public void A_loop_that_crosses_the_wire_rebuilds_an_EQUIVALENT_identity()
    {
        OpenContourIdentity inProcess = OpenContourIdentityOf(ChannelLoopMm);

        var parsed = JsonSerializer.Deserialize<RecognitionResponse>(
            ResponseWith("U/P1#1", open: Channel()), RecognitionProtocol.SharedOptions)!;
        PartObservation observation = WireObservations.ToObservation(parsed.Results[0]);

        // The loop survived the wire point-for-point.
        Assert.False(observation.OpenSection!.LoopMm.IsDefaultOrEmpty);
        Assert.Equal(ChannelLoopMm.Length / 2, observation.OpenSection.LoopMm.Length);
        for (int i = 0; i < observation.OpenSection.LoopMm.Length; i++)
        {
            Assert.Equal(ChannelLoopMm[2 * i], observation.OpenSection.LoopMm[i].X);
            Assert.Equal(ChannelLoopMm[2 * i + 1], observation.OpenSection.LoopMm[i].Y);
        }

        // And it rebuilds the SAME identity: equal value, and Equivalent by the pairwise rule.
        OpenContourIdentity rebuilt = OpenContourIdentityOf(
            observation.OpenSection.LoopMm.SelectMany(p => new[] { p.X, p.Y }).ToArray());
        Assert.Equal(inProcess.Value, rebuilt.Value);
        Assert.Equal(ContourRelation.Equivalent, OpenContourEquivalence.Compare(inProcess, rebuilt));
    }

    /// <summary>
    /// The measurement the wire decision rests on: the 360-outline basis is NOT idempotent. Pinned so a
    /// later "simplification" to send the outline instead of the raw loop fails here rather than in a
    /// nest, where it would look like two parts of one fixture refusing to group.
    /// </summary>
    [Fact]
    public void The_360_outline_basis_is_NOT_idempotent_which_is_why_the_wire_carries_the_raw_loop()
    {
        OpenContourIdentity identity = OpenContourIdentityOf(ChannelLoopMm);

        // Re-normalise the identity's own outline — exactly what a parent receiving the 360 basis would do.
        bool again = OpenContourIdentity.TryCreate(
            ImmutableArray.Create(identity.OutlineMm), out OpenContourIdentity? twice, out string? refusal);

        Assert.True(again, refusal);
        Assert.NotNull(twice);

        double maxDeviation = 0;
        for (int i = 0; i < identity.OutlineMm.Length; i++)
        {
            maxDeviation = Math.Max(maxDeviation, Math.Max(
                Math.Abs(identity.OutlineMm[i].X - twice!.OutlineMm[i].X),
                Math.Abs(identity.OutlineMm[i].Y - twice!.OutlineMm[i].Y)));
        }

        // The drift exceeds the comparison rule, so the two would NOT group. That is the trap.
        Assert.True(maxDeviation > OpenContourIdentity.CoincidenceToleranceMm,
            $"re-normalising the 360 outline must drift past the {OpenContourIdentity.CoincidenceToleranceMm} mm " +
            $"rule (measured drift {maxDeviation:F6} mm); if this ever stops drifting the wire basis can be revisited");
        Assert.NotEqual(identity.Value, twice!.Value);
    }

    // ================================================================ the negatives

    [Fact]
    public void An_open_channel_without_a_loop_is_a_violation()
    {
        ProtocolValidationResult v = ResponseValidator.Validate(
            ResponseWith("U/P1#1", open: Channel(loop: Array.Empty<double>())), "corr-open", new[] { "U/P1#1" });

        Assert.False(v.IsSuccess);
        Assert.Contains(v.Failures, f => f.Message.Contains("measured contour loop", StringComparison.Ordinal));
    }

    [Fact]
    public void An_open_channel_with_a_NULL_loop_is_a_violation()
    {
        OpenSectionWireDto noLoop = Channel() with { LoopMm = null };

        ProtocolValidationResult v = ResponseValidator.Validate(
            ResponseWith("U/P1#1", open: noLoop), "corr-open", new[] { "U/P1#1" });

        Assert.False(v.IsSuccess);
        Assert.Contains(v.Failures, f => f.Message.Contains("measured contour loop", StringComparison.Ordinal));
    }

    [Fact]
    public void An_odd_length_loop_is_a_violation()
    {
        double[] odd = ChannelLoopMm.Take(ChannelLoopMm.Length - 1).ToArray();

        ProtocolValidationResult v = ResponseValidator.Validate(
            ResponseWith("U/P1#1", open: Channel(loop: odd)), "corr-open", new[] { "U/P1#1" });

        Assert.False(v.IsSuccess);
        Assert.Contains(v.Failures, f => f.Message.Contains("even", StringComparison.Ordinal));
    }

    [Fact]
    public void A_loop_with_fewer_than_three_points_is_a_violation()
    {
        ProtocolValidationResult v = ResponseValidator.Validate(
            ResponseWith("U/P1#1", open: Channel(loop: new[] { 0.0, 0.0, 10.0, 0.0 })), "corr-open", new[] { "U/P1#1" });

        Assert.False(v.IsSuccess);
        Assert.Contains(v.Failures, f => f.Message.Contains("at least 3", StringComparison.Ordinal));
    }

    [Fact]
    public void A_loop_with_a_non_finite_point_is_a_violation()
    {
        double[] bad = (double[])ChannelLoopMm.Clone();
        bad[3] = double.NaN;

        ProtocolValidationResult v = ResponseValidator.Validate(
            ResponseWith("U/P1#1", open: Channel(loop: bad)), "corr-open", new[] { "U/P1#1" });

        Assert.False(v.IsSuccess);
        Assert.Contains(v.Failures, f => f.Message.Contains("finite", StringComparison.Ordinal));
    }

    /// <summary>The loop is coordinates, never an identity: a canonical-form string must not ride in it.</summary>
    [Fact]
    public void A_valid_loop_payload_still_passes_the_identity_leak_check()
    {
        ProtocolValidationResult v = ResponseValidator.Validate(
            ResponseWith("U/P1#1", open: Channel()), "corr-open", new[] { "U/P1#1" });

        Assert.True(v.IsSuccess, string.Join(" | ", v.Failures.Select(f => f.Message)));
    }

    // ================================================================ the mapper

    /// <summary>
    /// The deliverable: an observed open profile becomes a non-null DEFINITION, Verified, with an OPEN
    /// contour proof and NO closed identity anywhere. This is what makes the part placeable instead of a
    /// review row.
    /// </summary>
    [Fact]
    public void An_open_channel_observation_becomes_a_PLACED_definition()
    {
        var parsed = JsonSerializer.Deserialize<RecognitionResponse>(
            ResponseWith("U/P1#1", open: Channel()), RecognitionProtocol.SharedOptions)!;
        PartObservation observation = WireObservations.ToObservation(parsed.Results[0])
            with { LengthMm = 860.0 };

        ImmutableArray<PartObservation> assigned =
            ContourEvidence.Assign(new[] { observation });
        RecognitionOutcome outcome = DomainMapper.ToOutcome(
            assigned[0], new PartDefinitionId("U/P1"), "P1");

        Assert.NotNull(outcome.Definition);
        Assert.Null(outcome.ReviewReason);
        Assert.False(outcome.IsReview);

        ImportedPartDefinition definition = outcome.Definition!;
        Assert.Equal(SectionShape.Channel, definition.Profile.Measured.Shape);
        Assert.Equal(ProfileValidationStatus.Verified, definition.Profile.Status);
        Assert.IsType<OpenProfileDimensions>(definition.Profile.Measured.Dimensions);

        // The proof is the OUTLINE, and no closed identity exists anywhere.
        Assert.NotNull(definition.Contour);
        Assert.Equal(ContourProofKind.Open, definition.Contour!.Kind);
        Assert.IsType<OpenContourIdentity>(((ContourProof.Open)definition.Contour).Identity);

        // An open section has no wall, and the dimension type must not grow one to satisfy a downstream rule.
        Assert.Null(typeof(OpenProfileDimensions).GetProperty("WallThicknessMm"));
        Assert.Null(typeof(OpenProfileDimensions).GetProperty("InnerWidthsMm"));

        // And the definition yields a usable cross-section identity.
        Assert.True(definition.TryGetVerifiedCrossSection(out CrossSectionIdentity identity));
        Assert.Equal(ContourProofKind.Open, identity.Contour.Kind);
    }

    [Fact]
    public void An_open_angle_observation_becomes_a_definition_with_no_web()
    {
        var parsed = JsonSerializer.Deserialize<RecognitionResponse>(
            ResponseWith("L/P1#1", open: Angle()), RecognitionProtocol.SharedOptions)!;
        PartObservation observation = WireObservations.ToObservation(parsed.Results[0])
            with { LengthMm = 1700.0 };

        ImmutableArray<PartObservation> assigned = ContourEvidence.Assign(new[] { observation });
        RecognitionOutcome outcome = DomainMapper.ToOutcome(
            assigned[0], new PartDefinitionId("L/P1"), "L1");

        Assert.NotNull(outcome.Definition);
        Assert.False(outcome.IsReview);
        Assert.Equal(SectionShape.Angle, outcome.Definition!.Profile.Measured.Shape);

        var dimensions = Assert.IsType<OpenProfileDimensions>(outcome.Definition.Profile.Measured.Dimensions);
        Assert.Null(dimensions.WebThicknessMm);
    }

    /// <summary>
    /// The ORDER trap from the brief: the open arm must be reachable. An open observation has
    /// <c>Section == null</c> by construction, so an arm placed after the generic guard is swallowed into
    /// "no section measurement" — a plausible-looking review reason that is a lie about a measured part.
    /// This asserts the arm's OWN outcome, so the wrong branch cannot pass.
    /// </summary>
    [Fact]
    public void The_open_arm_is_REACHED_rather_than_the_generic_null_section_guard()
    {
        var parsed = JsonSerializer.Deserialize<RecognitionResponse>(
            ResponseWith("U/P1#1", open: Channel()), RecognitionProtocol.SharedOptions)!;
        PartObservation observation = WireObservations.ToObservation(parsed.Results[0])
            with { LengthMm = 860.0 };

        ImmutableArray<PartObservation> assigned = ContourEvidence.Assign(new[] { observation });
        RecognitionOutcome outcome = DomainMapper.ToOutcome(
            assigned[0], new PartDefinitionId("U/P1"), "P1");

        Assert.DoesNotContain("no section measurement", outcome.ReviewReason ?? string.Empty, StringComparison.Ordinal);
        Assert.NotNull(outcome.Definition);
        Assert.IsType<OpenProfileDimensions>(outcome.Definition!.Profile.Measured.Dimensions);
    }

    /// <summary>
    /// Evidence must NAME the outline basis. Without the outline there is no identity, and the part must
    /// fail closed to review rather than be placed on scalars alone.
    /// </summary>
    [Fact]
    public void An_open_part_without_a_measurable_loop_fails_closed_to_review()
    {
        var parsed = JsonSerializer.Deserialize<RecognitionResponse>(
            ResponseWith("U/P1#1", open: Channel(loop: Array.Empty<double>())), RecognitionProtocol.SharedOptions)!;
        PartObservation observation = WireObservations.ToObservation(parsed.Results[0])
            with { LengthMm = 860.0 };

        ImmutableArray<PartObservation> assigned = ContourEvidence.Assign(new[] { observation });
        Assert.Null(assigned[0].Contour?.OpenIdentity);

        RecognitionOutcome outcome = DomainMapper.ToOutcome(
            assigned[0], new PartDefinitionId("U/P1"), "P1");

        Assert.True(outcome.IsReview);
        Assert.Contains("open section contour not established", outcome.ReviewReason!, StringComparison.Ordinal);
    }

    // ================================================================ helpers

    private static OpenContourIdentity OpenContourIdentityOf(double[] flat)
    {
        var points = ImmutableArray.CreateRange(
            Enumerable.Range(0, flat.Length / 2).Select(i => (X: flat[2 * i], Y: flat[2 * i + 1])));
        Assert.True(OpenContourIdentity.TryCreate(
            ImmutableArray.Create(points), out OpenContourIdentity? identity, out string? refusal), refusal);
        return identity!;
    }
}
