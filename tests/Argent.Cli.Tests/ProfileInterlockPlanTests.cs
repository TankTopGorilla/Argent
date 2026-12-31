using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Argent.Application;
using Argent.Domain;
using Argent.Recognition.Isolation.Export;

namespace Argent.Cli.Tests;

/// <summary>
/// Non-common-cut profile interlock ("tuck"): two separately cut parts whose 3D ends nest, so
/// the spans are separated by <c>profileAdvance + gap + kerf</c> with a NEGATIVE advance and no
/// shared cut. The plan must carry the advance, the reader must verify it, the export must grant
/// exactly that overlap without naming a partner, and no report may call it a shared cut.
/// </summary>
public sealed class ProfileInterlockPlanTests : IDisposable
{
    private const double Gap = 3.0;
    private const double Kerf = 0.2;
    private const double Advance = -9.37;     // Ø32x2 identical saddle copes, P#2 rolled 90°
    private const double Length = 200.0;
    private const double TuckStart = Length + Advance + Gap + Kerf; // 193.83 → spans overlap 6.17 mm

    private static readonly string SourceP = Path.GetFullPath(Path.Combine("parts", "P.step"));
    private readonly List<string> _tempDirectories = new();

    public void Dispose()
    {
        foreach (string directory in _tempDirectories)
        {
            try
            {
                if (Directory.Exists(directory))
                    Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    // ---------------------------------------------------------------- PrototypeRunner contract

    [Theory]
    [InlineData(false, -9.37, -9.37)]   // separately cut interlock keeps its negative advance
    [InlineData(false, 4.5, 0.0)]       // positive non-shared advance stays 0 in the plan
    [InlineData(false, 0.0, 0.0)]
    [InlineData(false, -5e-7, 0.0)]     // numerical noise is not a tuck
    [InlineData(true, -40.0, -40.0)]    // shared cut: unchanged
    [InlineData(true, 2.5, 2.5)]        // shared cut: unchanged, even positive
    public void PlanProfileAdvance_follows_the_shared_and_tuck_contract(bool shared, double required, double expected)
    {
        Assert.Equal(expected, PrototypeRunner.PlanProfileAdvance(shared, required), 12);
    }

    [Fact]
    public void PlanProfileAdvance_never_emits_a_non_finite_non_shared_advance()
    {
        Assert.Equal(0.0, PrototypeRunner.PlanProfileAdvance(false, double.NaN));
        Assert.Equal(0.0, PrototypeRunner.PlanProfileAdvance(false, double.NegativeInfinity));
    }

    // ---------------------------------------------------------------- PlanDocument

    [Fact]
    public void PlanDocument_preserves_a_negative_non_shared_advance_and_export_grants_exactly_that_overlap()
    {
        string path = WritePlan(TuckPlacementsJson(TuckStart, Advance));

        ExportPlan plan = PlanDocument.Load(path);
        PlanStock stock = Assert.Single(Assert.Single(plan.Jobs).Stocks);
        Assert.Equal(0.0, stock.Placements[0].ProfileAdvanceMm);
        Assert.Equal(Advance, stock.Placements[1].ProfileAdvanceMm, 9);
        Assert.Null(stock.Placements[1].CommonCutPartnerId);
        Assert.Equal(90.0, stock.Placements[1].RollDegrees, 9);

        ExportRequest request = ExportService.BuildRequest(plan, Path.GetDirectoryName(path)!);
        ExportStockDto exportStock = Assert.Single(request.Stocks);
        Assert.Equal(0.0, exportStock.Items[0].AllowedOverlapBeforeMm);
        Assert.Equal(-Advance, exportStock.Items[1].AllowedOverlapBeforeMm, 9);
        Assert.Null(exportStock.Items[1].CommonCutPartnerId);
        Assert.Empty(ExportValidator.Validate(request));
    }

    [Fact]
    public void PlanDocument_clamps_the_first_placement_advance_to_zero()
    {
        string path = WritePlan(MinimalJson("""
            { "instanceId": "P#1", "definitionId": "P", "lengthMm": 200, "startMm": 0, "profileAdvanceMm": -9.37 }
            """));

        PlanStock stock = Assert.Single(Assert.Single(PlanDocument.Load(path).Jobs).Stocks);
        Assert.Equal(0.0, Assert.Single(stock.Placements).ProfileAdvanceMm);
    }

    [Fact]
    public void PlanDocument_rejects_a_positive_non_shared_advance()
    {
        string path = WritePlan(TuckPlacementsJson(Length + Gap + Kerf + 5, 4.0));

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => PlanDocument.Load(path));
        Assert.Contains("P#2", ex.Message);
        Assert.Contains("non-positive", ex.Message);
    }

    [Theory]
    [InlineData(-200.0)]   // == -previous.LengthMm
    [InlineData(-250.0)]   // deeper than either part
    public void PlanDocument_rejects_an_advance_at_or_beyond_minus_the_part_length(double advance)
    {
        double start = Length + advance + Gap + Kerf;
        string path = WritePlan(TuckPlacementsJson(Math.Max(0, start), advance));

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => PlanDocument.Load(path));
        Assert.Contains("P#2", ex.Message);
    }

    [Fact]
    public void PlanDocument_rejects_an_advance_deeper_than_the_current_part()
    {
        // Previous part is long, the tucked part is only 8 mm: an advance of -9.37 would swallow it.
        string path = WritePlan(MinimalJson(
            FormattableString.Invariant($$"""
            { "instanceId": "P#1", "definitionId": "P", "lengthMm": 200, "startMm": 0 },
            { "instanceId": "P#2", "definitionId": "P", "lengthMm": 8, "startMm": {{TuckStart}}, "profileAdvanceMm": {{Advance}} }
            """)));

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => PlanDocument.Load(path));
        Assert.Contains("deeper than its own length", ex.Message);
    }

