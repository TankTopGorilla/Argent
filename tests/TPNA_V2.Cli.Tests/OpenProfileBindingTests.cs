using TPNA_V2.Application;
using TPNA_V2.Domain;

namespace TPNA_V2.Cli.Tests;

/// <summary>
/// PHASE 3c — the BINDING GATE for an OPEN profile.
///
/// <para><b>Why this file exists.</b> A correct <see cref="ImportedPartDefinition"/> is necessary but not
/// sufficient: <c>PrototypeRunner</c> scores every definition through <see cref="BindingDecision"/>, and
/// before this phase an open profile failed that gate for two reasons unrelated to its measurement —
/// <c>FactsOf</c> supplied no section/wall fact (an <c>OpenProfileDimensions</c> matched neither the tube
/// nor the pipe arm), and the recogniser withheld both end observations. The part was then reported as a
/// review row with a message about the nester, which described the symptom rather than the cause.</para>
///
/// <para><b>What is asserted here.</b> That the facts supplied for an open profile are REAL measurements
/// and that the resulting decision is placement-ready — with the end observations the recogniser actually
/// produces (MITER at both ends, profile unmeasured). Nothing in this test invents a wall: the numbers
/// come from the domain dimension type, which has no wall to invent.</para>
/// </summary>
public class OpenProfileBindingTests
{
    private static ImportedPartDefinition Channel(
        EndCut? left = null, EndCut? right = null, ContourProof? contour = null) =>
        new(new PartDefinitionId("U/P1"),
            "P1-C channel 80 X 8 x 860",
            "P1-C channel 80 X 8 x 860.step",
            ChannelProfile(),
            left ?? new SimpleEndCut(30.0),
            right ?? new SimpleEndCut(30.0),
            contour,
            860.0);

    private static ProfileData ChannelProfile() =>
        new(new MeasuredProfile(
                SectionShape.Channel,
                // The real measured C80x8 values: mouth 80, flange projection 45, web 5.5,
                // flange 7.789 at mid-depth, 6.070 deg draft, clear mouth 76.355.
                new OpenProfileDimensions(80.000m, 45.000m, 5.500m, 7.789m, 6.070m, 76.355m)),
            correction: null,
            ProfileValidationStatus.Verified);

    private static OpenContourIdentity ChannelContour()
    {
        // The same literal C 80x8 outline the Phase 1 identity tests use.
        var loop = new[]
        {
            (0.0, 0.0), (35.0, 0.0), (35.0, 8.0), (8.0, 8.0), (8.0, 72.0),
            (35.0, 72.0), (35.0, 80.0), (0.0, 80.0),
        };
        if (!OpenContourIdentity.TryCreate(
                System.Collections.Immutable.ImmutableArray.Create(
                    System.Collections.Immutable.ImmutableArray.CreateRange(loop)),
                out OpenContourIdentity? identity, out string? refusal))
        {
            throw new InvalidOperationException("fixture outline refused: " + refusal);
        }

        return identity;
    }

    /// <summary>
    /// The section/wall facts must be a real measurement. Before the fix both were null for every open
    /// profile, so <see cref="BindingRule.WallPlausible"/> failed a part whose dimensions were perfect.
    /// </summary>
    [Fact]
    public void FactsOf_supplies_a_section_extent_and_a_thinnest_member_for_an_open_profile()
    {
        BindingFacts facts = PrototypeRunner.FactsOf(Channel());

        Assert.NotNull(facts.SectionMinMm);
        Assert.NotNull(facts.WallMm);

        // Smallest overall extent of an 80 x 45 section.
        Assert.Equal(45.0, facts.SectionMinMm!.Value, 6);
        // Thinnest measured member: min(web 5.5, flange 7.789) = 5.5.
        Assert.Equal(5.5, facts.WallMm!.Value, 6);
        Assert.True(facts.ProfileVerified);
    }

    [Fact]
    public void An_open_channel_with_its_measured_ends_is_PLACEMENT_READY()
    {
        BindingFacts facts = PrototypeRunner.FactsOf(
            Channel(contour: new ContourProof.Open(ChannelContour())));

        BindingDecision decision = BindingDecision.Evaluate(facts);

        Assert.True(decision.PlacementReady, decision.Summary + ": " +
            string.Join(" | ", decision.Failures.Select(f => f.Rule + ": " + f.Detail)));
        Assert.Empty(decision.Failures);
    }

    /// <summary>
    /// An open profile with no OUTLINE has no contour proof, and the gate must refuse it. This is the
    /// fail-closed half: placement requires proof, never a well-formed set of scalars.
    /// </summary>
    [Fact]
    public void An_open_channel_without_a_contour_proof_is_NOT_placement_ready()
    {
        BindingFacts facts = PrototypeRunner.FactsOf(Channel(contour: null));

        BindingDecision decision = BindingDecision.Evaluate(facts);

        Assert.False(decision.PlacementReady);
        Assert.Contains(decision.Failures, f => f.Rule == BindingRule.ContourEstablished);
    }

