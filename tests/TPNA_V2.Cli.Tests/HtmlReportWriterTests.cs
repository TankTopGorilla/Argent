using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using TPNA_V2.Application;
using TPNA_V2.Cli;
using TPNA_V2.Domain;

namespace TPNA_V2.Cli.Tests;

public class HtmlReportWriterTests
{
    // The brief's fixture: one 1000 mm stock, parts 100–400 and 403–900 (a 3 mm inter-part gap).
    private static readonly ImmutableArray<PlacedRow> TwoPlacements = ImmutableArray.Create(
        new PlacedRow("A#1", "A", 300, 100),
        new PlacedRow("A#2", "A", 497, 403));

    [Fact]
    public void Write_creates_a_standalone_utf8_file_without_a_bom()
    {
        WithReport(Build(), (path, html) =>
        {
            Assert.True(File.Exists(path));
            Assert.Equal("report.html", Path.GetFileName(path));

            byte[] bytes = File.ReadAllBytes(path);
            Assert.False(
                bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF,
                "report.html must be UTF-8 without a BOM");

            Assert.StartsWith("<!doctype html>", html, StringComparison.Ordinal);
            Assert.DoesNotContain("\r\n", html);
            Assert.Contains("<svg", html);
            Assert.DoesNotContain("<script", html);
        });
    }

    [Fact]
    public void Part_rects_are_scaled_to_the_stock_length()
    {
        WithReport(Build(), (_, html) =>
        {
            MatchCollection rects = Regex.Matches(
                html, "<rect class=\"part[^\"]*\" x=\"([^\"]+)\"[^>]*width=\"([^\"]+)\"");

            Assert.Equal(2, rects.Count);
            double[] x = rects.Select(m => Parse(m.Groups[1].Value)).ToArray();
            double[] width = rects.Select(m => Parse(m.Groups[2].Value)).ToArray();

            Assert.InRange(x[0], 99.5, 100.5);
            Assert.InRange(width[0], 299.5, 300.5);
            Assert.InRange(x[1], 402.5, 403.5);
            Assert.InRange(width[1], 496.5, 497.5);
        });
    }

    [Fact]
    public void Blocked_definitions_appear_in_the_attention_section_with_their_reason()
    {
        var blocked = ImmutableArray.Create(new BlockedDefinition(
            "BLK", "Blocked bracket", 2,
            "grouping: AmbiguousToleranceChain — not pairwise\ncompatible"));

        WithReport(Build(blocked: blocked), (_, html) =>
        {
            int start = html.IndexOf("class=\"attention\"", StringComparison.Ordinal);
            Assert.True(start >= 0, "the attention section is missing");

            string section = html[start..];
            Assert.Contains("BLK", section);
            Assert.Contains("AmbiguousToleranceChain", section);

            // A worker reason may span lines; it must be folded with <br>, not left raw.
            Assert.Contains("not pairwise<br>compatible", section);
        });
    }

    [Fact]
    public void Definition_ids_are_html_escaped()
    {
        const string Hostile = "<script>alert(1)</script>";
        var rows = ImmutableArray.Create(new PlacedRow(Hostile + "#1", Hostile, 300, 0));

        WithReport(Build(placements: rows), (_, html) =>
        {
            Assert.Contains("&lt;script&gt;", html);
            Assert.DoesNotContain("<script>", html);
            Assert.DoesNotContain("</script>", html);
        });
    }

