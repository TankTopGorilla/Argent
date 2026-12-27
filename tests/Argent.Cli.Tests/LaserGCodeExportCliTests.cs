using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Argent.Application;
using Argent.Cli;
using Argent.Domain.Toolpath;
using Argent.Recognition.Isolation.Export;

namespace Argent.Cli.Tests;

/// <summary>
/// Application and CLI contract tests for laser G-code export wiring:
/// <see cref="PlanDocument"/> common-cut partner preservation, <see cref="ExportService"/> request
/// projection and <c>export.json</c> serialization, <see cref="ExportCommand"/> flag parsing,
/// and <see cref="AppSettings"/> laser preference persistence.
/// </summary>
public sealed class LaserGCodeExportCliTests : IDisposable
{
    private static readonly string SourceA = Path.GetFullPath(Path.Combine("parts", "TubeA.step"));
    private readonly List<string> _tempDirs = new();

    public void Dispose()
    {
        foreach (string dir in _tempDirs)
        {
            if (Directory.Exists(dir))
            {
                try
                {
                    Directory.Delete(dir, recursive: true);
                }
                catch (IOException)
                {
                }
            }
        }
    }

    private string NewTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "argent-laser-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _tempDirs.Add(dir);
        return dir;
    }

    [Fact]
    public void PlanDocument_preserves_CommonCutPartnerId_on_shared_cuts_and_clears_on_non_shared()
    {
        string dir = NewTempDir();
        string planPath = Path.Combine(dir, "plan.json");

        // Index 0 has a stray commonCutPartnerId in hand-edited JSON (must be cleared because i == 0);
        // Index 1 shares a cut with A#1 (must be preserved);
        // Index 2 does not share a cut (must remain null).
        string json = $$"""
        {
          "settings": {
            "strategy": "best-fit",
            "format": "STEP",
            "stockLengthMm": 6000,
            "startGapMm": 10,
            "interPartGapMm": 3,
            "rightClampDeadzoneMm": 120,
            "kerfMm": 2,
            "headTrimMm": 15,
            "allowClampTailRecovery": true
          },
          "definitions": [
            { "id": "A", "name": "A", "quantity": 4, "placementReady": true, "sourcePath": {{JsonSerializer.Serialize(SourceA)}} }
          ],
          "jobs": [
            {
              "id": "JOB_SQ40",
              "stocks": [
                {
                  "index": 1,
                  "stockLengthMm": 6000,
                  "placements": [
                    { "instanceId": "A#1", "definitionId": "A", "lengthMm": 1000, "startMm": 27, "commonCutPartnerId": "GHOST#0", "profileAdvanceMm": -10 },
                    { "instanceId": "A#2", "definitionId": "A", "lengthMm": 1000, "startMm": 1029, "commonCutPartnerId": "A#1" },
                    { "instanceId": "A#3", "definitionId": "A", "lengthMm": 1000, "startMm": 2034 },
                    { "instanceId": "A#4", "definitionId": "A", "lengthMm": 1000, "startMm": 5000, "isTailPiece": true }
                  ]
                }
              ]
            }
          ]
        }
        """;

        File.WriteAllText(planPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        ExportPlan plan = PlanDocument.Load(planPath);
        PlanStock stock = Assert.Single(Assert.Single(plan.Jobs).Stocks);

        Assert.Equal(4, stock.Placements.Length);
        Assert.Null(stock.Placements[0].CommonCutPartnerId);
        Assert.Equal(0.0, stock.Placements[0].ProfileAdvanceMm);
        Assert.Equal("A#1", stock.Placements[1].CommonCutPartnerId);
        Assert.Null(stock.Placements[2].CommonCutPartnerId);
        Assert.Null(stock.Placements[3].CommonCutPartnerId);
        Assert.True(stock.Placements[3].IsTailPiece);
    }

    [Fact]
    public void ExportService_BuildRequest_forwards_format_laser_config_kerf_merge_and_cutting_context()
    {
        string dir = NewTempDir();
        var plan = new ExportPlan(
            Strategy: "best-fit",
            Format: "STEP",
            StockLengthMm: 6000,
            StartGapMm: 10,
            InterPartGapMm: 3,
            RightClampDeadzoneMm: 120,
            Definitions: ImmutableArray.Create(new PlanDefinition("A", "TubeA", 3, SourceA, PlacementReady: true)),
            Jobs: ImmutableArray.Create(new PlanJob(
                "JOB_SQ40",
                ImmutableArray.Create(new PlanStock(
                    1,
                    ImmutableArray.Create(
                        new PlanPlacement("A#1", "A", 1000, 27),
                        new PlanPlacement("A#2", "A", 1000, 1029, CommonCutPartnerId: "A#1"),
                        new PlanPlacement("A#3", "A", 1000, 5000, IsTailPiece: true)),
                    6000)))),
            KerfMm: 2.0,
            HeadTrimMm: 15.0,
            AllowClampTailRecovery: true);

        var laserOptions = new LaserExportOptions(
            PostProcessor: PostProcessorKind.BochuFscut,
            Kinematics: LaserKinematicsMode.FiveAxisBevel,
            RotaryAxis: LaserRotaryAxis.A,
            FeedRateMmPerMin: 4200,
            LeadInLengthMm: 2.5,
            LeadOutLengthMm: 1.5,
            PierceDelayMs: 300,
            ZSafeMm: 35,
            MaxBevelAngleDeg: 35,
            KerfMm: 0.0,
            EmitToolpathJson: false);

        ExportRequest request = ExportService.BuildRequest(
            plan,
            dir,
            exportFormat: "BOTH",
            laserOptions: laserOptions);

        Assert.Empty(ExportValidator.Validate(request));
        Assert.Equal(ExportProtocol.FormatBoth, request.Format);
        Assert.NotNull(request.Laser);
        Assert.Equal(LaserExportOptions.PostBochuFscutKey, request.Laser!.PostProcessor);
        Assert.Equal(LaserExportOptions.Kinematics5AxisKey, request.Laser.Kinematics);
        Assert.Equal(LaserExportOptions.RotaryAxisAKey, request.Laser.RotaryAxis);
        Assert.Equal(4200.0, request.Laser.FeedRateMmPerMin);
        Assert.Equal(2.5, request.Laser.LeadInLengthMm);
        Assert.Equal(1.5, request.Laser.LeadOutLengthMm);
        Assert.Equal(300, request.Laser.PierceDelayMs);
        Assert.Equal(35.0, request.Laser.ZSafeMm);
        Assert.Equal(35.0, request.Laser.MaxBevelAngleDeg);
        Assert.False(request.Laser.EmitToolpathJson);
        // KerfMm == 0 on laserOptions merged from plan.KerfMm == 2.0
        Assert.Equal(2.0, request.Laser.KerfMm);

        ExportStockDto stock = Assert.Single(request.Stocks);
        Assert.Equal(10.0, stock.StartGapMm);
        Assert.Equal(15.0, stock.HeadTrimMm);
        Assert.Equal(2.0, stock.KerfMm);
        Assert.Equal(120.0, stock.RightClampDeadzoneMm);
        Assert.True(stock.AllowClampTailRecovery);

        Assert.Null(stock.Items[0].CommonCutPartnerId);
        Assert.False(stock.Items[0].IsTailPiece);
        Assert.Equal("A#1", stock.Items[1].CommonCutPartnerId);
        Assert.False(stock.Items[1].IsTailPiece);
        Assert.Null(stock.Items[2].CommonCutPartnerId);
        Assert.True(stock.Items[2].IsTailPiece);

        // Explicit non-zero laser kerf must NOT be overwritten by plan.KerfMm.
        ExportRequest explicitKerfRequest = ExportService.BuildRequest(
            plan, dir, exportFormat: ExportProtocol.FormatGCode, laserOptions: laserOptions with { KerfMm = 0.4 });
        Assert.Equal(0.4, explicitKerfRequest.Laser!.KerfMm);

        // Null laserOptions on gcode format still constructs default LaserExportConfigDto with plan kerf merged.
        ExportRequest defaultLaserRequest = ExportService.BuildRequest(
            plan, dir, exportFormat: ExportProtocol.FormatGCode);
        Assert.NotNull(defaultLaserRequest.Laser);
        Assert.Equal(2.0, defaultLaserRequest.Laser!.KerfMm);

        // Null format & null laserOptions preserve legacy STEP wire defaults.
        ExportRequest legacyStepRequest = ExportService.BuildRequest(plan, dir);
        Assert.Null(legacyStepRequest.Format);
        Assert.Null(legacyStepRequest.Laser);

        // Invalid format or invalid laserOptions throw ArgumentException fail-closed.
        Assert.Throws<ArgumentException>(() => ExportService.BuildRequest(plan, dir, exportFormat: "dxf"));
        Assert.Throws<ArgumentException>(() => ExportService.BuildRequest(
            plan, dir, exportFormat: ExportProtocol.FormatGCode,
            laserOptions: laserOptions with { MaxBevelAngleDeg = 95 }));
    }

    [Fact]
    public void ExportService_BuildRecordJson_serializes_gcode_fields_and_toolpath_summary_without_NaN()
    {
        var summary = new ExportToolpathSummaryDto(
            ContourCount: 6,
            PierceCount: 5,
            CutLengthMm: 842.75,
            RapidLengthMm: 210.25,
            EstimatedTimeSec: 24.5,
            CommonCutSavedCount: 1,
            MaxBevelAngleDeg: 45.0,
            PostProcessor: LaserExportOptions.PostSiemens840DKey,
            Kinematics: LaserExportOptions.Kinematics5AxisKey,
            RotaryAxis: LaserExportOptions.RotaryAxisAKey);

        var written = new ExportStockResultDto(
            Index: 1,
            JobId: "JOB_SQ40",
            Status: ExportProtocol.WrittenStatus,
            FailureReason: null,
            Path: null,
            PlacedCount: 2,
            SolidCount: 2,
            BBoxXMin: 0, BBoxXMax: 2002,
            BBoxYMin: -20, BBoxYMax: 20,
            BBoxZMin: -20, BBoxZMax: 20,
            Warnings: Array.Empty<string>(),
            GCodePath: @"C:\out\JOB_SQ40_001.nc",
            ToolpathJsonPath: @"C:\out\JOB_SQ40_001.toolpath.json",
            ToolpathSummary: summary);

        var failed = new ExportStockResultDto(
            Index: 2,
            JobId: "JOB_SQ40",
            Status: ExportProtocol.FailedStatus,
            FailureReason: "contour extraction failed",
            Path: null,
            PlacedCount: 0,
            SolidCount: 0,
            BBoxXMin: double.NaN, BBoxXMax: double.NaN,
            BBoxYMin: double.NaN, BBoxYMax: double.NaN,
            BBoxZMin: double.NaN, BBoxZMax: double.NaN,
            Warnings: Array.Empty<string>(),
            GCodePath: null,
            ToolpathJsonPath: null,
            ToolpathSummary: null);

        var response = new ExportResponse(
            ExportProtocol.ProtocolVersion,
            "corr-rec-1",
            new[] { written, failed });

        string json = ExportService.BuildRecordJson(response);

        Assert.DoesNotContain("NaN", json, StringComparison.Ordinal);
        Assert.DoesNotContain("Infinity", json, StringComparison.Ordinal);
        Assert.Contains("\"gCodePath\":", json, StringComparison.Ordinal);
        Assert.Contains("JOB_SQ40_001.nc", json, StringComparison.Ordinal);
        Assert.Contains("\"toolpathJsonPath\":", json, StringComparison.Ordinal);
        Assert.Contains("JOB_SQ40_001.toolpath.json", json, StringComparison.Ordinal);
        Assert.Contains("\"toolpathSummary\": {", json, StringComparison.Ordinal);
        Assert.Contains("\"contourCount\": 6", json, StringComparison.Ordinal);
        Assert.Contains("\"pierceCount\": 5", json, StringComparison.Ordinal);
        Assert.Contains("\"cutLengthMm\": 842.75", json, StringComparison.Ordinal);
        Assert.Contains("\"rapidLengthMm\": 210.25", json, StringComparison.Ordinal);
        Assert.Contains("\"estimatedTimeSec\": 24.5", json, StringComparison.Ordinal);
        Assert.Contains("\"commonCutSavedCount\": 1", json, StringComparison.Ordinal);
        Assert.Contains("\"maxBevelAngleDeg\": 45", json, StringComparison.Ordinal);
        Assert.Contains("\"postProcessor\": \"siemens-840d\"", json, StringComparison.Ordinal);
        Assert.Contains("\"kinematics\": \"5axis\"", json, StringComparison.Ordinal);
        Assert.Contains("\"rotaryAxis\": \"A\"", json, StringComparison.Ordinal);

        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement results = doc.RootElement.GetProperty("results");
        Assert.Equal(2, results.GetArrayLength());
        Assert.Equal(JsonValueKind.Null, results[1].GetProperty("gCodePath").ValueKind);
        Assert.Equal(JsonValueKind.Null, results[1].GetProperty("toolpathJsonPath").ValueKind);
        Assert.Equal(JsonValueKind.Null, results[1].GetProperty("toolpathSummary").ValueKind);
    }

    [Fact]
    public void ExportCommand_Parse_parses_all_laser_flags_and_defaults()
    {
        // Defaults when no laser flags are passed.
        ExportCommand.Parse(
            new[] { "--plan", "plan.json", "--out", "out_dir" },
            out _, out _, out _, out _, out _, out _, out _,
            out string defaultFormat,
            out LaserExportOptions defaultLaser);

        Assert.Equal(ExportProtocol.FormatStep, defaultFormat);
        Assert.Equal(PostProcessorKind.GenericIso, defaultLaser.PostProcessor);
        Assert.Equal(LaserKinematicsMode.FourAxis, defaultLaser.Kinematics);
        Assert.Equal(LaserRotaryAxis.C, defaultLaser.RotaryAxis);
        Assert.Equal(3000.0, defaultLaser.FeedRateMmPerMin);
        Assert.Equal(2.0, defaultLaser.LeadInLengthMm);
        Assert.Equal(1.0, defaultLaser.LeadOutLengthMm);
        Assert.Equal(200, defaultLaser.PierceDelayMs);
        Assert.Equal(30.0, defaultLaser.ZSafeMm);
        Assert.Equal(45.0, defaultLaser.MaxBevelAngleDeg);
        Assert.True(defaultLaser.EmitToolpathJson);

        // Explicit values for every new flag.
        string[] fullArgs =
        {
            "--plan", "plan.json",
            "--out", "out_dir",
            "--format", "BOTH",
            "--post", "siemens-840d",
            "--kinematics", "5axis",
            "--rotary-axis", "a",
            "--feed", "4500.5",
            "--lead-in", "3.25",
            "--lead-out", "1.75",
            "--pierce-ms", "350",
            "--z-safe", "42.5",
            "--max-bevel", "30.5",
            "--no-toolpath-json",
        };

        ExportCommand.Parse(
            fullArgs,
            out _, out _, out _, out _, out _, out _, out _,
            out string format,
            out LaserExportOptions laser);

        Assert.Equal(ExportProtocol.FormatBoth, format);
        Assert.Equal(PostProcessorKind.Siemens840D, laser.PostProcessor);
        Assert.Equal(LaserKinematicsMode.FiveAxisBevel, laser.Kinematics);
        Assert.Equal(LaserRotaryAxis.A, laser.RotaryAxis);
        Assert.Equal(4500.5, laser.FeedRateMmPerMin, 6);
        Assert.Equal(3.25, laser.LeadInLengthMm, 6);
        Assert.Equal(1.75, laser.LeadOutLengthMm, 6);
        Assert.Equal(350, laser.PierceDelayMs);
        Assert.Equal(42.5, laser.ZSafeMm, 6);
        Assert.Equal(30.5, laser.MaxBevelAngleDeg, 6);
        Assert.False(laser.EmitToolpathJson);
    }

    [Theory]
    [InlineData("--format", "dxf")]
    [InlineData("--post", "unknown-ctrl")]
    [InlineData("--kinematics", "3axis")]
    [InlineData("--rotary-axis", "B")]
    [InlineData("--feed", "0")]
    [InlineData("--feed", "-100")]
    [InlineData("--feed", "NaN")]
    [InlineData("--feed", "Infinity")]
    [InlineData("--feed", "fast")]
    [InlineData("--lead-in", "-0.5")]
    [InlineData("--lead-in", "NaN")]
    [InlineData("--lead-out", "-1")]
    [InlineData("--pierce-ms", "-10")]
    [InlineData("--pierce-ms", "12.5")]
    [InlineData("--pierce-ms", "abc")]
    [InlineData("--z-safe", "0")]
    [InlineData("--z-safe", "-5")]
    [InlineData("--max-bevel", "-1")]
    [InlineData("--max-bevel", "90")]
    [InlineData("--max-bevel", "95")]
    [InlineData("--max-bevel", "NaN")]
    public void ExportCommand_Parse_rejects_invalid_laser_arguments(string flag, string value)
    {
        Assert.Throws<ArgumentException>(() => ExportCommand.Parse(
            new[] { "--plan", "plan.json", "--out", "out_dir", flag, value },
            out _, out _, out _, out _, out _, out _, out _, out _, out _));
    }

    [Fact]
    public async Task Export_help_documents_laser_options_and_invalid_laser_flag_returns_exit_2()
    {
        (int helpCode, string stdout, _) = await ProgramTests.InvokeAsync("export", "--help");
        Assert.Equal(0, helpCode);
        Assert.Contains("--format", stdout, StringComparison.Ordinal);
        Assert.Contains("--post", stdout, StringComparison.Ordinal);
        Assert.Contains("--kinematics", stdout, StringComparison.Ordinal);
        Assert.Contains("--rotary-axis", stdout, StringComparison.Ordinal);
        Assert.Contains("--feed", stdout, StringComparison.Ordinal);
        Assert.Contains("--lead-in", stdout, StringComparison.Ordinal);
        Assert.Contains("--lead-out", stdout, StringComparison.Ordinal);
        Assert.Contains("--pierce-ms", stdout, StringComparison.Ordinal);
        Assert.Contains("--z-safe", stdout, StringComparison.Ordinal);
        Assert.Contains("--max-bevel", stdout, StringComparison.Ordinal);
        Assert.Contains("--no-toolpath-json", stdout, StringComparison.Ordinal);

        (int errCode, _, string stderr) = await ProgramTests.InvokeAsync(
            "export", "--plan", "plan.json", "--out", "out_dir", "--format", "gcode", "--max-bevel", "95");
        Assert.Equal(2, errCode);
        Assert.Contains("bevel", stderr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AppSettings_laser_preferences_round_trip_participate_in_equality_and_handle_legacy_json()
    {
        string dir = NewTempDir();
        string path = Path.Combine(dir, "settings.json");

        var custom = new AppSettings(
            PartsDirectory: @"C:\parts",
            OutputDirectory: @"C:\out",
            ExportFormat: LaserExportOptions.FormatBothKey,
            LaserPostProcessor: LaserExportOptions.PostBochuFscutKey,
            LaserKinematics: LaserExportOptions.Kinematics5AxisKey,
            LaserRotaryAxis: LaserExportOptions.RotaryAxisAKey,
            LaserFeedRateMmPerMin: 4250.5,
            LaserLeadInLengthMm: 3.0,
            LaserLeadOutLengthMm: 1.5,
            LaserPierceDelayMs: 320,
            LaserZSafeMm: 40.0,
            LaserMaxBevelAngleDeg: 35.0,
            LaserEmitToolpathJson: false);

        AppSettingsStore.SaveTo(path, custom);
        AppSettings loaded = AppSettingsStore.LoadFrom(path);

        Assert.Equal(custom, loaded);
        Assert.Equal(custom.GetHashCode(), loaded.GetHashCode());
        Assert.Equal(LaserExportOptions.FormatBothKey, loaded.ExportFormat);
        Assert.Equal(LaserExportOptions.PostBochuFscutKey, loaded.LaserPostProcessor);
        Assert.Equal(LaserExportOptions.Kinematics5AxisKey, loaded.LaserKinematics);
        Assert.Equal(LaserExportOptions.RotaryAxisAKey, loaded.LaserRotaryAxis);
        Assert.Equal(4250.5, loaded.LaserFeedRateMmPerMin, 6);
        Assert.Equal(3.0, loaded.LaserLeadInLengthMm, 6);
        Assert.Equal(1.5, loaded.LaserLeadOutLengthMm, 6);
        Assert.Equal(320, loaded.LaserPierceDelayMs);
        Assert.Equal(40.0, loaded.LaserZSafeMm, 6);
        Assert.Equal(35.0, loaded.LaserMaxBevelAngleDeg, 6);
        Assert.False(loaded.LaserEmitToolpathJson);

        // Every new laser preference participates in value equality.
        Assert.NotEqual(custom, custom with { ExportFormat = LaserExportOptions.FormatGCodeKey });
        Assert.NotEqual(custom, custom with { LaserPostProcessor = LaserExportOptions.PostSiemens840DKey });
        Assert.NotEqual(custom, custom with { LaserKinematics = LaserExportOptions.Kinematics4AxisKey });
        Assert.NotEqual(custom, custom with { LaserRotaryAxis = LaserExportOptions.RotaryAxisCKey });
        Assert.NotEqual(custom, custom with { LaserFeedRateMmPerMin = 3000.0 });
        Assert.NotEqual(custom, custom with { LaserLeadInLengthMm = 2.0 });
        Assert.NotEqual(custom, custom with { LaserLeadOutLengthMm = 1.0 });
        Assert.NotEqual(custom, custom with { LaserPierceDelayMs = 200 });
        Assert.NotEqual(custom, custom with { LaserZSafeMm = 30.0 });
        Assert.NotEqual(custom, custom with { LaserMaxBevelAngleDeg = 45.0 });
        Assert.NotEqual(custom, custom with { LaserEmitToolpathJson = true });

        // Legacy settings JSON without any laser keys loads with clean defaults.
        string legacyPath = Path.Combine(dir, "legacy-settings.json");
        File.WriteAllText(legacyPath, """
        {
          "PartsDirectory": "C:\\legacy-parts",
          "OutputDirectory": "C:\\legacy-out",
          "StockLengthMm": 6500,
          "KerfMm": 2.0
        }
        """);

        AppSettings legacy = AppSettingsStore.LoadFrom(legacyPath);
        Assert.Equal(6500, legacy.StockLengthMm);
        Assert.Equal(LaserExportOptions.FormatStepKey, legacy.ExportFormat);
        Assert.Equal(LaserExportOptions.PostGenericIsoKey, legacy.LaserPostProcessor);
        Assert.Equal(LaserExportOptions.Kinematics4AxisKey, legacy.LaserKinematics);
        Assert.Equal(LaserExportOptions.RotaryAxisCKey, legacy.LaserRotaryAxis);
        Assert.Equal(3000.0, legacy.LaserFeedRateMmPerMin);
        Assert.Equal(2.0, legacy.LaserLeadInLengthMm);
        Assert.Equal(1.0, legacy.LaserLeadOutLengthMm);
        Assert.Equal(200, legacy.LaserPierceDelayMs);
        Assert.Equal(30.0, legacy.LaserZSafeMm);
        Assert.Equal(45.0, legacy.LaserMaxBevelAngleDeg);
        Assert.True(legacy.LaserEmitToolpathJson);

        // Hand-edited JSON with explicit null/blank laser string keys normalizes to safe defaults.
        string nullStringsPath = Path.Combine(dir, "null-laser-settings.json");
        File.WriteAllText(nullStringsPath, """
        {
          "StockLengthMm": 6000,
          "ExportFormat": null,
          "LaserPostProcessor": "  ",
          "LaserKinematics": null,
          "LaserRotaryAxis": ""
        }
        """);

        AppSettings normalized = AppSettingsStore.LoadFrom(nullStringsPath);
        Assert.Equal(LaserExportOptions.FormatStepKey, normalized.ExportFormat);
        Assert.Equal(LaserExportOptions.PostGenericIsoKey, normalized.LaserPostProcessor);
        Assert.Equal(LaserExportOptions.Kinematics4AxisKey, normalized.LaserKinematics);
        Assert.Equal(LaserExportOptions.RotaryAxisCKey, normalized.LaserRotaryAxis);
    }
}
