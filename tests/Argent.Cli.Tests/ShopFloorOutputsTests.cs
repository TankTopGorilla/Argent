using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Argent.Application;
using Argent.Cli;
using Argent.Domain;

namespace Argent.Cli.Tests;

public class ShopFloorOutputsTests
{
    // =========================================================================
    // 1. CutAngleDisplayMode & EndCutDto.Describe(mode)
    // =========================================================================

    [Fact]
    public void EndCutDto_describe_modes_format_square_simple_complex_and_review_ends()
    {
        EndCutDto square = EndCutDto.From(new SquareEndCut());
        EndCutDto simple = EndCutDto.From(new SimpleEndCut(27.07));
        EndCutDto complex = EndCutDto.From(new ComplexEndCut(new[]
        {
            new CutFaceRegion(54.138, 537.84),
            new CutFaceRegion(35.862, 317.84),
        }));
        EndCutDto review = EndCutDto.From(new ReviewRequiredEndCut("vertex-fit residual"));

        // NormalVsAxis stays 100% identical to parameterless Describe().
        Assert.Equal(square.Describe(), square.Describe(CutAngleDisplayMode.NormalVsAxis));
        Assert.Equal(simple.Describe(), simple.Describe(CutAngleDisplayMode.NormalVsAxis));
        Assert.Equal(complex.Describe(), complex.Describe(CutAngleDisplayMode.NormalVsAxis));
        Assert.Equal(review.Describe(), review.Describe(CutAngleDisplayMode.NormalVsAxis));
        Assert.Equal("27.070°", simple.Describe(CutAngleDisplayMode.NormalVsAxis));

        // SawSetting = 90° - normal.
        Assert.Equal("90° (Square)", square.Describe(CutAngleDisplayMode.SawSetting));
        Assert.Equal("62.930°", simple.Describe(CutAngleDisplayMode.SawSetting));
        Assert.Equal("2 regions: 35.862° / 54.138°", complex.Describe(CutAngleDisplayMode.SawSetting));
        Assert.Equal("REVIEW: vertex-fit residual", review.Describe(CutAngleDisplayMode.SawSetting));

        // Both = normal (saw complement).
        Assert.Equal("Square (saw 90°)", square.Describe(CutAngleDisplayMode.Both));
        Assert.Equal("27.070° (saw 62.930°)", simple.Describe(CutAngleDisplayMode.Both));
        Assert.Equal(
            "2 regions: 54.138° (saw 35.862°) / 35.862° (saw 54.138°)",
            complex.Describe(CutAngleDisplayMode.Both));
        Assert.Equal("REVIEW: vertex-fit residual", review.Describe(CutAngleDisplayMode.Both));

        // Unknown / missing end always fails closed as REVIEW in every mode.
        Assert.StartsWith("REVIEW:", EndCutDto.Unknown.Describe(CutAngleDisplayMode.SawSetting), StringComparison.Ordinal);
        Assert.StartsWith("REVIEW:", EndCutDto.Unknown.Describe(CutAngleDisplayMode.Both), StringComparison.Ordinal);
    }

    // =========================================================================
    // 2. MaterialEstimator (areas, weights, net/remnant/scrap, PerKg vs PerMeter)
    // =========================================================================

