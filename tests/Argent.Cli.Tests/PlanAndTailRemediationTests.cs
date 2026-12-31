using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Argent.Application;
using Argent.Domain;

namespace Argent.Cli.Tests;

/// <summary>
/// Regression tests for Cluster D remediation:
/// <list type="bullet">
///   <item><see cref="PlanDocument.Load"/> rejecting shared-cut length-swallow, non-placement-ready definitions on a stock, and duplicate job IDs.</item>
///   <item><see cref="PrototypeRunner.PlanProfileAdvance(bool, double, double, double)"/> and <see cref="PrototypeRunner.ToReport"/> suppressing phantom tucks across wide intermediate tail gaps across reports and <see cref="MaterialEstimator"/>.</item>
///   <item><see cref="HtmlReportWriter"/> omitting <c>.interlock</c> SVG bands on shared-miter-only bars (0 tucks).</item>
/// </list>
/// </summary>
[Collection("RecognitionCache")]
public sealed class PlanAndTailRemediationTests : IDisposable
{
    private static readonly string SourceA = Path.GetFullPath(Path.Combine("parts", "TubeA.step"));
    private readonly List<string> _tempDirs = new();

    public void Dispose()
    {
        foreach (string dir in _tempDirs)
        {
            try
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private string NewTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "argent-remed-d-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _tempDirs.Add(dir);
        return dir;
    }

    private string WritePlan(string json)
    {
        string path = Path.Combine(NewTempDir(), "plan.json");
        File.WriteAllText(path, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    // ---------------------------------------------------------------- PlanDocument remediations

    [Theory]
    [InlineData(-500.0, 500.0, 500.0)] // equals -previous.LengthMm and -current.LengthMm
    [InlineData(-550.0, 500.0, 500.0)] // swallows both parts
    [InlineData(-200.0, 500.0, 150.0)] // swallows current part
    [InlineData(-200.0, 150.0, 500.0)] // swallows previous part
    public void PlanDocument_rejects_shared_cut_profileAdvance_that_swallows_either_part(
        double advance, double prevLen, double currLen)
    {
        double secondStart = Math.Max(0, prevLen + advance + 2.0);
        string path = WritePlan(FormattableString.Invariant($$"""
        {
          "settings": { "strategy": "best-fit", "format": "STEP", "stockLengthMm": 6000, "interPartGapMm": 3, "kerfMm": 2 },
          "definitions": [
            { "id": "A", "name": "A", "quantity": 2, "placementReady": true, "sourcePath": {{JsonSerializer.Serialize(SourceA)}} }
          ],
          "jobs": [
            {
              "id": "J1",
              "stocks": [
                {
                  "index": 1,
                  "placements": [
                    { "instanceId": "A#1", "definitionId": "A", "lengthMm": {{prevLen}}, "startMm": 0 },
                    { "instanceId": "A#2", "definitionId": "A", "lengthMm": {{currLen}}, "startMm": {{secondStart}},
                      "commonCutPartnerId": "A#1", "profileAdvanceMm": {{advance}} }
                  ]
                }
              ]
            }
          ]
        }
        """));

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => PlanDocument.Load(path));
        Assert.Contains("A#2", ex.Message);
        Assert.Contains("profileAdvanceMm", ex.Message);
    }

    [Fact]
    public void PlanDocument_rejects_placement_referencing_definition_with_placementReady_false()
    {
        // Even with a valid absolute sourcePath, a blocked/review definition must never be placed on a stock.
        string path = WritePlan($$"""
        {
          "settings": { "strategy": "best-fit", "format": "STEP", "stockLengthMm": 6000 },
          "definitions": [
            { "id": "A", "name": "A", "quantity": 1, "placementReady": false, "sourcePath": {{JsonSerializer.Serialize(SourceA)}} }
          ],
          "jobs": [
            {
              "id": "J1",
              "stocks": [
                {
                  "index": 1,
                  "placements": [
                    { "instanceId": "A#1", "definitionId": "A", "lengthMm": 1000, "startMm": 0 }
                  ]
                }
              ]
            }
          ]
        }
        """);

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => PlanDocument.Load(path));
        Assert.Contains("A#1", ex.Message);
        Assert.Contains("placement-ready", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PlanDocument_rejects_duplicate_job_ids_across_jobs()
    {
        string path = WritePlan($$"""
        {
          "settings": { "strategy": "best-fit", "format": "STEP", "stockLengthMm": 6000 },
          "definitions": [
            { "id": "A", "name": "A", "quantity": 2, "placementReady": true, "sourcePath": {{JsonSerializer.Serialize(SourceA)}} }
          ],
          "jobs": [
            {
              "id": "DUP_JOB",
              "stocks": [
                {
                  "index": 1,
                  "placements": [
                    { "instanceId": "A#1", "definitionId": "A", "lengthMm": 1000, "startMm": 0 }
                  ]
                }
              ]
            },
            {
              "id": "DUP_JOB",
              "stocks": [
                {
                  "index": 1,
                  "placements": [
                    { "instanceId": "A#2", "definitionId": "A", "lengthMm": 1000, "startMm": 0 }
                  ]
                }
              ]
            }
          ]
        }
        """);

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => PlanDocument.Load(path));
        Assert.Contains("DUP_JOB", ex.Message);
        Assert.Contains("more than once", ex.Message);
    }

    [Fact]
    public void PlanDocument_rejects_duplicate_job_id_even_when_first_entry_has_no_stocks()
    {
        string path = WritePlan($$"""
        {
          "settings": { "strategy": "best-fit", "format": "STEP", "stockLengthMm": 6000 },
          "definitions": [
            { "id": "A", "name": "A", "quantity": 1, "placementReady": true, "sourcePath": {{JsonSerializer.Serialize(SourceA)}} }
          ],
          "jobs": [
            { "id": "DUP_JOB", "stocks": [] },
            {
              "id": "DUP_JOB",
              "stocks": [
                {
                  "index": 1,
                  "placements": [
                    { "instanceId": "A#1", "definitionId": "A", "lengthMm": 1000, "startMm": 0 }
                  ]
                }
              ]
            }
          ]
        }
        """);

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => PlanDocument.Load(path));
        Assert.Contains("DUP_JOB", ex.Message);
    }

    // ---------------------------------------------------------------- PlanProfileAdvance & Tail Gap

    [Theory]
    [InlineData(false, -20.0, 90.0, 5.0, 0.0)]     // wide intermediate gap before tail piece -> NOT a tuck
    [InlineData(false, -20.0, 5.0, 5.0, 0.0)]      // exact separation -> NOT a tuck
    [InlineData(false, -20.0, -15.0, 5.0, -20.0)]  // full tight tuck: actualGap = -20 + 5 = -15
    [InlineData(false, -20.0, -5.0, 5.0, -10.0)]   // partial gap: realized = max(-20, -5 - 5) = -10
    [InlineData(false, 4.0, -10.0, 5.0, 0.0)]      // positive required advance -> never a tuck
    [InlineData(true, -40.0, 90.0, 5.0, -40.0)]    // shared cut: unchanged
    [InlineData(true, 2.5, 90.0, 5.0, 2.5)]        // shared cut: unchanged, even positive
    public void PlanProfileAdvance_with_actual_gap_suppresses_phantom_tucks_on_wide_gaps(
        bool sharedCut, double requiredAdvanceMm, double actualGapMm, double separationMm, double expected)
    {
        Assert.Equal(
            expected,
            PrototypeRunner.PlanProfileAdvance(sharedCut, requiredAdvanceMm, actualGapMm, separationMm),
            9);
    }

    [Fact]
    public void Tail_recovery_bar_with_wide_90mm_gap_emits_zero_tucks_across_all_reports_and_material_estimator()
    {
        // Build two parts whose facing 3D profiles WOULD have a -20 mm required advance if pushed tight,
        // but part 2 is a clamp tail piece flushed to the bar end leaving a 90 mm intermediate scrap gap.
        const double stockLengthMm = 6000.0;
        const double interPartGapMm = 3.0;
        const double kerfMm = 2.0; // SeparationMm = 5.0
        const double rightClampMm = 250.0;
        const double part1Len = 5310.0;
        const double part2Len = 600.0;
        const double tailStart = stockLengthMm - part2Len; // 5400.0
        const double actualGapMm = tailStart - part1Len;   // 90.0 >= SeparationMm (5.0)

        var rightSamples = new double[360];
        var leftSamples = new double[360];
        for (int i = 0; i < 360; i++)
        {
            double th = 2.0 * Math.PI * i / 360.0;
            // Complementary 90°-rolled saddle profiles yielding RequiredProfileAdvance = -(2R - sqrt(2)*R) ≈ -9.37 mm when tight (R = 16 mm).
            rightSamples[i] = 16.0 * Math.Abs(Math.Cos(th)) - 16.0;
            leftSamples[i] = 16.0 * (1.0 - Math.Abs(Math.Sin(th)));
        }

        EndProfile rightProfile = EndProfile.FromSamples(rightSamples);
        EndProfile leftProfile = EndProfile.FromSamples(leftSamples);
        double tightRequired = EndProfileMath.RequiredProfileAdvance(rightProfile, leftProfile);
        Assert.True(tightRequired < -9.0, $"fixture sanity: expected negative tight required advance, got {tightRequired}");

        OpenContourIdentity contour = CreateChannelContour();
        var dims = new OpenProfileDimensions(80.0m, 45.0m, 5.5m, 8.0m, 0.0m, 64.0m);
        var profile = new ProfileData(new MeasuredProfile(SectionShape.Channel, dims), null, ProfileValidationStatus.Verified);
        var crossSection = new CrossSectionIdentity(SectionShape.Channel, dims, new ContourProof.Open(contour));

        var def1 = new ImportedPartDefinition(
            new PartDefinitionId("P1"), "Beam1", SourceA, profile,
            new SquareEndCut(), new SimpleEndCut(45.0), new ContourProof.Open(contour),
            part1Len, EndProfile.Constant, rightProfile);
        var def2 = new ImportedPartDefinition(
            new PartDefinitionId("P2"), "Tail2", SourceA, profile,
            new SimpleEndCut(45.0), new SquareEndCut(), new ContourProof.Open(contour),
            part2Len, leftProfile, EndProfile.Constant);

        var settings = new JobSettings(
            stockLengthMm: stockLengthMm,
            startGapMm: 0,
            interPartGapMm: interPartGapMm,
            rightClampDeadzoneMm: rightClampMm,
            allowCommonCuts: false,
            kerfMm: kerfMm,
            remnantThresholdMm: 300,
            allowClampTailRecovery: true);

        var job = Job.Create(
            new JobId("J-TAIL"),
            crossSection,
            settings,
            new[] { new PartRequest(def1, 1), new PartRequest(def2, 1) });

        var stockResult = new StockResult(
            index: 1,
            placements: new[]
            {
                new Placement(job.Instances[0].Id, RigidTransform3D.Identity, startXMm: 0),
                new Placement(job.Instances[1].Id, RigidTransform3D.Identity, startXMm: tailStart, isTailPiece: true),
            },
            stockLengthMm: stockLengthMm,
            leftoverMm: actualGapMm,
            remnantMm: 0,
            wasteMm: actualGapMm,
            intermediateGapStartMm: part1Len,
            intermediateGapMm: actualGapMm,
            recoveredClampMm: rightClampMm);

        NestOutcome outcome = NestOutcome.Success(
            new NestResult(job.Id, new[] { stockResult }),
            ImmutableArray<UnplacedPart>.Empty,
            ImmutableArray<string>.Empty);

        JobReport jobReport = PrototypeRunner.ToReport(job, "Channel 80x45x8w5.5", outcome);
        StockRow stockRow = Assert.Single(jobReport.Stocks);
        Assert.Equal(0.0, stockRow.Placements[0].ProfileAdvanceMm);
        Assert.Equal(0.0, stockRow.Placements[1].ProfileAdvanceMm);
        Assert.Equal((0, 0.0), TuckDisplay.Summarize(stockRow));

        var result = new PrototypeResult(
            new PrototypeRunSettings(
                "best-fit", stockLengthMm, 0, interPartGapMm, rightClampMm, "STEP", kerfMm,
                AllowClampTailRecovery: true),
            ImmutableArray.Create(
                new DefinitionReport("P1", "Beam1", SourceA, 1, part1Len, true, ImmutableArray<string>.Empty, ImmutableArray<string>.Empty),
                new DefinitionReport("P2", "Tail2", SourceA, 1, part2Len, true, ImmutableArray<string>.Empty, ImmutableArray<string>.Empty)),
            ImmutableArray.Create(jobReport),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        string dir = NewTempDir();
        ReportWriter.Write(result, dir);
        HtmlReportWriter.Write(result, dir);
        CsvReportWriter.WriteAll(result, dir);

        string md = File.ReadAllText(Path.Combine(dir, "report.md"));
        string html = File.ReadAllText(Path.Combine(dir, "report.html"));
        string csv = File.ReadAllText(Path.Combine(dir, "cutlist.csv"));

        Assert.DoesNotContain("interlocked tuck", md, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("INTERLOCKED", md, StringComparison.Ordinal);
        Assert.DoesNotContain("interlocked tuck", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("class=\"tuck-badge\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<rect class=\"interlock", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Interlocked tuck", csv, StringComparison.OrdinalIgnoreCase);

        // MaterialEstimator must credit the full 5310 + 600 = 5910 mm of net parts (no phantom tuck subtraction).
        var spec = new MaterialSpec("s235", 7850.0, MaterialPricingMode.PerKg, 2.0, "$");
        MaterialEstimate estimate = MaterialEstimator.Estimate(result, spec);
        double areaMm2 = MaterialEstimator.ComputeCrossSectionAreaMm2(dims);
        double expectedNetWeightKg = ((part1Len + part2Len) / 1000.0) * (areaMm2 * 1e-6 * 7850.0);
        Assert.Equal(expectedNetWeightKg, estimate.NetPartWeightKg, 6);
    }

    // ---------------------------------------------------------------- HtmlReportWriter shared-miter SVG

    [Fact]
    public void HtmlReportWriter_on_shared_miter_only_bar_emits_zero_interlock_svg_rects()
    {
        // Two 45° mitered parts sharing one common cut: spans overlap in X by 38 mm, but tuckCount == 0.
        var rows = ImmutableArray.Create(
            new PlacedRow("M#1", "M", 500, 0, null,
                LeftEnd: EndCutDto.From(new SimpleEndCut(45.0)),
                RightEnd: EndCutDto.From(new SimpleEndCut(45.0))),
            new PlacedRow("M#2", "M", 500, 462, "M#1",
                LeftEnd: EndCutDto.From(new SimpleEndCut(45.0)),
                RightEnd: EndCutDto.From(new SimpleEndCut(45.0)),
                IsReversed: true,
                ProfileAdvanceMm: -40.0));

        var stock = new StockRow(1, rows, WasteMm: 5038, CommonCutCount: 1, RemnantMm: 5038, StockLengthMm: 6000);
        var job = new JobReport(
            "J-MITER", "RectangularTube 40x40x4",
            ImmutableArray.Create(stock),
            ImmutableArray<UnplacedPart>.Empty,
            962.0 / 6000.0);
        var result = new PrototypeResult(
            new PrototypeRunSettings("best-fit", 6000, 0, 3, 0, "STEP", 2),
            ImmutableArray.Create(new DefinitionReport(
                "M", "M", SourceA, 2, 500, true,
                ImmutableArray<string>.Empty, ImmutableArray<string>.Empty)),
            ImmutableArray.Create(job),
            ImmutableArray<BlockedDefinition>.Empty,
            ImmutableArray<string>.Empty);

        string dir = NewTempDir();
        string htmlPath = HtmlReportWriter.Write(result, dir);
        string html = File.ReadAllText(htmlPath);

        Assert.Contains("shared cuts 1", html);
        Assert.DoesNotContain("swatch interlock", html);
        Assert.DoesNotContain("<rect class=\"interlock", html);
    }

    private static OpenContourIdentity CreateChannelContour()
    {
        var loop = ImmutableArray.Create(
            (0.0, 0.0), (45.0, 0.0), (45.0, 8.0), (5.5, 8.0),
            (5.5, 72.0), (45.0, 72.0), (45.0, 80.0), (0.0, 80.0));
        if (!OpenContourIdentity.TryCreate(
                ImmutableArray.Create(loop),
                out OpenContourIdentity? identity,
                out string? refusal))
        {
            throw new InvalidOperationException("fixture outline refused: " + refusal);
        }

        return identity;
    }
}