    [Fact]
    public void PlanDocument_rejects_a_separation_below_advance_plus_gap_plus_kerf()
    {
        string path = WritePlan(TuckPlacementsJson(TuckStart - 0.5, Advance));

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => PlanDocument.Load(path));
        Assert.Contains("P#2", ex.Message);
        Assert.Contains("below the required", ex.Message);
    }

    [Fact]
    public void PlanDocument_rejects_a_spoofed_advance_whose_shared_partner_is_not_the_left_neighbour()
    {
        string path = WritePlan(MinimalJson(
            FormattableString.Invariant($$"""
            { "instanceId": "P#1", "definitionId": "P", "lengthMm": 200, "startMm": 0 },
            { "instanceId": "P#2", "definitionId": "P", "lengthMm": 200, "startMm": {{Length + Advance + Kerf}},
              "commonCutPartnerId": "GHOST#9", "profileAdvanceMm": {{Advance}} }
            """)));

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => PlanDocument.Load(path));
        Assert.Contains("GHOST#9", ex.Message);
    }

    [Fact]
    public void PlanDocument_still_loads_old_plans_without_an_advance_unchanged()
    {
        string path = WritePlan(MinimalJson(
            FormattableString.Invariant($$"""
            { "instanceId": "P#1", "definitionId": "P", "lengthMm": 200, "startMm": 0 },
            { "instanceId": "P#2", "definitionId": "P", "lengthMm": 200, "startMm": {{Length + Gap + Kerf}} }
            """)));

        PlanStock stock = Assert.Single(Assert.Single(PlanDocument.Load(path).Jobs).Stocks);
        Assert.All(stock.Placements, p => Assert.Equal(0.0, p.ProfileAdvanceMm));
        Assert.All(stock.Placements, p => Assert.Null(p.CommonCutPartnerId));

        ExportRequest request = ExportService.BuildRequest(PlanDocument.Load(path), Path.GetDirectoryName(path)!);
        Assert.All(Assert.Single(request.Stocks).Items, i => Assert.Equal(0.0, i.AllowedOverlapBeforeMm));
    }

    [Fact]
    public void ExportService_maps_allowed_overlap_for_shared_cut_and_tuck_alike_but_only_names_the_shared_partner()
    {
        // P#2 shares its cut with P#1 (advance -40); P#3 tucks into P#2 with two separate cuts.
        double sharedStart = Length - 40 + Kerf;
        double tuckStart = sharedStart + Length + Advance + Gap + Kerf;
        string path = WritePlan(MinimalJson(
            FormattableString.Invariant($$"""
            { "instanceId": "P#1", "definitionId": "P", "lengthMm": 200, "startMm": 0 },
            { "instanceId": "P#2", "definitionId": "P", "lengthMm": 200, "startMm": {{sharedStart}},
              "commonCutPartnerId": "P#1", "profileAdvanceMm": -40 },
            { "instanceId": "P#3", "definitionId": "P", "lengthMm": 200, "startMm": {{tuckStart}},
              "profileAdvanceMm": {{Advance}}, "rollDegrees": 90 }
            """)));

        ExportRequest request = ExportService.BuildRequest(PlanDocument.Load(path), Path.GetDirectoryName(path)!);
        ExportItemDto[] items = Assert.Single(request.Stocks).Items.ToArray();
        Assert.Equal(0.0, items[0].AllowedOverlapBeforeMm);
        Assert.Equal(40.0, items[1].AllowedOverlapBeforeMm, 9);
        Assert.Equal("P#1", items[1].CommonCutPartnerId);
        Assert.Equal(-Advance, items[2].AllowedOverlapBeforeMm, 9);
        Assert.Null(items[2].CommonCutPartnerId);
        Assert.Empty(ExportValidator.Validate(request));
    }

    // ---------------------------------------------------------------- reports

    [Fact]
    public void ReportWriter_round_trips_the_tuck_and_never_marks_it_shared()
    {
        PrototypeResult result = TuckResult();
        string directory = TempDirectory();

        ReportWriter.Write(result, directory);

        string json = File.ReadAllText(Path.Combine(directory, "plan.json"));
        using (JsonDocument document = JsonDocument.Parse(json))
        {
            JsonElement placements = document.RootElement.GetProperty("jobs")[0]
                .GetProperty("stocks")[0].GetProperty("placements");
            JsonElement tuck = placements[1];
            Assert.Equal(Advance, tuck.GetProperty("profileAdvanceMm").GetDouble(), 9);
            Assert.True(
                !tuck.TryGetProperty("commonCutPartnerId", out JsonElement partner)
                || partner.ValueKind == JsonValueKind.Null);
            Assert.Equal(90.0, tuck.GetProperty("rollDegrees").GetDouble(), 6);
        }

        string markdown = File.ReadAllText(Path.Combine(directory, "report.md"));
        string tuckRow = Assert.Single(markdown.Split('\n'), l => l.StartsWith("| 2 | P#2", StringComparison.Ordinal));
        Assert.Contains("rolled 90°", tuckRow);
        Assert.Contains("INTERLOCKED", tuckRow);
        Assert.Contains("interlocked tuck with P#1", tuckRow);
        Assert.Contains("nested 9.370 mm", tuckRow);
        Assert.DoesNotContain("shared", tuckRow, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("interlocked tucks **1**", markdown);
        Assert.DoesNotContain("shared cuts **", markdown);

        // The written plan is exactly what the export reader accepts.
        ExportPlan plan = PlanDocument.Load(Path.Combine(directory, "plan.json"));
        PlanPlacement loaded = Assert.Single(plan.Jobs).Stocks[0].Placements[1];
        Assert.Equal(Advance, loaded.ProfileAdvanceMm, 9);
        Assert.Null(loaded.CommonCutPartnerId);
    }

    [Fact]
    public void HtmlReportWriter_marks_the_tuck_distinctly_and_draws_non_overlapping_part_rects()
    {
        PrototypeResult result = TuckResult();
        string directory = TempDirectory();

        string htmlPath = HtmlReportWriter.Write(result, directory);
        string html = File.ReadAllText(File.Exists(htmlPath) ? htmlPath : Path.Combine(directory, "report.html"));

        string tbody = html[html.IndexOf("<tbody>", StringComparison.Ordinal)..html.IndexOf("</tbody>", StringComparison.Ordinal)];
        string tuckRow = Assert.Single(Regex.Matches(tbody, "<tr>.*?</tr>").Select(m => m.Value), r => r.Contains("<td>2</td>", StringComparison.Ordinal));
        Assert.Contains("tuck-badge", tuckRow);
        Assert.Contains("⟲ 90°", tuckRow);
        Assert.Contains("interlocked tuck with P#1", tuckRow);
        Assert.DoesNotContain("shared with", tuckRow);
        Assert.DoesNotContain("shared cuts 1", html);
        Assert.Contains("interlocked tucks", html);
        // The overlap is counted once: 2 × 200 − 9.37 = 390.63 mm of material, never negative.
        Assert.Contains("390.6 / 6000 mm used", html);

        // Part rects are finite and never paint over each other; the overlap has its own band.
        var parts = Regex.Matches(html, "<rect class=\"part[^\"]*\" x=\"([^\"]+)\" y=\"[^\"]+\" width=\"([^\"]+)\"")
            .Select(m => (X: double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture),
                          W: double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)))
            .ToArray();
        Assert.Equal(2, parts.Length);
        Assert.All(parts, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.W) && p.W > 0));
        Assert.True(parts[1].X >= parts[0].X + parts[0].W - 1e-3, $"part rects overlap: {parts[0]} vs {parts[1]}");

        Match band = Regex.Match(html, "<rect class=\"interlock tuck\" x=\"([^\"]+)\" y=\"[^\"]+\" width=\"([^\"]+)\"");
        Assert.True(band.Success, "interlock overlap band missing");
        double bandX = double.Parse(band.Groups[1].Value, CultureInfo.InvariantCulture);
        double bandW = double.Parse(band.Groups[2].Value, CultureInfo.InvariantCulture);
        Assert.True(double.IsFinite(bandX) && bandW > 0 && bandX + bandW <= 1000 + 1e-6);
    }

    [Fact]
    public void CsvReportWriter_names_the_tuck_with_its_roll_and_never_a_shared_partner()
    {
        PrototypeResult result = TuckResult();
        string directory = TempDirectory();

        string path = CsvReportWriter.WriteCutList(result, Path.Combine(directory, "cut-list.csv"));
        string[] lines = File.ReadAllLines(path, Encoding.UTF8);
        string tuckLine = Assert.Single(lines, l => l.Contains(",P#2,", StringComparison.Ordinal));
        Assert.Contains("Roll 90°", tuckLine);
        Assert.Contains("Interlocked tuck with P#1", tuckLine);
        Assert.DoesNotContain("shared", tuckLine, StringComparison.OrdinalIgnoreCase);

        string firstLine = Assert.Single(lines, l => l.Contains(",P#1,", StringComparison.Ordinal));
        Assert.DoesNotContain("Interlocked", firstLine);
    }

    [Fact]
    public void StockBarGeometry_clamps_overlapping_spans_and_reports_the_overlap_band()
    {
        var segments = StockBarGeometry.Build(
            new[] { ("P#1", 0.0, Length, false, false), ("P#2", TuckStart, Length, false, false) },
            stockLengthMm: 1000,
            viewWidth: 1000);

        Assert.Equal(0.0, segments[0].X, 9);
        Assert.Equal(Length, segments[0].Width, 9);
        Assert.False(segments[0].HasOverlapBefore);

        Assert.True(segments[1].HasOverlapBefore);
        Assert.Equal(TuckStart, segments[1].OverlapX, 9);
        Assert.Equal(Length - TuckStart, segments[1].OverlapWidth, 9);   // 6.17 mm of overlap
        Assert.Equal(Length, segments[1].X, 9);                          // drawn from P#1's end
        Assert.Equal(TuckStart, segments[1].Width, 9);                   // ends where its span ends (393.83)
        Assert.Equal(TuckStart, segments[1].StartMm, 9);                 // the label keeps the real station
    }

    [Fact]
    public void StockBarGeometry_leaves_non_overlapping_spans_unchanged()
    {
        var segments = StockBarGeometry.Build(
            new[] { ("A", 0.0, 300.0, false), ("B", 403.0, 497.0, true) },
            stockLengthMm: 1000,
            viewWidth: 1000);

        Assert.Equal(403.0, segments[1].X, 9);
        Assert.Equal(497.0, segments[1].Width, 9);
        Assert.False(segments[0].HasOverlapBefore);
        Assert.False(segments[1].HasOverlapBefore);
    }

    // ---------------------------------------------------------------- helpers

    private static PrototypeResult TuckResult()
    {
        var rows = ImmutableArray.Create(
            new PlacedRow("P#1", "P", Length, 0, null),
            new PlacedRow("P#2", "P", Length, TuckStart, null, ProfileAdvanceMm: Advance, RollDegrees: 90.0));

        double used = 2 * Length + Advance + Gap + Kerf;
        var job = new JobReport(
            "J-TUCK", "RoundTube 32x2",
            ImmutableArray.Create(new StockRow(1, rows, WasteMm: 6000 - used, CommonCutCount: 0, RemnantMm: 6000 - used, StockLengthMm: 6000)),
            ImmutableArray<UnplacedPart>.Empty,
            used / 6000.0);

        return new PrototypeResult(
            new PrototypeRunSettings("best-fit", 6000, 0, Gap, 0, "STEP", Kerf),
            ImmutableArray.Create(new DefinitionReport(
                "P", "P", SourceP, 2, Length, true,
                ImmutableArray<string>.Empty, ImmutableArray<string>.Empty)),
            ImmutableArray.Create(job),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);
    }

    private static string TuckPlacementsJson(double secondStart, double advance) => MinimalJson(
        FormattableString.Invariant($$"""
        { "instanceId": "P#1", "definitionId": "P", "lengthMm": 200, "startMm": 0 },
        { "instanceId": "P#2", "definitionId": "P", "lengthMm": 200, "startMm": {{secondStart}},
          "profileAdvanceMm": {{advance}}, "rollDegrees": 90 }
        """));

    private static string MinimalJson(string placements) => FormattableString.Invariant($$"""
        {
          "settings": { "strategy": "best-fit", "format": "STEP", "stockLengthMm": 6000, "interPartGapMm": {{Gap}}, "kerfMm": {{Kerf}} },
          "definitions": [
            { "id": "P", "name": "P", "quantity": 3, "placementReady": true, "sourcePath": {{JsonSerializer.Serialize(SourceP)}} }
          ],
          "jobs": [
            { "id": "J1", "stocks": [ { "index": 1, "placements": [ {{placements}} ] } ] }
          ]
        }
        """);

    private string TempDirectory()
    {
        string directory = Path.Combine(Path.GetTempPath(), "argent-tuck-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        _tempDirectories.Add(directory);
        return directory;
    }

    private string WritePlan(string json)
    {
        string path = Path.Combine(TempDirectory(), "plan.json");
        File.WriteAllText(path, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }
}