    [Fact]
    public void MaterialEstimator_computes_exact_areas_from_dimensions_and_fallback_labels()
    {
        // 40x40x4 tube: 40*40 - 32*32 = 576 mm²
        double tubeFromDims = MaterialEstimator.ComputeCrossSectionAreaMm2(new TubeProfileDimensions(40m, 40m, 4m));
        Assert.True(MaterialEstimator.TryParseCrossSectionAreaMm2("RectangularTube 40x40x4", out double tubeFromLabel));
        Assert.Equal(576.0, tubeFromDims, 6);
        Assert.Equal(576.0, tubeFromLabel, 6);

        // Ø32x2 pipe: π * (16² - 14²) = 60π mm²
        double expectedPipe = Math.PI * (16.0 * 16.0 - 14.0 * 14.0);
        double pipeFromDims = MaterialEstimator.ComputeCrossSectionAreaMm2(new PipeProfileDimensions(32m, 2m));
        Assert.True(MaterialEstimator.TryParseCrossSectionAreaMm2("RoundPipe 32x2", out double pipeFromLabel));
        Assert.Equal(expectedPipe, pipeFromDims, 6);
        Assert.Equal(expectedPipe, pipeFromLabel, 6);

        // UNP channel 80x45x7.789w5.5: 2*45*7.789 + (80 - 2*7.789)*5.5 = 1055.331 mm²
        double expectedChannel = 2.0 * 45.0 * 7.789 + (80.0 - 2.0 * 7.789) * 5.5;
        double channelFromDims = MaterialEstimator.ComputeCrossSectionAreaMm2(
            new OpenProfileDimensions(80m, 45m, 5.5m, 7.789m, 6.07m, 76.355m));
        Assert.True(MaterialEstimator.TryParseCrossSectionAreaMm2("Channel 80x45x7.789w5.5", out double channelFromLabel));
        Assert.Equal(expectedChannel, channelFromDims, 6);
        Assert.Equal(expectedChannel, channelFromLabel, 6);

        // Angle 110x110x9: (110 + (110 - 9)) * 9 = 1899 mm²
        double expectedAngle = (110.0 + (110.0 - 9.0)) * 9.0;
        double angleFromDims = MaterialEstimator.ComputeCrossSectionAreaMm2(
            new OpenProfileDimensions(110m, 110m, null, 9m, 0m, 101m));
        Assert.True(MaterialEstimator.TryParseCrossSectionAreaMm2("Angle 110x110x9", out double angleFromLabel));
        Assert.Equal(expectedAngle, angleFromDims, 6);
        Assert.Equal(expectedAngle, angleFromLabel, 6);
    }

