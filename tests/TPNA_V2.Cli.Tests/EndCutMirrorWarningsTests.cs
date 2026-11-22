using System.Collections.Immutable;
using TPNA_V2.Application;
using TPNA_V2.Domain;

namespace TPNA_V2.Cli.Tests;

/// <summary>
/// The mirror disclosure (HD-1): a part whose two ends differ may be exported as the axial mirror
/// of the design, with both ends still named and both angles still right, so the operator cannot
/// see it. Recognition cannot decide an orientation, so the deliverable is a warning that says so,
/// never a guess.
///
/// <para><b>What these cases no longer cover.</b> Three of them used to cross-check the measured
/// ends against a part list's Left/Right cells — "agrees", "agrees only after a swap", "matches
/// neither", and the refusal to read a cope as an angle. That file is not an input any more, so the
/// comparison and the parser behind it are gone with it. The asymmetry disclosure itself, its
/// wording, its instance count and its determinism are all still pinned here.</para>
///
/// <para>Every angle is a real fixture value, in normal-vs-axis degrees (90 − saw): the SQ 90/45
/// parts (P3/P7) and the 45/45 parts (P2/P4).</para>
/// </summary>
public class EndCutMirrorWarningsTests
{
    [Fact]
    public void A_symmetric_part_is_not_reported()
    {
        // P2/P4: both ends a 45° miter — no handedness to lose.
        string? warning = EndCutMirrorWarnings.For(Candidate(
            new SimpleEndCut(45), new SimpleEndCut(45)));

        Assert.Null(warning);
    }

    [Fact]
    public void A_90_and_45_part_is_reported_with_both_ends_and_its_instance_count()
    {
        // P3/P7: one square end, one 45° miter. The full sentence is pinned so the wording, the
        // order of the ends and the instance count cannot drift apart. The unit stays here: a
        // warning bullet has NO schedule header above it, and this text travels inside plan.json's
        // warnings, so it must be self-contained.
        string? warning = EndCutMirrorWarnings.For(Candidate(
            new SquareEndCut(), new SimpleEndCut(45)));

        Assert.Equal(
            "mirror risk: P3-40x40x4 x 4 (4 instances): the two ends differ — left: Square; " +
            "right: 45.000° (normal-vs-axis) — so the exported solid may be the axial mirror of the " +
            "design. Nothing in the part's own geometry says which end is the operator's left: " +
            "verify the first part against the drawing.",
            warning);
    }

    [Fact]
    public void The_warnings_are_deterministic_and_follow_the_definition_order()
    {
        var candidates = new[]
        {
            Candidate("P3-40x40x4 x 4", new SquareEndCut(), new SimpleEndCut(45)),
            Candidate("P2-40x40x4 x 2", new SimpleEndCut(45), new SimpleEndCut(45)),
            Candidate("P7-40x40x4 x 4", new SquareEndCut(), new SimpleEndCut(45)),
        };

        string[] first = EndCutMirrorWarnings.For(candidates).ToArray();
        string[] second = EndCutMirrorWarnings.For(candidates).ToArray();

        Assert.Equal(first, second);
        Assert.Equal(2, first.Length);
        Assert.StartsWith("mirror risk: P3-40x40x4 x 4 ", first[0], StringComparison.Ordinal);
        Assert.StartsWith("mirror risk: P7-40x40x4 x 4 ", first[1], StringComparison.Ordinal);
    }

    [Fact]
    public void The_warning_reaches_the_report_and_the_plan_without_moving_a_single_placement()
    {
        // The operator's two deliverables must both carry the disclosure, and carrying it must not
        // disturb a placement: this is the "disclose, never disrupt" contract in one test.
        var placements = ImmutableArray.Create(
            new PlacedRow("P3#1", "P3", 1320, 0, null,
                LeftEnd: EndCutDto.From(new SquareEndCut()),
                RightEnd: EndCutDto.From(new SimpleEndCut(45))),
            new PlacedRow("P3#2", "P3", 1320, 1323, null,
                LeftEnd: EndCutDto.From(new SquareEndCut()),
                RightEnd: EndCutDto.From(new SimpleEndCut(45))));
        var job = new JobReport(
            "SquareTube 40x40x4#1",
            "SquareTube 40x40x4",
            ImmutableArray.Create(new StockRow(1, placements, WasteMm: 3357, CommonCutCount: 0)),
            ImmutableArray<UnplacedPart>.Empty,
            Utilization: 0.44);
        var definition = new DefinitionReport(
            "P3", "P3", Path.GetFullPath(Path.Combine("parts", "P3.step")), 2, 1320, true,
            ImmutableArray<string>.Empty, ImmutableArray<string>.Empty);
        var result = new PrototypeResult(
            new PrototypeRunSettings("best-fit", 6000, 0, 3, 0, "STEP", 0),
            ImmutableArray.Create(definition),
            ImmutableArray.Create(job),
            ImmutableArray<BlockedDefinition>.Empty,
            EndCutMirrorWarnings.For(new[]
            {
                new MirrorCandidate("P3", 2, new SquareEndCut(), new SimpleEndCut(45)),
            }));

        string directory = Path.Combine(Path.GetTempPath(), "tpna-mirror-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            ReportWriter.Write(result, directory);

            string markdown = File.ReadAllText(Path.Combine(directory, "report.md"));
            string json = File.ReadAllText(Path.Combine(directory, "plan.json"));

            Assert.Contains("mirror risk: P3 (2 instances)", markdown);
            Assert.Contains("left: Square; right: 45.000° (normal-vs-axis)", markdown);
            Assert.Contains("\"mirror risk: P3 (2 instances)", json);

            // The plan still says exactly what it said before: two parts, same stations, same count.
            Assert.Equal(1, result.TotalStocks);
            Assert.Equal(2, result.TotalPlaced);
            Assert.Equal(0, result.TotalUnplaced);
            Assert.Contains("\"instanceId\": \"P3#2\"", json);
            Assert.Contains("\"startMm\": 1323", json);
            Assert.Contains("\"stocks\": 1", json);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static MirrorCandidate Candidate(EndCut left, EndCut right) =>
        Candidate("P3-40x40x4 x 4", left, right);

    private static MirrorCandidate Candidate(string definitionId, EndCut left, EndCut right) =>
        new(definitionId, 4, left, right);
}