    /// <summary>
    /// And an end that genuinely requires review must still block — the open arm carries the measured
    /// ends, it does not wave them through.
    /// </summary>
    [Fact]
    public void An_open_channel_with_an_unmeasured_end_is_NOT_placement_ready()
    {
        BindingFacts facts = PrototypeRunner.FactsOf(
            Channel(left: new ReviewRequiredEndCut("left end: no end measurement"),
                    contour: new ContourProof.Open(ChannelContour())));

        BindingDecision decision = BindingDecision.Evaluate(facts);

        Assert.False(decision.PlacementReady);
        Assert.Contains(decision.Failures, f => f.Rule == BindingRule.EndsClassified);
    }

    // ============================================================== the label

    /// <summary>
    /// The job/report label. A catch-all here (`_ => "?"`) is how unlike sections start sharing a name;
    /// the open arm must name the section, and a channel must not be labelled like an angle.
    /// </summary>
    [Fact]
    public void The_cross_section_label_names_an_open_section_and_never_collapses_to_a_question_mark()
    {
        var channel = new CrossSectionIdentity(
            SectionShape.Channel,
            new OpenProfileDimensions(80.000m, 45.000m, 5.500m, 7.789m, 6.070m, 76.355m),
            new ContourProof.Open(ChannelContour()));
        var angle = new CrossSectionIdentity(
            SectionShape.Angle,
            new OpenProfileDimensions(110.000m, 110.000m, null, 9.000m, 0m, 101.000m),
            new ContourProof.Open(ChannelContour()));

        string channelLabel = PrototypeRunner.CrossSectionLabel(channel);
        string angleLabel = PrototypeRunner.CrossSectionLabel(angle);

        Assert.DoesNotContain("?", channelLabel, StringComparison.Ordinal);
        Assert.DoesNotContain("?", angleLabel, StringComparison.Ordinal);

        Assert.Contains("Channel", channelLabel, StringComparison.Ordinal);
        Assert.Contains("Angle", angleLabel, StringComparison.Ordinal);
        Assert.NotEqual(channelLabel, angleLabel);

        // A channel's label states its web; an angle has none, so it must not print one.
        Assert.Contains("w5.5", channelLabel, StringComparison.Ordinal);
        Assert.DoesNotContain("w", angleLabel, StringComparison.Ordinal);
    }

    [Fact]
    public void An_IBeam_labels_computes_area_matches_stock_rack_and_parses_cli_repair()
    {
        var he100a = new OpenProfileDimensions(96.000m, 100.000m, 5.000m, 8.000m, 0m, 80.000m);
        var identity = new CrossSectionIdentity(
            SectionShape.IBeam,
            he100a,
            new ContourProof.Open(ChannelContour()));

        string label = PrototypeRunner.CrossSectionLabel(identity);
        Assert.Equal("IBeam 96x100x8w5", label);

        // Area = 2 * 100 * 8 + (96 - 16) * 5 = 2000 mm2
        double area = MaterialEstimator.ComputeCrossSectionAreaMm2(he100a);
        Assert.Equal(2000.0, area, 6);
        Assert.True(MaterialEstimator.TryParseCrossSectionAreaMm2(label, out double parsedArea));
        Assert.Equal(2000.0, parsedArea, 6);

        // Stock rack matching: matches regardless of 96x100 vs 100x96 or HEA/IPE/IBeam prefix.
        var rack = new ProfileStockRack("HEA 100x96x8w5", System.Collections.Immutable.ImmutableArray.Create(new StockBatch(6000, 10)), Category: StockProfileCategory.IBeam);
        Assert.True(rack.Matches(label));
        Assert.True(new ProfileStockRack("IBeam 96x100x8", System.Collections.Immutable.ImmutableArray.Create(new StockBatch(6000, 10))).Matches(label));
        Assert.False(new ProfileStockRack("Channel 96x100x8w5", System.Collections.Immutable.ImmutableArray.Create(new StockBatch(6000, 10))).Matches(label));

        // CLI --repair supports ibeam / hea / ipe / heb aliases.
        PrototypeOptions opts = TPNA_V2.Cli.Program.ParseNest(new[]
        {
            "--parts", @"C:\parts",
            "--repair", "P1:shape=hea,height=96,width=100,flange=8,web=5,clear-span=80,reason=confirmed HE100A",
        });
        PartRepairSpec repair = Assert.Single(opts.Repairs);
        Assert.Equal(SectionShape.IBeam, repair.Correction.Shape);
        var repairedDims = Assert.IsType<OpenProfileDimensions>(repair.Correction.Dimensions);
        Assert.Equal(5m, repairedDims.WebThicknessMm);
    }
}
