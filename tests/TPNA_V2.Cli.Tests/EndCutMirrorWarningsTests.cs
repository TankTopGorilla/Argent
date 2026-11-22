using System.Collections.Immutable;
using TPNA_V2.Application;
using TPNA_V2.Domain;

namespace TPNA_V2.Cli.Tests;

/// <summary>
/// The mirror disclosure (HD-1): a part whose two ends differ may be exported as the axial mirror
/// of the cutting list, with both ends still named and both angles still right, so the operator
/// cannot see it. Recognition cannot decide an orientation — the cutting list's own Left/Right
/// cells are the only statement of intent — so the deliverable is a warning, never a guess.
///
/// <para>Every angle here is a real fixture value, in normal-vs-axis degrees (90 − saw): the SQ
/// 90/45 parts (P3/P7), the 45/45 parts (P2/P4), and the 60×40 stair set's P2 (saw 27.07 / 62.93),
/// P3 (90 / 62.93) and P6 (saw 54.14 + 35.86).</para>
/// </summary>
public class EndCutMirrorWarningsTests
{
    [Fact]
    public void A_symmetric_part_is_not_reported()
    {
        // P2/P4: both ends a 45° miter, and the list says 45/45 — no handedness to lose.
        string? warning = EndCutMirrorWarnings.For(Candidate(
            new SimpleEndCut(45), new SimpleEndCut(45), "45", "45"));

        Assert.Null(warning);
    }

    [Fact]
    public void A_90_and_45_part_is_reported_with_both_ends_and_its_instance_count()
    {
        // P3/P7: one square end, one 45° miter, list 90/45. The full sentence is pinned so the
        // wording, the order of the ends and the instance count cannot drift apart. The unit stays
        // here: a warning bullet has NO schedule header above it, and this text travels inside
        // plan.json's warnings, so it must be self-contained.
        string? warning = EndCutMirrorWarnings.For(Candidate(
            new SquareEndCut(), new SimpleEndCut(45), "90", "45"));

        Assert.Equal(
            "mirror risk: P3-40x40x4 x 4 (4 instances): the two ends differ — left: Square; " +
            "right: 45.000° (normal-vs-axis) — so the exported solid may be the axial mirror of the " +
            "cutting list. Measured ends read the same as the list's Left/Right cells (90 / 45), " +
            "but that cell order cannot prove the file's own left is the operator's left — verify " +
            "the first part against the drawing.",
            warning);
    }

    [Fact]
    public void A_part_that_matches_only_after_swapping_says_so()
    {
        // The 60×40 P2 shape, oriented the other way round: the list's cells (saw 27.07 / 62.93 =
        // normals 62.93 / 27.07) fit only if the measured left (27.069) is the list's RIGHT end.
        // Two different miters are distinguishable, so this is a real finding — and the text says
        // it may be the list that was written from the other end, not the file that is wrong.
        string? warning = EndCutMirrorWarnings.For(Candidate(
            new SimpleEndCut(27.069), new SimpleEndCut(62.931), "27.07", "62.93"));

        Assert.NotNull(warning);
        Assert.Contains(
            "cells (27.07 / 62.93) match only after swapping left and right", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void A_90_90_list_with_identical_measured_ends_is_not_reported()
    {
        // A list that says both ends are the same makes swapping harmless, whatever the file does.
        string? warning = EndCutMirrorWarnings.For(
            Candidate(new SquareEndCut(), new SquareEndCut(), "90", "90"));

        Assert.Null(warning);
    }

    [Fact]
    public void A_cell_that_is_not_a_saw_angle_is_reported_as_unchecked()
    {
        // A cope or a free-text cell carries no angle this reader can trust; saying nothing would
        // hide the asymmetry, and guessing would be the invented orientation rule HD-1 forbids.
        string? warning = EndCutMirrorWarnings.For(Candidate(
            new ReviewRequiredEndCut("two faces with no fit"), new SimpleEndCut(45), "cope", "45"));

        Assert.NotNull(warning);
        Assert.Contains("could not be cross-checked", warning, StringComparison.Ordinal);
        Assert.Contains("'cope'", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void A_two_angle_cell_matches_a_complex_end()
    {
        // P6: the list's "54.14 + 35.86" saw cell is the {35.862, 54.138} normal pair. The measured
        // left end (35.862) plus this pair is NOT symmetric — the two ends differ — but the cell IS
        // readable, so the warning must cross-check it rather than fall back to "unchecked".
        string? warning = EndCutMirrorWarnings.For(Candidate(
            new SimpleEndCut(35.862),
            new ComplexEndCut(new[]
            {
                new CutFaceRegion(54.138, 537.84),
                new CutFaceRegion(35.862, 317.84),
            }),
            "54.14", "54.14 + 35.86"));

        Assert.NotNull(warning);
        Assert.DoesNotContain("could not be cross-checked", warning, StringComparison.Ordinal);
        Assert.Contains("2 regions: 54.138° / 35.862°", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void The_warnings_are_deterministic_and_follow_the_definition_order()
    {
        var candidates = new[]
        {
            Candidate("P3-40x40x4 x 4", new SquareEndCut(), new SimpleEndCut(45), "90", "45"),
            Candidate("P2-40x40x4 x 2", new SimpleEndCut(45), new SimpleEndCut(45), "45", "45"),
            Candidate("P7-40x40x4 x 4", new SquareEndCut(), new SimpleEndCut(45), "90", "45"),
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
            "P3", "P3", Path.GetFullPath(Path.Combine("parts", "P3.step")), 2, 1320, 1320, true,
            ImmutableArray<string>.Empty, ImmutableArray<string>.Empty);
        var result = new PrototypeResult(
            new PrototypeRunSettings("best-fit", 6000, 0, 3, 0, "STEP", 0),
            ImmutableArray.Create(definition),
            ImmutableArray.Create(job),
            ImmutableArray<BlockedDefinition>.Empty,
            EndCutMirrorWarnings.For(new[]
            {
                new MirrorCandidate("P3", 2, new SquareEndCut(), new SimpleEndCut(45), "90", "45"),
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

    private static MirrorCandidate Candidate(EndCut left, EndCut right, string leftCell, string rightCell) =>
        Candidate("P3-40x40x4 x 4", left, right, leftCell, rightCell);

    private static MirrorCandidate Candidate(
        string definitionId, EndCut left, EndCut right, string leftCell, string rightCell) =>
        new(definitionId, 4, left, right, leftCell, rightCell);
}