    [Fact]
    public void MaterialEstimator_calculates_s235_weight_net_remnant_scrap_and_per_kg_vs_per_meter_cost()
    {
        // Two 6000 mm bars of 40x40x4 tube (area = 576 mm² -> 4.5216 kg/m in S235 steel).
        // Stock 1: two 2000 mm parts (4000 mm net), 1500 mm reusable remnant -> 500 mm scrap (gap/kerf/etc).
        // Stock 2: one 5800 mm part (5800 mm net), 0 mm remnant (200 mm below threshold) -> 200 mm scrap.
        // Totals across 12 m purchased:
        //   Purchased = 12.0 m -> 54.2592 kg (single 6m bar = 27.1296 kg)
        //   Net       = 9.8 m  -> 44.31168 kg
        //   Remnant   = 1.5 m  -> 6.7824 kg
        //   Scrap     = 0.7 m  -> 3.16512 kg
        var stock1 = new StockRow(
            1,
            ImmutableArray.Create(
                new PlacedRow("P1#1", "P1", 2000, 0),
                new PlacedRow("P1#2", "P1", 2000, 2005)),
            WasteMm: 1500,
            CommonCutCount: 0,
            RemnantMm: 1500,
            StockLengthMm: 6000);
        var stock2 = new StockRow(
            2,
            ImmutableArray.Create(new PlacedRow("P2#1", "P2", 5800, 0)),
            WasteMm: 200,
            CommonCutCount: 0,
            RemnantMm: 0,
            StockLengthMm: 6000);

        var job = new JobReport(
            "J1",
            "RectangularTube 40x40x4",
            ImmutableArray.Create(stock1, stock2),
            ImmutableArray<UnplacedPart>.Empty,
            Utilization: 9800.0 / 12000.0,
            CrossSectionAreaMm2: 576.0);
        var result = new PrototypeResult(
            new PrototypeRunSettings("best-fit", 6000, 0, 3, 0, "STEP", 2),
            ImmutableArray<DefinitionReport>.Empty,
            ImmutableArray.Create(job),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        // Per-kg pricing: $2.50 / kg
        var perKgSpec = new MaterialSpec("s235", 7850.0, MaterialPricingMode.PerKg, UnitPrice: 2.50, CurrencySymbol: "$");
        MaterialEstimate perKg = MaterialEstimator.Estimate(result, perKgSpec);

        Assert.Single(perKg.PurchasingLines);
        PurchasingLine line = perKg.PurchasingLines[0];
        Assert.Equal("RectangularTube 40x40x4", line.CrossSection);
        Assert.Equal(6000.0, line.StockLengthMm, 6);
        Assert.Equal(2, line.BarCount);
        Assert.Equal(12.0, line.TotalLengthM, 6);
        Assert.Equal(27.1296, line.SingleBarWeightKg, 6);
        Assert.Equal(54.2592, line.TotalWeightKg, 6);
        Assert.Equal(54.2592 * 2.50, line.EstimatedCost, 6);

        Assert.Equal(12.0, perKg.TotalPurchasedLengthM, 6);
        Assert.Equal(54.2592, perKg.TotalPurchasedWeightKg, 6);
        Assert.Equal(9.8 * 4.5216, perKg.NetPartWeightKg, 6);
        Assert.Equal(1.5 * 4.5216, perKg.RemnantWeightKg, 6);
        Assert.Equal(0.7 * 4.5216, perKg.ScrapWeightKg, 6);
        Assert.Equal(
            perKg.TotalPurchasedWeightKg,
            perKg.NetPartWeightKg + perKg.RemnantWeightKg + perKg.ScrapWeightKg,
            6);
        Assert.Equal(54.2592 * 2.50, perKg.TotalCost, 6);
        Assert.Equal(0.7 * 4.5216 * 2.50, perKg.ScrapCost, 6);

        // Per-meter pricing: $10.00 / m
        var perMeterSpec = new MaterialSpec("s235", 7850.0, MaterialPricingMode.PerMeter, UnitPrice: 10.00, CurrencySymbol: "€");
        MaterialEstimate perMeter = MaterialEstimator.Estimate(result, perMeterSpec);

        Assert.Equal(12.0 * 10.00, perMeter.TotalCost, 6);
        Assert.Equal(12.0 * 10.00, perMeter.PurchasingLines[0].EstimatedCost, 6);
        Assert.Equal(0.7 * 10.00, perMeter.ScrapCost, 6);
    }

    [Fact]
    public void MaterialEstimator_groups_purchasing_lines_by_cross_section_and_stock_length()
    {
        var pipeJob = new JobReport(
            "J-PIPE",
            "RoundPipe 32x2",
            ImmutableArray.Create(
                new StockRow(1, ImmutableArray.Create(new PlacedRow("R#1", "R", 2500, 0)), 500, 0, 500, 3000),
                new StockRow(2, ImmutableArray.Create(new PlacedRow("R#2", "R", 5000, 0)), 1000, 0, 1000, 6000)),
            ImmutableArray<UnplacedPart>.Empty,
            0.8);
        var angleJob = new JobReport(
            "J-ANGLE",
            "Angle 110x110x9",
            ImmutableArray.Create(
                new StockRow(1, ImmutableArray.Create(new PlacedRow("L#1", "L", 4000, 0)), 2000, 0, 2000, 6000)),
            ImmutableArray<UnplacedPart>.Empty,
            0.66);

        var result = new PrototypeResult(
            new PrototypeRunSettings("best-fit", 6000, 0, 3, 0, "STEP", 0),
            ImmutableArray<DefinitionReport>.Empty,
            ImmutableArray.Create(pipeJob, angleJob),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        MaterialEstimate estimate = MaterialEstimator.Estimate(
            result, new MaterialSpec("al6061", 2700.0, MaterialPricingMode.PerKg, 4.0));

        Assert.Equal(3, estimate.PurchasingLines.Length);
        Assert.Equal("Angle 110x110x9", estimate.PurchasingLines[0].CrossSection);
        Assert.Equal(6000.0, estimate.PurchasingLines[0].StockLengthMm);
        Assert.Equal("RoundPipe 32x2", estimate.PurchasingLines[1].CrossSection);
        Assert.Equal(3000.0, estimate.PurchasingLines[1].StockLengthMm);
        Assert.Equal("RoundPipe 32x2", estimate.PurchasingLines[2].CrossSection);
        Assert.Equal(6000.0, estimate.PurchasingLines[2].StockLengthMm);

        // Verify fallback area parser produced non-zero aluminum weights for all lines.
        Assert.All(estimate.PurchasingLines, l => Assert.True(l.TotalWeightKg > 0));
    }

    [Fact]
    public void MaterialEstimator_presets_include_all_workshop_materials_and_per_job_densities()
    {
        Assert.Equal(7, MaterialEstimator.Presets.Length);
        Assert.Equal("S235 / Mild Steel", MaterialEstimator.FindPreset("s235").DisplayName);
        Assert.Equal(7850.0, MaterialEstimator.FindPreset("s355").DensityKgPerM3);
        Assert.Equal(7930.0, MaterialEstimator.FindPreset("ss304").DensityKgPerM3);
        Assert.Equal(8000.0, MaterialEstimator.FindPreset("ss316").DensityKgPerM3);
        Assert.Equal(2700.0, MaterialEstimator.FindPreset("al6061").DensityKgPerM3);
        Assert.Equal("Galvanized Steel", MaterialEstimator.FindPreset("galv").DisplayName);
        Assert.Equal("Custom", MaterialEstimator.FindPreset("custom").DisplayName);

        // Two jobs with identical cross-section area (576 mm²) and 1x6000mm bar, but distinct per-job materials:
        //   Job 1: s235 (7850 kg/m³) -> 0.000576 * 7850 * 6 = 27.1296 kg
        //   Job 2: al6061 (2700 kg/m³) -> 0.000576 * 2700 * 6 = 9.3312 kg
        var stock = new StockRow(1, ImmutableArray.Create(new PlacedRow("P#1", "P", 3000, 0)), 3000, 0, 3000, 6000);
        var steelJob = new JobReport(
            "J-STEEL", "RectangularTube 40x40x4", ImmutableArray.Create(stock),
            ImmutableArray<UnplacedPart>.Empty, 0.5, CrossSectionAreaMm2: 576.0, MaterialKey: "s235");
        var alumJob = new JobReport(
            "J-ALUM", "RectangularTube 40x40x4", ImmutableArray.Create(stock),
            ImmutableArray<UnplacedPart>.Empty, 0.5, CrossSectionAreaMm2: 576.0, MaterialKey: "al6061");

        var result = new PrototypeResult(
            new PrototypeRunSettings("best-fit", 6000, 0, 3, 0, "STEP", 0),
            ImmutableArray<DefinitionReport>.Empty,
            ImmutableArray.Create(steelJob, alumJob),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        MaterialEstimate estimate = MaterialEstimator.Estimate(
            result, new MaterialSpec("ss304", 7930.0, MaterialPricingMode.PerKg, 2.0));

        // Purchasing lines group by (CrossSection, MaterialDisplayName, StockLengthMm) -> 2 distinct lines!
        Assert.Equal(2, estimate.PurchasingLines.Length);
        PurchasingLine alumLine = estimate.PurchasingLines.Single(l => l.MaterialDisplayName == "6061 Aluminum");
        PurchasingLine steelLine = estimate.PurchasingLines.Single(l => l.MaterialDisplayName == "S235 / Mild Steel");

        Assert.Equal(9.3312, alumLine.TotalWeightKg, 4);
        Assert.Equal(27.1296, steelLine.TotalWeightKg, 4);
        Assert.Equal(9.3312 + 27.1296, estimate.TotalPurchasedWeightKg, 4);

        string dir = Directory.CreateTempSubdirectory("argent-mat-reports-").FullName;
        try
        {
            string htmlPath = HtmlReportWriter.Write(result, dir, CutAngleDisplayMode.NormalVsAxis, estimate);
            string html = File.ReadAllText(htmlPath);
            Assert.Contains("<th>Material</th>", html);
            Assert.Contains("<td>6061 Aluminum</td>", html);
            Assert.Contains("<td>S235 / Mild Steel</td>", html);

            string csvPath = CsvReportWriter.WritePurchasing(estimate, Path.Combine(dir, "purchasing.csv"));
            string csv = File.ReadAllText(csvPath, Encoding.UTF8);
            Assert.Contains("CrossSection,Material,StockLengthMm", csv);
            Assert.Contains("RectangularTube 40x40x4,6061 Aluminum,6000", csv);
            Assert.Contains("RectangularTube 40x40x4,S235 / Mild Steel,6000", csv);

            // Legacy hand-constructed PurchasingLine with null MaterialDisplayName omits Material column.
            var legacyEstimate = new MaterialEstimate(
                estimate.Spec,
                ImmutableArray.Create(new PurchasingLine("RectangularTube 40x40x4", 6000, 1, 6.0, 27.13, 27.13, 54.26)),
                6.0, 27.13, 20.0, 5.0, 2.13, 54.26, 4.26);
            string legacyCsvPath = CsvReportWriter.WritePurchasing(legacyEstimate, Path.Combine(dir, "legacy.csv"));
            string[] legacyLines = File.ReadAllLines(legacyCsvPath, Encoding.UTF8);
            Assert.Equal(
                "CrossSection,StockLengthMm,BarCount,TotalLengthM,SingleBarWeightKg,TotalWeightKg,EstimatedCost",
                legacyLines[0]);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // =========================================================================
    // 3. LabelsReportWriter
    // =========================================================================

    [Fact]
    public void LabelsReportWriter_emits_one_card_per_placed_instance_with_barcode_and_escapes_html()
    {
        // Deliberately supply placements out of X order to verify physical left-to-right cut sequence.
        var rows = ImmutableArray.Create(
            new PlacedRow("P2<bad>#1", "P2", 1250.5, 1003, CommonCutPartnerId: "P1#1",
                LeftEnd: EndCutDto.From(new SquareEndCut()),
                RightEnd: EndCutDto.From(new SimpleEndCut(27.07))),
            new PlacedRow("P1#1", "P1", 1000, 0, CommonCutPartnerId: null,
                LeftEnd: EndCutDto.From(new SimpleEndCut(45.0)),
                RightEnd: EndCutDto.From(new SquareEndCut())));

        var stock = new StockRow(1, rows, WasteMm: 3746.5, CommonCutCount: 1, RemnantMm: 3746.5, StockLengthMm: 6000);
        var job = new JobReport(
            "J1", "RectangularTube 40x40x4", ImmutableArray.Create(stock),
            ImmutableArray<UnplacedPart>.Empty, 2250.5 / 6000.0);
        var result = new PrototypeResult(
            new PrototypeRunSettings("best-fit", 6000, 0, 3, 0, "STEP", 0),
            ImmutableArray<DefinitionReport>.Empty,
            ImmutableArray.Create(job),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        string dir = Directory.CreateTempSubdirectory("argent-labels-").FullName;
        try
        {
            string path = LabelsReportWriter.Write(result, dir, CutAngleDisplayMode.Both);
            Assert.True(File.Exists(path));
            Assert.Equal("labels.html", Path.GetFileName(path));

            byte[] bytes = File.ReadAllBytes(path);
            Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);

            string html = File.ReadAllText(path);
            Assert.StartsWith("<!doctype html>", html, StringComparison.Ordinal);
            Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("@media print", html, StringComparison.Ordinal);

            int cardCount = Regex.Matches(html, "<article class=\"label\">").Count;
            Assert.Equal(2, cardCount);

            // Physical cut order: P1#1 (Cut #1/2) appears before P2<bad>#1 (Cut #2/2).
            int idxFirst = html.IndexOf("Cut #1/2", StringComparison.Ordinal);
            int idxSecond = html.IndexOf("Cut #2/2", StringComparison.Ordinal);
            Assert.True(idxFirst > 0 && idxSecond > idxFirst);
            Assert.Contains("Stock 1 · Cut #1/2", html);
            Assert.Contains("Stock 1 · Cut #2/2", html);
            Assert.Contains("RectangularTube 40x40x4", html);

            // Cut angles formatted in Both mode + SHARED CUT badge.
            Assert.Contains("45.000° (saw 45.000°)", html);
            Assert.Contains("27.070° (saw 62.930°)", html);
            Assert.Contains("Square (saw 90°)", html);
            Assert.Contains("SHARED CUT", html);
            Assert.Contains("1250.5 mm", html);
            Assert.Contains("1003–2253.5 mm", html);

            // Inline SVG barcodes present for every card.
            Assert.Equal(2, Regex.Matches(html, "<svg class=\"barcode\"").Count);
            Assert.Contains("<rect x=\"", html);

            // HTML escaping prevents injection.
            Assert.Contains("P2&lt;bad&gt;#1", html);
            Assert.DoesNotContain("P2<bad>#1", html);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void LabelsReportWriter_normalizes_turkish_and_punctuation_for_code39_barcodes()
    {
        Assert.Equal("SASE-CUBUK-IGNE-1", LabelsReportWriter.NormalizeCode39Payload("Şase_Çubuk_İğne#1"));
        Assert.Equal("ON-SOL-UST-2", LabelsReportWriter.NormalizeCode39Payload("Ön/Sol\\Üst#2").Replace('/', '-'));
        Assert.Equal("PART", LabelsReportWriter.NormalizeCode39Payload("###"));
    }

    [Fact]
    public void MaterialEstimator_and_HtmlReportWriter_account_for_negative_miter_overlap()
    {
        // Two 3015 mm mitered parts overlapping by -40 mm fit on a single 6000 mm bar:
        // Effective steel occupied = 3015 + 3015 - 40 = 5990 mm (< 6000 mm, never > 100%!).
        var rows = ImmutableArray.Create(
            new PlacedRow("M#1", "M", 3015, 0),
            new PlacedRow("M#2", "M", 3015, 2977.828, CommonCutPartnerId: "M#1", IsReversed: true, ProfileAdvanceMm: -40.0));
        var stock = new StockRow(1, rows, WasteMm: 7.172, CommonCutCount: 1, RemnantMm: 0, StockLengthMm: 6000);
        var job = new JobReport(
            "J-MITER", "RectangularTube 40x40x4", ImmutableArray.Create(stock),
            ImmutableArray<UnplacedPart>.Empty, 5992.828 / 6000.0, CrossSectionAreaMm2: 576.0);
        var result = new PrototypeResult(
            new PrototypeRunSettings("best-fit", 6000, 0, 3, 0, "STEP", 2),
            ImmutableArray<DefinitionReport>.Empty,
            ImmutableArray.Create(job),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        MaterialEstimate estimate = MaterialEstimator.Estimate(
            result, new MaterialSpec("s235", 7850, MaterialPricingMode.PerKg, 1.0, "$"));
        Assert.True(estimate.NetPartWeightKg < estimate.TotalPurchasedWeightKg);
        Assert.True(estimate.ScrapWeightKg > 0);

        string dir = Directory.CreateTempSubdirectory("argent-miter-util-").FullName;
        try
        {
            string htmlPath = HtmlReportWriter.Write(result, dir);
            string html = File.ReadAllText(htmlPath);
            // Utilization must be ~99.8 %, never > 100.0 %.
            Assert.Contains("99.8 %", html);
            Assert.DoesNotContain("100.5 %", html);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // =========================================================================
    // 4. CsvReportWriter (cutlist.csv & purchasing.csv)
    // =========================================================================

    [Fact]
    public void CsvReportWriter_emits_utf8_bom_escaped_cutlist_and_purchasing_csvs()
    {
        var rows = ImmutableArray.Create(
            new PlacedRow("Part, \"A\"#1", "Part, \"A\"", 1500.25, 10, CommonCutPartnerId: null,
                LeftEnd: EndCutDto.From(new SquareEndCut()),
                RightEnd: EndCutDto.From(new SimpleEndCut(27.07))),
            new PlacedRow("PartB#1", "PartB", 2000.0, 1513.25, CommonCutPartnerId: "Part, \"A\"#1",
                LeftEnd: EndCutDto.From(new SimpleEndCut(27.07)),
                RightEnd: EndCutDto.From(new SquareEndCut())));

        var stock = new StockRow(1, rows, WasteMm: 2486.75, CommonCutCount: 1, RemnantMm: 2486.75, StockLengthMm: 6000);
        var job = new JobReport(
            "J1", "RectangularTube 40x40x4", ImmutableArray.Create(stock),
            ImmutableArray<UnplacedPart>.Empty, 3500.25 / 6000.0, CrossSectionAreaMm2: 576.0);
        var result = new PrototypeResult(
            new PrototypeRunSettings("best-fit", 6000, 10, 3, 0, "STEP", 0),
            ImmutableArray<DefinitionReport>.Empty,
            ImmutableArray.Create(job),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        MaterialEstimate estimate = MaterialEstimator.Estimate(
            result, new MaterialSpec("s235", 7850.0, MaterialPricingMode.PerKg, 2.0));

        string dir = Directory.CreateTempSubdirectory("argent-csv-").FullName;
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("tr-TR");
            (string cutListPath, string? purchasingPath) = CsvReportWriter.WriteAll(
                result, dir, CutAngleDisplayMode.SawSetting, estimate);

            Assert.True(File.Exists(cutListPath));
            Assert.NotNull(purchasingPath);
            Assert.True(File.Exists(purchasingPath!));

            // Both files carry UTF-8 BOM for Excel.
            byte[] cutBytes = File.ReadAllBytes(cutListPath);
            Assert.True(cutBytes.Length >= 3 && cutBytes[0] == 0xEF && cutBytes[1] == 0xBB && cutBytes[2] == 0xBF);
            byte[] purchBytes = File.ReadAllBytes(purchasingPath!);
            Assert.True(purchBytes.Length >= 3 && purchBytes[0] == 0xEF && purchBytes[1] == 0xBB && purchBytes[2] == 0xBF);

            string[] cutLines = File.ReadAllLines(cutListPath, Encoding.UTF8);
            Assert.Equal(3, cutLines.Length);
            Assert.Equal(
                "Job,CrossSection,Stock,StockLengthMm,Seq,InstanceId,PartId,LengthMm,StartMm,EndMm,LeftCut,RightCut,SharedCutWith,StockRemnantMm,StockWasteMm",
                cutLines[0]);
            Assert.Equal(
                "J1,RectangularTube 40x40x4,1,6000,1,\"Part, \"\"A\"\"#1\",\"Part, \"\"A\"\"\",1500.250,10.000,1510.250,90° (Square),62.930°,,2486.750,0.000",
                cutLines[1]);
            Assert.Equal(
                "J1,RectangularTube 40x40x4,1,6000,2,PartB#1,PartB,2000.000,1513.250,3513.250,62.930°,90° (Square),\"Part, \"\"A\"\"#1\",2486.750,0.000",
                cutLines[2]);

            string[] purchLines = File.ReadAllLines(purchasingPath!, Encoding.UTF8);
            Assert.Equal(2, purchLines.Length);
            Assert.Equal(
                "CrossSection,Material,StockLengthMm,BarCount,TotalLengthM,SingleBarWeightKg,TotalWeightKg,EstimatedCost",
                purchLines[0]);
            Assert.Equal(
                "RectangularTube 40x40x4,S235 / Mild Steel,6000,1,6.000,27.130,27.130,54.26",
                purchLines[1]);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
            Directory.Delete(dir, recursive: true);
        }
    }

    // =========================================================================
    // 5. HtmlReportWriter with CutAngleDisplayMode.Both + MaterialEstimate
    // =========================================================================

    [Fact]
    public void HtmlReportWriter_with_both_angles_and_material_estimate_renders_saw_angles_and_purchasing_table()
    {
        var rows = ImmutableArray.Create(
            new PlacedRow("P1#1", "P1", 2000, 0, null,
                LeftEnd: EndCutDto.From(new SquareEndCut()),
                RightEnd: EndCutDto.From(new SimpleEndCut(27.07))));
        var stock = new StockRow(1, rows, WasteMm: 4000, CommonCutCount: 0, RemnantMm: 4000, StockLengthMm: 6000);
        var job = new JobReport(
            "J1", "RectangularTube 40x40x4", ImmutableArray.Create(stock),
            ImmutableArray<UnplacedPart>.Empty, 2000.0 / 6000.0, CrossSectionAreaMm2: 576.0);
        var result = new PrototypeResult(
            new PrototypeRunSettings("best-fit", 6000, 0, 3, 0, "STEP", 0),
            ImmutableArray<DefinitionReport>.Empty,
            ImmutableArray.Create(job),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        MaterialEstimate estimate = MaterialEstimator.Estimate(
            result, new MaterialSpec("s235", 7850.0, MaterialPricingMode.PerKg, 3.0, "$"));

        string dir = Directory.CreateTempSubdirectory("argent-html-phase5-").FullName;
        try
        {
            string path = HtmlReportWriter.Write(result, dir, CutAngleDisplayMode.Both, estimate);
            string html = File.ReadAllText(path);

            Assert.Contains("Square (saw 90°)", html);
            Assert.Contains("27.070° (saw 62.930°)", html);
            Assert.Contains("Material &amp; Purchasing Summary", html);
            Assert.Contains("S235 / Mild Steel", html);
            Assert.Contains("<table class=\"cuts purchasing\">", html);
            Assert.Contains("27.130", html);
            Assert.Contains("$81.39", html);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Reversed_placements_show_flipped_badge_in_html_labels_and_csv_outputs()
    {
        var rows = ImmutableArray.Create(
            new PlacedRow("M#1", "M", 500, 0, null,
                LeftEnd: EndCutDto.From(new SimpleEndCut(45.0)),
                RightEnd: EndCutDto.From(new SimpleEndCut(45.0))),
            new PlacedRow("M#2", "M", 500, 462.828, "M#1",
                LeftEnd: EndCutDto.From(new SimpleEndCut(45.0)),
                RightEnd: EndCutDto.From(new SimpleEndCut(45.0)),
                IsReversed: true,
                ProfileAdvanceMm: -40.0));
        var stock = new StockRow(1, rows, WasteMm: 5037.172, CommonCutCount: 1, RemnantMm: 5037.172, StockLengthMm: 6000);
        var job = new JobReport(
            "J-MITER", "RectangularTube 40x40x4", ImmutableArray.Create(stock),
            ImmutableArray<UnplacedPart>.Empty, 962.828 / 6000.0, CrossSectionAreaMm2: 576.0);
        var result = new PrototypeResult(
            new PrototypeRunSettings("ffd", 6000, 0, 3, 0, "STEP", 2),
            ImmutableArray<DefinitionReport>.Empty,
            ImmutableArray.Create(job),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        string dir = Directory.CreateTempSubdirectory("argent-flipped-reports-").FullName;
        try
        {
            string htmlPath = HtmlReportWriter.Write(result, dir);
            string html = File.ReadAllText(htmlPath);
            Assert.Contains("↻ Flipped 180°", html);

            string labelsPath = LabelsReportWriter.Write(result, dir);
            string labels = File.ReadAllText(labelsPath);
            Assert.Contains("↻ FLIPPED 180°", labels);

            string csvPath = CsvReportWriter.WriteCutList(result, Path.Combine(dir, "cutlist.csv"));
            string csv = File.ReadAllText(csvPath);
            Assert.Contains("M#1 (flipped 180°)", csv);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // =========================================================================
    // 6. AppSettings persistence + CLI --angles flag
    // =========================================================================

    [Fact]
    public void AppSettings_persists_angle_display_and_material_settings_with_safe_enum_converters()
    {
        string dir = Directory.CreateTempSubdirectory("argent-settings-p5-").FullName;
        string path = Path.Combine(dir, "settings.json");
        try
        {
            var settings = new AppSettings(
                PartsDirectory: @"C:\parts",
                CutAngleDisplay: CutAngleDisplayMode.Both,
                MaterialKey: "ss304",
                MaterialDensityKgPerM3: 7930,
                PricingMode: MaterialPricingMode.PerMeter,
                MaterialUnitPrice: 14.75,
                CurrencySymbol: "€");

            AppSettingsStore.SaveTo(path, settings);
            AppSettings loaded = AppSettingsStore.LoadFrom(path);

            Assert.Equal(settings, loaded);
            Assert.Equal(settings.GetHashCode(), loaded.GetHashCode());
            Assert.Equal(CutAngleDisplayMode.Both, loaded.CutAngleDisplay);
            Assert.Equal("ss304", loaded.MaterialKey);
            Assert.Equal(7930, loaded.MaterialDensityKgPerM3);
            Assert.Equal(MaterialPricingMode.PerMeter, loaded.PricingMode);
            Assert.Equal(14.75, loaded.MaterialUnitPrice);
            Assert.Equal("€", loaded.CurrencySymbol);

            // Hand-edited JSON with kebab/int/null enum values loads cleanly.
            File.WriteAllText(
                path,
                """
                {
                  "stockLengthMm": 6500,
                  "cutAngleDisplay": "saw",
                  "pricingMode": 1,
                  "materialKey": null,
                  "currencySymbol": null
                }
                """);
            AppSettings handEdited = AppSettingsStore.LoadFrom(path);
            Assert.Equal(6500, handEdited.StockLengthMm);
            Assert.Equal(CutAngleDisplayMode.SawSetting, handEdited.CutAngleDisplay);
            Assert.Equal(MaterialPricingMode.PerMeter, handEdited.PricingMode);
            Assert.Equal("s235", handEdited.MaterialKey);
            Assert.Equal("$", handEdited.CurrencySymbol);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData("normal", CutAngleDisplayMode.NormalVsAxis)]
    [InlineData("saw", CutAngleDisplayMode.SawSetting)]
    [InlineData("both", CutAngleDisplayMode.Both)]
    public void Cli_parses_angles_flag_and_defaults_to_normal(string raw, CutAngleDisplayMode expected)
    {
        string dir = Directory.CreateTempSubdirectory("argent-cli-angles-").FullName;
        try
        {
            PrototypeOptions parsed = Program.ParseNest(new[] { "--parts", dir, "--angles", raw });
            Assert.Equal(expected, parsed.CutAngleDisplay);

            PrototypeOptions defaultOpts = Program.ParseNest(new[] { "--parts", dir });
            Assert.Equal(CutAngleDisplayMode.NormalVsAxis, defaultOpts.CutAngleDisplay);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Cli_rejects_invalid_angles_flag()
    {
        string dir = Directory.CreateTempSubdirectory("argent-cli-angles-bad-").FullName;
        try
        {
            ArgumentException ex = Assert.Throws<ArgumentException>(
                () => Program.ParseNest(new[] { "--parts", dir, "--angles", "radians" }));
            Assert.Contains("--angles", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
