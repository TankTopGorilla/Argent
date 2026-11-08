using System.Collections.Immutable;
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
        var stock = new StockRow(1, rows, WasteMm: 3997);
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
            new PrototypeRunSettings("best-fit", 6000, 0, 3, 0, "STEP"),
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
}