    [Fact]
    public void Numbers_stay_invariant_under_turkish_culture()
    {
        // 975 of 1000 mm is 97.5 %: under tr-TR a culture-sensitive formatter would emit "97,5".
        var rows = ImmutableArray.Create(new PlacedRow("A#1", "A", 975, 0));

        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("tr-TR");

            WithReport(Build(placements: rows), (_, html) =>
            {
                Assert.Contains("97.5", html);
                Assert.DoesNotContain("97,5", html);
            });
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void Each_stock_shows_its_cut_schedule_as_html_text()
    {
        var rows = ImmutableArray.Create(
            new PlacedRow("P1#1", "P1", 3460, 0, null,
                LeftEnd: EndCutDto.From(new SquareEndCut()),
                RightEnd: EndCutDto.From(new SimpleEndCut(35.862))),
            new PlacedRow("P1#2", "P1", 3460, 3460, "P1#1",
                LeftEnd: EndCutDto.From(new ReviewRequiredEndCut("no fit <script>")),
                RightEnd: EndCutDto.From(new SquareEndCut())));

        var stock = new StockRow(1, rows, WasteMm: 5080, CommonCutCount: 1);
        var job = new JobReport(
            "J1", "RectangularTube 60x40x3.2", ImmutableArray.Create(stock),
            ImmutableArray<UnplacedPart>.Empty, 6920.0 / 12000.0);
        var result = new PrototypeResult(
            new PrototypeRunSettings("best-fit", 12000, 0, 3, 0, "STEP", 0),
            ImmutableArray<DefinitionReport>.Empty,
            ImmutableArray.Create(job),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        WithReport(result, (_, html) =>
        {
            Assert.Contains("<table class=\"cuts\">", html);
            Assert.Contains("normal-vs-axis", html);
            Assert.Contains("35.862°", html);
            Assert.Contains("REVIEW: no fit &lt;script&gt;", html);
            Assert.Contains("shared with P1#1", html);
            Assert.Contains("Remnant at the right-hand end", html);
            Assert.Contains("<b>5080.000 mm</b>", html);
            Assert.DoesNotContain("<script", html);
        });
    }

    /// <summary>
    /// PART B for the HTML deliverable: the convention lives in the ONE <c>.convention</c> paragraph
    /// at the top of the plan, not on every cut cell. Measured on the real U fixture before the fix:
    /// 25 occurrences in one report.html (the paragraph plus both cells of all 12 non-square ends).
    /// </summary>
    [Fact]
    public void The_html_cut_schedule_states_the_angle_convention_once_and_never_per_row()
    {
        var rows = ImmutableArray.Create(
            new PlacedRow("P1#1", "P1", 860, 0, null,
                LeftEnd: EndCutDto.From(new SimpleEndCut(30.0)),
                RightEnd: EndCutDto.From(new SimpleEndCut(30.0))),
            new PlacedRow("P2#1", "P2", 890, 863, null,
                LeftEnd: EndCutDto.From(new SimpleEndCut(45.0)),
                RightEnd: EndCutDto.From(new SimpleEndCut(45.0))));

        var stock = new StockRow(1, rows, WasteMm: 10250, CommonCutCount: 0);
        var job = new JobReport(
            "J1", "Channel 80x45x7.789w5.5", ImmutableArray.Create(stock),
            ImmutableArray<UnplacedPart>.Empty, 1750.0 / 12000.0);
        var result = new PrototypeResult(
            new PrototypeRunSettings("best-fit", 12000, 0, 3, 0, "STEP", 0),
            ImmutableArray<DefinitionReport>.Empty,
            ImmutableArray.Create(job),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        WithReport(result, (_, html) =>
        {
            // Stated once, by the convention paragraph.
            Assert.Equal(1, CountOccurrences(html, "normal-vs-axis"));
            Assert.Contains("<p class=\"convention\">", html);
            Assert.Contains("saw = 90° - normal", html);

            // The measured degrees survive on the cells.
            Assert.Contains("30.000°", html);
            Assert.Contains("45.000°", html);

            // Cells are the bare operator vocabulary.
            Assert.Contains("<td>30.000°</td>", html);
            Assert.Contains("<td>45.000°</td>", html);
        });
    }

    [Fact]
    public void Overall_utilization_sums_per_stock_lengths_on_a_mixed_length_rack()
    {
        // One 3000 mm bar with 2700 mm placed + one 6000 mm bar with 4500 mm placed:
        // used = 7200 mm, true capacity = 3000 + 6000 = 9000 mm -> 80.0 %.
        // Using settings.StockLengthMm (6000) * 2 = 12000 mm would wrongly report 60.0 %.
        var stock1 = new StockRow(
            1,
            ImmutableArray.Create(new PlacedRow("A#1", "A", 2700, 0)),
            WasteMm: 300,
            CommonCutCount: 0,
            RemnantMm: 300,
            StockLengthMm: 3000);
        var stock2 = new StockRow(
            2,
            ImmutableArray.Create(new PlacedRow("B#1", "B", 4500, 0)),
            WasteMm: 1500,
            CommonCutCount: 0,
            RemnantMm: 1500,
            StockLengthMm: 6000);

        var job = new JobReport(
            "J1",
            "RectangularTube 40x40x4",
            ImmutableArray.Create(stock1, stock2),
            ImmutableArray<UnplacedPart>.Empty,
            Utilization: 7200.0 / 9000.0);

        var result = new PrototypeResult(
            new PrototypeRunSettings("best-fit", 6000, 0, 3, 0, "STEP", 0),
            ImmutableArray<DefinitionReport>.Empty,
            ImmutableArray.Create(job),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        WithReport(result, (_, html) =>
        {
            Assert.Contains("<li>utilization: <b>80.0 %</b></li>", html);
            Assert.DoesNotContain("<li>utilization: <b>60.0 %</b></li>", html);
        });
    }

    [Fact]
    public void Head_trim_renders_zone_legend_and_adjusted_usable_length_only_when_positive()
    {
        WithReport(Build(), (_, htmlNoTrim) =>
        {
            Assert.DoesNotContain("zone head-trim", htmlNoTrim);
            Assert.DoesNotContain("swatch head-trim", htmlNoTrim);
            Assert.DoesNotContain("head trim:", htmlNoTrim);
        });

        // 1000 mm bar, start gap 20, head trim 28 + kerf 2 = 30 -> effective start 50, usable 950.
        var rows = ImmutableArray.Create(new PlacedRow("A#1", "A", 450, 50));
        var stock = new StockRow(1, rows, WasteMm: 500, CommonCutCount: 0, RemnantMm: 500, StockLengthMm: 1000);
        var result = new PrototypeResult(
            new PrototypeRunSettings("best-fit", 1000, StartGapMm: 20, InterPartGapMm: 3, RightClampDeadzoneMm: 0, "STEP", KerfMm: 2, HeadTrimMm: 28),
            ImmutableArray<DefinitionReport>.Empty,
            ImmutableArray.Create(new JobReport("J1", "RectangularTube 40x40x4", ImmutableArray.Create(stock), ImmutableArray<UnplacedPart>.Empty, 450.0 / 950.0)),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        WithReport(result, (_, htmlTrim) =>
        {
            Assert.Contains("head trim: 28 mm (30 mm with kerf)", htmlTrim);
            Assert.Contains("swatch head-trim", htmlTrim);
            Assert.Contains("<rect class=\"zone head-trim\" x=\"20\" y=\"8\" width=\"30\"", htmlTrim);
            Assert.Contains("(950.000 mm usable - 450.000 mm used)", htmlTrim);
        });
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

    private static PrototypeResult Build(
        ImmutableArray<PlacedRow>? placements = null,
        ImmutableArray<BlockedDefinition>? blocked = null,
        ImmutableArray<DefinitionReport>? definitions = null,
        ImmutableArray<UnplacedPart>? unplaced = null)
    {
        ImmutableArray<PlacedRow> rows = placements ?? TwoPlacements;
        double placed = rows.Sum(p => p.LengthMm);

        var stock = new StockRow(1, rows, WasteMm: Math.Max(0, 1000 - placed), CommonCutCount: 0);
        var job = new JobReport(
            "J1",
            "RectangularTube 40x40x4",
            ImmutableArray.Create(stock),
            unplaced ?? ImmutableArray<UnplacedPart>.Empty,
            Utilization: placed / 1000);

        var definition = new DefinitionReport(
            "A", "A", Path.GetFullPath(Path.Combine("parts", "A.step")), rows.Length, 300, true,
            ImmutableArray<string>.Empty, ImmutableArray<string>.Empty);

        return new PrototypeResult(
            new PrototypeRunSettings("best-fit", 1000, 0, 3, 0, "STEP", 0),
            definitions ?? ImmutableArray.Create(definition),
            ImmutableArray.Create(job),
            blocked ?? ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);
    }

    private static void WithReport(PrototypeResult result, Action<string, string> assertions)
    {
        string directory = Path.Combine(Path.GetTempPath(), "tpna-html-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string path = HtmlReportWriter.Write(result, directory);
            assertions(path, File.ReadAllText(path));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static double Parse(string value) => double.Parse(value, CultureInfo.InvariantCulture);
}
