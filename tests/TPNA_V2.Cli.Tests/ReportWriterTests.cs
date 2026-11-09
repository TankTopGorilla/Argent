using System.Collections.Immutable;
using TPNA_V2.Application;
using TPNA_V2.Cli;
using TPNA_V2.Domain;

namespace TPNA_V2.Cli.Tests;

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
            "A", "A", Path.GetFullPath(Path.Combine("parts", "A.step")), 2, 1000, 1000, true,
            ImmutableArray<string>.Empty, ImmutableArray<string>.Empty);
        var blocked = ImmutableArray.Create(
            new BlockedDefinition("C", "C", 3, "grouping: AmbiguousToleranceChain — not pairwise compatible"));
        var result = new PrototypeResult(
            new PrototypeRunSettings("best-fit", 6000, 0, 3, 0, "STEP", 0),
            ImmutableArray.Create(definition),
            ImmutableArray.Create(job),
            blocked,
            ImmutableArray.Create("end-cut compatibility is not modelled"));

        string directory = Path.Combine(Path.GetTempPath(), "tpna-report-" + Guid.NewGuid().ToString("N"));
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
            "C", "C", Path.GetFullPath(Path.Combine("parts", "C.step")), 3, null, 900, false,
            ImmutableArray.Create("binding: length mismatch — measured 1000 vs cutting list 900"),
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
        Assert.Contains("- **C** × 3 — binding: length mismatch — measured 1000 vs cutting list 900", markdown);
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
            "D", "D", Path.GetFullPath(Path.Combine("parts", "D.step")), 1, null, 900, false,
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

        string directory = Path.Combine(Path.GetTempPath(), "tpna-report-" + Guid.NewGuid().ToString("N"));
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
        new(id, id, Path.GetFullPath(Path.Combine("parts", id + ".step")), quantity, 1000, 1000, true,
            ImmutableArray<string>.Empty, ImmutableArray<string>.Empty);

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
        string directory = Path.Combine(Path.GetTempPath(), "tpna-report-" + Guid.NewGuid().ToString("N"));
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
