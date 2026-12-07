using System.Text;
using System.Text.Json;
using Argent.Geometry.Mapping;
using Argent.Recognition.Isolation.Protocol;

namespace Argent.Recognition.Isolation.Tests;

/// <summary>
/// Phase 3: the wire contract for OPEN profiles.
///
/// <para><b>Why this file exists at all.</b> A closed section is REQUIRED to have a bore — both width
/// arrays exactly 360 samples, both walls strictly positive. An open section is required not to. Those
/// are opposite contracts, so they are validated separately and a part carries exactly one of them. The
/// negative cases below are the deliverable: the whole point of the reverse-engineering evidence is that
/// the vendor RESTRICTS these sections rather than extending them, and our equivalent restriction is
/// that a payload must not claim a bore it cannot have.</para>
/// </summary>
public class OpenSectionProtocolTests
{
    private const int Samples = 360;

    private static byte[] Encode<T>(T value) =>
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, RecognitionProtocol.SharedOptions));

    /// <summary>A channel: a web joins two flanges. Outer widths only — there is no inner profile.</summary>
    private static OpenSectionWireDto Channel() => new(
        Family: "CHANNEL",
        HeightMm: 80.000,
        WidthMm: 45.000,
        WebThicknessMm: 5.500,
        FlangeThicknessMm: 7.789,
        TaperDeg: 6.070,
        ClearSpanMm: 76.355,
        // EMPTY, because an open profile's centroid sits in the mouth cavity and a support ray from it
        // finds no boundary. Measured on both real fixtures.
        OuterWidths: Array.Empty<double>(),
        StationMm: 430.0,
        // PHASE 3c: the measured OUTLINE is the identity basis and is REQUIRED (see
        // OpenSectionPlacementWireTests) — an open section has no bore, so no other basis can identify it.
        LoopMm: C80x8LoopMm);

    /// <summary>An equal-leg angle: no web, so the field is ABSENT rather than zero.</summary>
    private static OpenSectionWireDto Angle() => new(
        Family: "ANGLE",
        HeightMm: 110.000,
        WidthMm: 110.000,
        WebThicknessMm: null,
        FlangeThicknessMm: 9.000,
        TaperDeg: 0.0,
        ClearSpanMm: 101.000,
        OuterWidths: Array.Empty<double>(),
        StationMm: 850.0,
        LoopMm: L110x110x9LoopMm);

    // ---- PHASE 3c outlines (flat x,y mm). The same literal geometry the Phase 1 identity tests use.

    private static readonly double[] C80x8LoopMm =
    {
        0, 0, 35, 0, 35, 8, 8, 8, 8, 72, 35, 72, 35, 80, 0, 80,
    };

    private static readonly double[] L110x110x9LoopMm =
    {
        0, 0, 110, 0, 110, 9, 9, 9, 9, 110, 0, 110,
    };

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

    // ---------------------------------------------------------------- positive cases

    [Fact]
    public void A_channel_payload_is_structurally_valid_and_round_trips()
    {
        ProtocolValidationResult v = ResponseValidator.Validate(
            ResponseWith("U/P1#1", open: Channel()), "corr-open", new[] { "U/P1#1" });

        Assert.True(v.IsSuccess, string.Join(" | ", v.Failures.Select(f => f.Message)));

        var parsed = JsonSerializer.Deserialize<RecognitionResponse>(
            ResponseWith("U/P1#1", open: Channel()), RecognitionProtocol.SharedOptions)!;
        OpenSectionWireDto s = parsed.Results[0].OpenSection!;

        Assert.Equal("CHANNEL", s.Family);
        Assert.Equal(80.000, s.HeightMm, 3);
        Assert.Equal(45.000, s.WidthMm, 3);
        Assert.Equal(5.500, s.WebThicknessMm!.Value, 3);
        Assert.Equal(6.070, s.TaperDeg, 3);
        Assert.Empty(s.OuterWidths);

        // The record has no inner array at all — the compile-time half of "an open section has no bore".
        Assert.Null(s.GetType().GetProperty("InnerWidths"));
    }

    [Fact]
    public void An_angle_payload_is_valid_with_an_absent_web()
    {
        ProtocolValidationResult v = ResponseValidator.Validate(
            ResponseWith("L/P1#1", open: Angle()), "corr-open", new[] { "L/P1#1" });

        Assert.True(v.IsSuccess, string.Join(" | ", v.Failures.Select(f => f.Message)));
    }

    // ---------------------------------------------------------------- the negative cases

    /// <summary>
    /// An ANGLE carrying a web is claiming a member it does not have. A measured zero would be
    /// indistinguishable from a real web, so the contract is "absent", and this is enforced.
    /// </summary>
    [Fact]
    public void An_angle_that_claims_a_web_is_a_violation()
    {
        OpenSectionWireDto angleWithWeb = Angle() with { WebThicknessMm = 9.000 };

        ProtocolValidationResult v = ResponseValidator.Validate(
            ResponseWith("L/P1#1", open: angleWithWeb), "corr-open", new[] { "L/P1#1" });

        Assert.False(v.IsSuccess);
        Assert.Contains(v.Failures, f => f.Message.Contains("has no web", StringComparison.Ordinal));
    }

    /// <summary>A channel <em>must</em> carry a web; an absent one is as wrong as a fabricated one.</summary>
    [Fact]
    public void A_channel_without_a_web_is_a_violation()
    {
        OpenSectionWireDto channelNoWeb = Channel() with { WebThicknessMm = null };

        ProtocolValidationResult v = ResponseValidator.Validate(
            ResponseWith("U/P1#1", open: channelNoWeb), "corr-open", new[] { "U/P1#1" });

        Assert.False(v.IsSuccess);
        Assert.Contains(v.Failures, f => f.Message.Contains("CHANNEL must carry", StringComparison.Ordinal));
    }

    /// <summary>
    /// The OUTER profile stays on the closed-section contract: it is how a section is compared, and an
    /// open profile is sampled on exactly the same basis. A short array is structurally invalid.
    /// </summary>
    /// <summary>
    /// An open section's outer profile is either ABSENT (the normal case — see the fixture measurement)
    /// or the full 360 samples. A partial array is neither and is rejected, so relaxing "must be 360"
    /// to "may be empty" did not relax it to "anything goes".
    /// </summary>
    [Fact]
    public void An_open_section_with_a_PARTIAL_outer_profile_is_a_violation()
    {
        OpenSectionWireDto shortOuter = Channel() with { OuterWidths = new[] { 80.0, 80.0 } };

        ProtocolValidationResult v = ResponseValidator.Validate(
            ResponseWith("U/P1#1", open: shortOuter), "corr-open", new[] { "U/P1#1" });

        Assert.False(v.IsSuccess);
        Assert.Contains(v.Failures, f => f.Message.Contains("must be EMPTY", StringComparison.Ordinal));
    }

    /// <summary>When the profile IS present it must still be the full closed-section basis.</summary>
    [Fact]
    public void An_open_section_carrying_a_full_outer_profile_is_valid()
    {
        OpenSectionWireDto full = Channel() with { OuterWidths = Enumerable.Repeat(80.0, Samples).ToArray() };

        ProtocolValidationResult v = ResponseValidator.Validate(
            ResponseWith("U/P1#1", open: full), "corr-open", new[] { "U/P1#1" });

        Assert.True(v.IsSuccess, string.Join(" | ", v.Failures.Select(f => f.Message)));
    }

    [Fact]
    public void An_unknown_open_family_is_a_violation()
    {
        OpenSectionWireDto wrong = Channel() with { Family = "OPEN" };

        ProtocolValidationResult v = ResponseValidator.Validate(
            ResponseWith("U/P1#1", open: wrong), "corr-open", new[] { "U/P1#1" });

        Assert.False(v.IsSuccess);
        Assert.Contains(v.Failures, f => f.Message.Contains("CHANNEL | ANGLE", StringComparison.Ordinal));
    }

    /// <summary>
    /// A part carries exactly ONE kind of section. Both at once is a malformed payload, not a preference —
    /// and it is the shape a careless producer would emit if it "just added" the open field.
    /// </summary>
    [Fact]
    public void A_part_carrying_both_a_closed_section_and_an_open_profile_is_a_violation()
    {
        var closed = new SectionWireDto("RECT", 60.0, 40.0, 3.2, 3.2, 45.0,
            Enumerable.Repeat(60.0, Samples).ToArray(),
            Enumerable.Repeat(53.6, Samples).ToArray(), 300.0);

        ProtocolValidationResult v = ResponseValidator.Validate(
            ResponseWith("X/P1#1", closed: closed, open: Channel()), "corr-open", new[] { "X/P1#1" });

        Assert.False(v.IsSuccess);
        Assert.Contains(v.Failures, f => f.Message.Contains("BOTH a closed section and an open", StringComparison.Ordinal));
    }

    /// <summary>And an observed part with neither is still the old, correct violation.</summary>
    [Fact]
    public void A_part_carrying_neither_section_kind_is_a_violation()
    {
        ProtocolValidationResult v = ResponseValidator.Validate(
            ResponseWith("X/P1#1"), "corr-open", new[] { "X/P1#1" });

        Assert.False(v.IsSuccess);
        Assert.Contains(v.Failures, f => f.Message.Contains("no section payload", StringComparison.Ordinal));
    }

    /// <summary>
    /// The wire reaches the observation with no wall and no inner widths anywhere to read.
    /// </summary>
    [Fact]
    public void An_open_payload_becomes_an_observation_with_no_wall_and_no_inner_profile()
    {
        var parsed = JsonSerializer.Deserialize<RecognitionResponse>(
            ResponseWith("U/P1#1", open: Channel()), RecognitionProtocol.SharedOptions)!;
        PartObservation o = WireObservations.ToObservation(parsed.Results[0])!;

        Assert.Null(o.Section);
        Assert.NotNull(o.OpenSection);
        Assert.Equal("CHANNEL", o.OpenSection!.Family);
        Assert.Equal(5.500, o.OpenSection.WebThicknessMm!.Value, 3);
        Assert.True(o.HasExactlyOneSectionKind);

        Type t = typeof(OpenSectionObservation);
        Assert.Null(t.GetProperty("InnerWidths"));
        Assert.Null(t.GetProperty("Wall1Mm"));
        Assert.Null(t.GetProperty("Wall2Mm"));
    }

    [Fact]
    public void An_IBeam_payload_round_trips_and_requires_a_web()
    {
        double[] he100aLoop =
        {
            -50, -48, 50, -48, 50, -40, 2.5, -40, 2.5, 40, 50, 40,
            50, 48, -50, 48, -50, 40, -2.5, 40, -2.5, -40, -50, -40,
        };
        var ibeam = new OpenSectionWireDto(
            Family: "IBEAM",
            HeightMm: 96.000,
            WidthMm: 100.000,
            WebThicknessMm: 5.000,
            FlangeThicknessMm: 8.000,
            TaperDeg: 0.0,
            ClearSpanMm: 80.000,
            OuterWidths: Array.Empty<double>(),
            StationMm: 450.0,
            LoopMm: he100aLoop);

        ProtocolValidationResult valid = ResponseValidator.Validate(
            ResponseWith("I/P1#1", open: ibeam), "corr-open", new[] { "I/P1#1" });
        Assert.True(valid.IsSuccess, string.Join(" | ", valid.Failures.Select(f => f.Message)));

        ProtocolValidationResult missingWeb = ResponseValidator.Validate(
            ResponseWith("I/P1#1", open: ibeam with { WebThicknessMm = null }), "corr-open", new[] { "I/P1#1" });
        Assert.False(missingWeb.IsSuccess);
        Assert.Contains(missingWeb.Failures, f => f.Message.Contains("IBEAM must carry", StringComparison.Ordinal));

        var parsed = JsonSerializer.Deserialize<RecognitionResponse>(
            ResponseWith("I/P1#1", open: ibeam), RecognitionProtocol.SharedOptions)!;
        PartObservation obs = WireObservations.ToObservation(parsed.Results[0]) with { LengthMm = 900.0 };
        var assigned = Argent.Geometry.Recognition.ContourEvidence.Assign(new[] { obs });
        RecognitionOutcome outcome = DomainMapper.ToOutcome(
            assigned[0], new Argent.Domain.PartDefinitionId("I/P1"), "P1");

        Assert.False(outcome.IsReview, outcome.ReviewReason);
        Assert.NotNull(outcome.Definition);
        Assert.Equal(Argent.Domain.SectionShape.IBeam, outcome.Definition!.Profile.Measured.Shape);
        var dims = Assert.IsType<Argent.Domain.OpenProfileDimensions>(outcome.Definition.Profile.Measured.Dimensions);
        Assert.Equal(96.000m, dims.HeightMm);
        Assert.Equal(100.000m, dims.WidthMm);
        Assert.Equal(5.000m, dims.WebThicknessMm);
        Assert.Equal(8.000m, dims.FlangeThicknessMm);
    }

    [Fact]
    public void A_non_observed_result_carrying_an_open_section_is_a_violation()
    {
        var response = new RecognitionResponse(
            RecognitionProtocol.ProtocolVersion,
            "corr-open-incoh",
            new[]
            {
                new PartRecognitionResult(
                    "U/P1#1", "Part", "/parts/open.step",
                    RecognitionStatus.MeasurementFailed.ToString(),
                    "failed", "STEP", null,
                    null, null, null, false, Array.Empty<string>())
                {
                    OpenSection = Channel(),
                },
            });

        ProtocolValidationResult v = ResponseValidator.Validate(
            Encode(response), "corr-open-incoh", new[] { "U/P1#1" });

        Assert.False(v.IsSuccess);
        Assert.Contains(v.Failures, f => f.Code == ProtocolViolationCode.IncoherentStatusPayload);
    }

    [Fact]
    public void An_identity_leak_in_open_section_family_is_rejected()
    {
        OpenSectionWireDto leaked = Channel() with { Family = RecognitionProtocol.CanonicalFormPrefix + "U80x45" };

        ProtocolValidationResult v = ResponseValidator.Validate(
            ResponseWith("U/P1#1", open: leaked), "corr-open", new[] { "U/P1#1" });

        Assert.False(v.IsSuccess);
        Assert.Contains(v.Failures, f => f.Code == ProtocolViolationCode.IdentityOnWire);
    }
}
