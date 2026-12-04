using System.Collections.Immutable;
using Argent.Application;
using Argent.Cli;
using Argent.Domain;

namespace Argent.Cli.Tests;

public class ReportWriterTests
{
    [Fact]
    public void The_report_contains_every_stock_every_part_and_every_unplaced_reason()
    {
        var rows = ImmutableArray.Create(
            new PlacedRow("A#1", "A", 1000, 0),
            new PlacedRow("A#2", "A", 1000, 1003));
        var stock = new StockRow(1, rows, WasteMm: 3997, CommonCutCount: 0);
        var job = new JobReport(
            "J1",
            "RectangularTube 40x40x4",
            ImmutableArray.Create(stock),
            ImmutableArray.Create(new UnplacedPart(new PartInstanceId("B#1"), 9000, "does not fit")),
            Utilization: 0.33);
        var definition = new DefinitionReport(
            "A", "A", Path.GetFullPath(Path.Combine("parts", "A.step")), 2, 1000, true,
            ImmutableArray<string>.Empty, ImmutableArray<string>.Empty);
        var blocked = ImmutableArray.Create(
            new BlockedDefinition("C", "C", 3, "grouping: AmbiguousToleranceChain — not pairwise compatible"));
        var result = new PrototypeResult(
            new PrototypeRunSettings("best-fit", 6000, 0, 3, 0, "STEP", 0),
            ImmutableArray.Create(definition),
            ImmutableArray.Create(job),
            blocked,
            ImmutableArray.Create("end-cut compatibility is not modelled"));

        string directory = Path.Combine(Path.GetTempPath(), "argent-report-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            ReportWriter.Write(result, directory);

            string markdown = File.ReadAllText(Path.Combine(directory, "report.md"));
            Assert.Contains("A#1", markdown);
            Assert.Contains("A#2", markdown);
            Assert.Contains("B#1", markdown);
            Assert.Contains("does not fit", markdown);
            Assert.Contains("RectangularTube 40x40x4", markdown);
            Assert.Contains("end-cut compatibility is not modelled", markdown);
            Assert.Contains("blocked instances: **3**", markdown);
            Assert.Contains("AmbiguousToleranceChain", markdown);
            Assert.True(File.Exists(Path.Combine(directory, "plan.json")));

            // Provenance lives in the machine-readable plan only: the operator tables are unchanged.
            string json = File.ReadAllText(Path.Combine(directory, "plan.json"));
            Assert.Contains("\"sourcePath\"", json);
            Assert.Contains("\"definitionId\"", json);
            Assert.DoesNotContain("sourcePath", markdown);
            Assert.DoesNotContain("definitionId", markdown);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Review_is_counted_in_instances_and_the_buckets_reconcile_with_the_cutting_list()
    {
        // One placement-ready definition (2 instances: 1 placed, 1 unplaced) and one review
        // definition (3 instances). Every instance must be in exactly one bucket.
        var definition = Ready("A", quantity: 2);
        var review = new DefinitionReport(
            "C", "C", Path.GetFullPath(Path.Combine("parts", "C.step")), 3, null, false,
            ImmutableArray.Create("binding: axial length was not measured"),
            ImmutableArray<string>.Empty);

        var job = new JobReport(
            "J1",
            "RectangularTube 40x40x4",
            ImmutableArray.Create(new StockRow(1, ImmutableArray.Create(new PlacedRow("A#1", "A", 1000, 0)), WasteMm: 4997, CommonCutCount: 0)),
            ImmutableArray.Create(new UnplacedPart(new PartInstanceId("A#2"), 1000, "does not fit")),
            Utilization: 0.1667);
        var result = new PrototypeResult(
            new PrototypeRunSettings("best-fit", 6000, 0, 3, 0, "STEP", 0),
            ImmutableArray.Create(definition, review),
            ImmutableArray.Create(job),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        Assert.Equal(1, result.TotalPlaced);
        Assert.Equal(1, result.TotalUnplaced);
        Assert.Equal(0, result.TotalBlocked);
        Assert.Equal(3, result.TotalReviewQuantity);
        Assert.Equal(1, result.TotalReview);
        Assert.Equal(
            result.Definitions.Sum(d => d.Quantity),
            result.TotalPlaced + result.TotalUnplaced + result.TotalBlocked + result.TotalReviewQuantity);

        string markdown = WriteAndRead(result);

        Assert.Contains("placed: **1**", markdown);
        Assert.Contains("unplaced instances: **1**", markdown);
        Assert.Contains("blocked instances: **0**", markdown);
        Assert.Contains("review instances: **3** (1 definitions not placement-ready)", markdown);

        // The review definition is a real unresolved row, so §3 can no longer say "None."
        Assert.DoesNotContain("_None._", markdown);
        Assert.Contains("- **C** × 3 — binding: axial length was not measured", markdown);
    }

    [Fact]
    public void A_report_without_unplaced_blocked_or_review_rows_still_says_None()
    {
        var job = new JobReport(
            "J1",
            "RectangularTube 40x40x4",
            ImmutableArray.Create(new StockRow(1, ImmutableArray.Create(new PlacedRow("A#1", "A", 1000, 0)), WasteMm: 4997, CommonCutCount: 0)),
            ImmutableArray<UnplacedPart>.Empty,
            Utilization: 0.1667);
        var result = new PrototypeResult(
            new PrototypeRunSettings("best-fit", 6000, 0, 3, 0, "STEP", 0),
            ImmutableArray.Create(Ready("A", quantity: 1)),
            ImmutableArray.Create(job),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        string markdown = WriteAndRead(result);

        Assert.Contains("_None._", markdown);
        Assert.Contains("review instances: **0** (0 definitions not placement-ready)", markdown);
    }

    [Theory]
    [InlineData("line1\nline2|pipe")]
    [InlineData("line1\r\nline2|pipe")]
    public void A_multi_line_failure_stays_inside_its_table_cell(string failure)
    {
        var definition = new DefinitionReport(
            "D", "D", Path.GetFullPath(Path.Combine("parts", "D.step")), 1, null, false,
            ImmutableArray.Create(failure),
            ImmutableArray<string>.Empty);
        var result = new PrototypeResult(
            new PrototypeRunSettings("best-fit", 6000, 0, 3, 0, "STEP", 0),
            ImmutableArray.Create(definition),
            ImmutableArray<JobReport>.Empty,
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        string markdown = WriteAndRead(result);
        string[] lines = markdown.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();

        string row = Assert.Single(lines, l => l.StartsWith("|", StringComparison.Ordinal) && l.Contains("line1"));
        Assert.Contains("line1<br>line2\\|pipe", row);
        Assert.DoesNotContain(lines, l => l.Trim() == "line2|pipe");
    }

    [Fact]
    public void The_plan_carries_kerf_and_shared_cuts()
    {
        PrototypeResult result = Sample(kerfMm: 2, sharedCuts: 1);

        string directory = Path.Combine(Path.GetTempPath(), "argent-report-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            ReportWriter.Write(result, directory);

            string markdown = File.ReadAllText(Path.Combine(directory, "report.md"));
            string json = File.ReadAllText(Path.Combine(directory, "plan.json"));
            Assert.Contains("kerf: **2**", markdown);
            Assert.Contains("\"kerfMm\": 2", json);
            Assert.Contains("\"commonCuts\": 1", json);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static DefinitionReport Ready(string id, int quantity) =>
        new(id, id, Path.GetFullPath(Path.Combine("parts", id + ".step")), quantity, 1000, true,
            ImmutableArray<string>.Empty, ImmutableArray<string>.Empty);

    [Fact]
    public void The_markdown_report_has_a_per_stock_cut_schedule_with_the_angle_convention()
    {
        // The 60×40 stair fixture's shape: a square/simple part followed by a part whose left
        // end needs review and whose right end is the two-region 54.138/35.862 cut.
        var rows = ImmutableArray.Create(
            new PlacedRow("P1#1", "P1", 3460, 0, null,
                LeftEnd: EndCutDto.From(new SquareEndCut()),
                RightEnd: EndCutDto.From(new SimpleEndCut(35.862))),
            new PlacedRow("P6#1", "P6", 4280.5, 3463, null,
                LeftEnd: EndCutDto.From(new ReviewRequiredEndCut("two faces with no fit")),
                RightEnd: EndCutDto.From(new ComplexEndCut(new[]
                {
                    new CutFaceRegion(54.138, 537.84),
                    new CutFaceRegion(35.862, 317.84),
                }))));

        string markdown = WriteAndRead(CutResult(rows));

        Assert.Contains("## 3. Cut schedule", markdown);
        Assert.Contains("normal-vs-axis", markdown);
        Assert.Contains("not deviation from square", markdown);
        Assert.Contains("| Seq | Part | Length (mm) | Left cut | Right cut | Starts at (mm) | Ends at (mm) |", markdown);

        // Every end shape renders in the operator's vocabulary, in physical order.
        Assert.Contains("| 1 | P1#1 | 3460.000 | Square | 35.862° | 0.000 | 3460.000 |", markdown);
        Assert.Contains("| 2 | P6#1 | 4280.500 | REVIEW: two faces with no fit | 2 regions: 54.138° / 35.862° | 3463.000 | 7743.500 |", markdown);

        // The remnant is printed at the right-hand end of the bar.
        Assert.Contains("Remnant at the right-hand end: **4256.500 mm** (12000.000 mm usable - 7743.500 mm used)", markdown);

        // Additive only: the old sections keep their content under their new numbers.
        Assert.Contains("## 4. Unplaced and blocked", markdown);
        Assert.Contains("## 5. Warnings", markdown);
        Assert.Contains("## 1. Recognition and binding", markdown);
        Assert.Contains("## 2. Jobs", markdown);
    }

    /// <summary>
    /// PART B — the cut schedule states the angle convention ONCE, in its header, and never on the
    /// cells. Measured on the real U fixture before the fix: <c>(normal-vs-axis)</c> appeared
    /// <b>13 times</b> in one report.md (the header plus every one of the 12 non-square cells), which
    /// wrapped the table for no information gain. The header sentence already defines the convention,
    /// so a per-row suffix is noise on every row.
    ///
    /// <para>The assertion is on the RENDERED text, not on <see cref="EndCutDto.Describe"/>: the
    /// defect was visible in what an operator reads, and a unit test that only inspected the
    /// formatting helper would not have caught a second injection site in the writer.</para>
    /// </summary>
    [Fact]
    public void The_cut_schedule_states_the_angle_convention_once_and_never_per_row()
    {
        // Six non-square cells: three parts with a simple miter at BOTH ends (the real U fixture's
        // shape, where the defect was measured), plus the complex two-region end.
        var rows = ImmutableArray.Create(
            new PlacedRow("P1#1", "P1", 860, 0, null,
                LeftEnd: EndCutDto.From(new SimpleEndCut(30.0)),
                RightEnd: EndCutDto.From(new SimpleEndCut(30.0))),
            new PlacedRow("P2#1", "P2", 890, 863, null,
                LeftEnd: EndCutDto.From(new SimpleEndCut(45.0)),
                RightEnd: EndCutDto.From(new SimpleEndCut(45.0))),
            new PlacedRow("P4#1", "P4", 1700, 1756, null,
                LeftEnd: EndCutDto.From(new SimpleEndCut(61.928)),
                RightEnd: EndCutDto.From(new ComplexEndCut(new[]
                {
                    new CutFaceRegion(54.138, 537.84),
                    new CutFaceRegion(35.862, 317.84),
                }))));

        string markdown = WriteAndRead(CutResult(rows));

        // The convention is stated — exactly once — by the §3 header.
        Assert.Equal(1, CountOccurrences(markdown, "normal-vs-axis"));

        // And it is the header that carries it, in so many words.
        Assert.Contains("Cut angles are the measured cut-plane normal against the tube axis", markdown);
        Assert.Contains("saw = 90° - normal", markdown);

        // The measured degrees are still there, on every cell that has an angle.
        Assert.Contains("30.000°", markdown);
        Assert.Contains("45.000°", markdown);
        Assert.Contains("61.928°", markdown);
        Assert.Contains("2 regions: 54.138° / 35.862°", markdown);

        // The schedule was a table and must stay one: a suffix that wrapped every cell is what this
        // change removes, not the rows themselves.
        Assert.Contains("| 1 | P1#1 | 860.000 | 30.000° | 30.000° | 0.000 | 860.000 |", markdown);
        Assert.Contains("| 2 | P2#1 | 890.000 | 45.000° | 45.000° | 863.000 | 1753.000 |", markdown);

        // Specifically: NO cut-schedule cell carries the token. The only other place the token may
        // appear in a report is a mirror-risk warning bullet, which has no header above it and is
        // asserted separately; here there are no warnings at all.
        string schedule = markdown[markdown.IndexOf("## 3. Cut schedule", StringComparison.Ordinal)..];
        Assert.DoesNotContain("° (normal-vs-axis)", schedule);
    }

    [Fact]
    public void A_shared_cut_is_printed_once_on_the_boundary_with_its_partner()
    {
        // A merged boundary: one saw cut produces both faces, so the marker lives on the
        // right-hand part's left cut and nowhere else.
        var rows = ImmutableArray.Create(
            new PlacedRow("P1#1", "P1", 3460, 0, null,
                LeftEnd: EndCutDto.From(new SquareEndCut()),
                RightEnd: EndCutDto.From(new SquareEndCut())),
            new PlacedRow("P1#2", "P1", 3460, 3460, "P1#1",
                LeftEnd: EndCutDto.From(new SimpleEndCut(54.138)),
                RightEnd: EndCutDto.From(new SquareEndCut())));

        string markdown = WriteAndRead(CutResult(rows, commonCuts: 1));

        Assert.Contains("shared with P1#1", markdown);
        Assert.Contains("one saw cut", markdown);
        Assert.Equal(1, CountOccurrences(markdown, "shared with P1#1"));
    }

    [Fact]
    public void The_plan_carries_both_end_cuts_for_every_placement()
    {
        var rows = ImmutableArray.Create(
            new PlacedRow("P6#1", "P6", 4280.5, 0, null,
                LeftEnd: EndCutDto.From(new SimpleEndCut(35.862)),
                RightEnd: EndCutDto.From(new ComplexEndCut(new[]
                {
                    new CutFaceRegion(54.138, 537.84),
                    new CutFaceRegion(35.862, 317.84),
                }))));

        string json = WriteAndReadPlan(CutResult(rows));

        Assert.Contains("\"leftEnd\"", json);
        Assert.Contains("\"rightEnd\"", json);
        Assert.Contains("\"kind\": \"SIMPLE\"", json);
        Assert.Contains("\"normalAngleDeg\": 35.862", json);
        Assert.Contains("\"kind\": \"COMPLEX\"", json);
        Assert.Contains("\"regions\": [", json);
        Assert.Contains("\"normalAngleDeg\": 54.138", json);
        Assert.Contains("\"areaMm2\": 537.84", json);
        // A complex end has no single angle, so the planner must not invent one.
        Assert.Contains("\"normalAngleDeg\": null", json);
    }

    [Fact]
    public void The_report_is_byte_identical_across_two_writes()
    {
        var rows = ImmutableArray.Create(
            new PlacedRow("P1#1", "P1", 3460, 0, null,
                LeftEnd: EndCutDto.From(new SquareEndCut()),
                RightEnd: EndCutDto.From(new SimpleEndCut(35.862))));

        Assert.Equal(WriteAndRead(CutResult(rows)), WriteAndRead(CutResult(rows)));

        // Guard, not the only point of this test: the new section must be present, and it must
        // carry nothing that changes between two writes (no timestamp, no wall clock).
        string markdown = WriteAndRead(CutResult(rows));
        Assert.Contains("## 3. Cut schedule", markdown);
        Assert.DoesNotContain(DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), markdown);
    }

    [Fact]
    public void The_report_separates_remnants_from_waste_and_states_the_inventory()
    {
        // Gap 3: one bar keeps a 4000 mm offcut (a remnant at a 300 mm minimum), the other leaves
        // 120 mm (waste). The report must say which is which instead of calling both "waste".
        var job = new JobReport(
            "J1",
            "RectangularTube 40x40x4",
            ImmutableArray.Create(
                new StockRow(
                    1, ImmutableArray.Create(new PlacedRow("A#1", "A", 1000, 0)),
                    WasteMm: 4000, CommonCutCount: 0, RemnantMm: 4000, StockLengthMm: 6000),
                new StockRow(
                    2, ImmutableArray.Create(new PlacedRow("A#2", "A", 5880, 0)),
                    WasteMm: 120, CommonCutCount: 0, RemnantMm: 0, StockLengthMm: 6000)),
            ImmutableArray<UnplacedPart>.Empty,
            Utilization: 0.57,
            Consumed: ImmutableArray.Create(new StockConsumption(6000, 2)));
        var result = new PrototypeResult(
            new PrototypeRunSettings("best-fit", 6000, 0, 3, 0, "STEP", 0),
            ImmutableArray.Create(Ready("A", quantity: 2)),
            ImmutableArray.Create(job),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        Assert.Equal(1, result.TotalRemnants);
        Assert.Equal(4000, result.TotalRemnantMm);

        string directory = Path.Combine(Path.GetTempPath(), "argent-report-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            ReportWriter.Write(result, directory);

            string markdown = File.ReadAllText(Path.Combine(directory, "report.md"));
            Assert.Contains("- stock inventory: **unlimited × 6000 mm**", markdown);
            Assert.Contains("- bars used: **2 × 6000 mm**", markdown);
            Assert.Contains("- remnants: **1 piece, total 4000.000 mm**", markdown);
            Assert.Contains("bars consumed: **2 × 6000 mm**", markdown);
            Assert.Contains("Remnant at the right-hand end: **4000.000 mm**", markdown);
            Assert.Contains("Waste at the right-hand end: **120.000 mm**", markdown);
            Assert.Contains("below the 300 mm reusable minimum", markdown);
            Assert.Contains("### Stock 2 (6000 mm)", markdown);

            string json = File.ReadAllText(Path.Combine(directory, "plan.json"));
            Assert.Contains("\"stockInventory\"", json);
            Assert.Contains("\"remnantThresholdMm\": 300", json);
            Assert.Contains("\"leftoverMm\": 4000", json);
            Assert.Contains("\"remnantMm\": 4000", json);
            Assert.Contains("\"wasteMm\": 0", json);
            Assert.Contains("\"stockLengthMm\": 6000", json);
            Assert.Contains("\"consumed\": [", json);
            Assert.Contains("\"remnants\": 1", json);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Head_trim_is_serialized_in_plan_json_and_reported_in_markdown_only_when_positive()
    {
        var rowsZero = ImmutableArray.Create(new PlacedRow("A#1", "A", 1000, 0));
        var resultZero = new PrototypeResult(
            new PrototypeRunSettings("best-fit", 6000, 0, 3, 0, "STEP", 2, HeadTrimMm: 0),
            ImmutableArray.Create(Ready("A", quantity: 1)),
            ImmutableArray.Create(new JobReport(
                "J1", "RectangularTube 40x40x4",
                ImmutableArray.Create(new StockRow(1, rowsZero, WasteMm: 5000, CommonCutCount: 0, RemnantMm: 5000, StockLengthMm: 6000)),
                ImmutableArray<UnplacedPart>.Empty, 1000.0 / 6000.0)),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        string mdZero = WriteAndRead(resultZero);
        string jsonZero = WriteAndReadPlan(resultZero);
        Assert.DoesNotContain("- head trim:", mdZero);
        Assert.Contains("\"headTrimMm\": 0", jsonZero);

        // With HeadTrimMm = 15, KerfMm = 2, StartGapMm = 10 -> EffectiveStartMm = 27, usable = 5973, leftover = 4973.
        var rowsTrim = ImmutableArray.Create(new PlacedRow("A#1", "A", 1000, 27));
        var resultTrim = new PrototypeResult(
            new PrototypeRunSettings("best-fit", 6000, 10, 3, 0, "STEP", 2, HeadTrimMm: 15),
            ImmutableArray.Create(Ready("A", quantity: 1)),
            ImmutableArray.Create(new JobReport(
                "J1", "RectangularTube 40x40x4",
                ImmutableArray.Create(new StockRow(1, rowsTrim, WasteMm: 4973, CommonCutCount: 0, RemnantMm: 4973, StockLengthMm: 6000)),
                ImmutableArray<UnplacedPart>.Empty, 1000.0 / 5973.0)),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        string mdTrim = WriteAndRead(resultTrim);
        string jsonTrim = WriteAndReadPlan(resultTrim);
        Assert.Contains("- head trim: **15** mm (consumes **17** mm with kerf)", mdTrim);
        Assert.Contains("(5973.000 mm usable - 1000.000 mm used)", mdTrim);
        Assert.Contains("\"headTrimMm\": 15", jsonTrim);
    }

    /// <summary>
    /// One definition, one job, one stock of the given rows. Waste is the usable length minus
    /// the used span, computed the way <c>PrototypeRunner</c> computes it.
    /// </summary>
    private static PrototypeResult CutResult(
        ImmutableArray<PlacedRow> rows, double stockLengthMm = 12000, int commonCuts = 0)
    {
        double used = rows.Sum(r => r.LengthMm);
        for (int i = 1; i < rows.Length; i++)
            used += rows[i].StartMm - (rows[i - 1].StartMm + rows[i - 1].LengthMm);

        var job = new JobReport(
            "J1",
            "RectangularTube 60x40x3.2",
            ImmutableArray.Create(new StockRow(
                1, rows, WasteMm: Math.Max(0, stockLengthMm - used), CommonCutCount: commonCuts)),
            ImmutableArray<UnplacedPart>.Empty,
            Utilization: used / stockLengthMm);

        return new PrototypeResult(
            new PrototypeRunSettings("best-fit", stockLengthMm, 0, 3, 0, "STEP", 0),
            ImmutableArray.Create(Ready("P1", quantity: 1)),
            ImmutableArray.Create(job),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);
    }

    private static string WriteAndReadPlan(PrototypeResult result)
    {
        string directory = Path.Combine(Path.GetTempPath(), "argent-report-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            ReportWriter.Write(result, directory);
            return File.ReadAllText(Path.Combine(directory, "plan.json"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static int CountOccurrences(string text, string needle)
    {
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }

        return count;
    }

    /// <summary>
    /// One definition, one job, one stock of two 1000 mm parts whose boundary is <paramref
    /// name="kerfMm"/> wide. With <paramref name="sharedCuts"/> = 1 the second part names the
    /// first as its shared-cut partner — the shape a merged boundary has in a real plan.
    /// </summary>
    private static PrototypeResult Sample(double kerfMm = 0, int sharedCuts = 0)
    {
        var rows = ImmutableArray.Create(
            new PlacedRow("A#1", "A", 1000, 0),
            new PlacedRow("A#2", "A", 1000, 1000 + kerfMm, sharedCuts > 0 ? "A#1" : null));
        var job = new JobReport(
            "J1",
            "RectangularTube 40x40x4",
            ImmutableArray.Create(new StockRow(
                1, rows, WasteMm: Math.Max(0, 6000 - (2000 + kerfMm)), CommonCutCount: sharedCuts)),
            ImmutableArray<UnplacedPart>.Empty,
            Utilization: 0.33);

        return new PrototypeResult(
            new PrototypeRunSettings("best-fit", 6000, 0, 3, 0, "STEP", kerfMm),
            ImmutableArray.Create(Ready("A", quantity: 2)),
            ImmutableArray.Create(job),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);
    }

    private static string WriteAndRead(PrototypeResult result)
    {
        string directory = Path.Combine(Path.GetTempPath(), "argent-report-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            ReportWriter.Write(result, directory);
            return File.ReadAllText(Path.Combine(directory, "report.md"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
