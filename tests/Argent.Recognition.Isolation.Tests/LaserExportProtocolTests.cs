using System.Collections.Immutable;
using System.Text.Json;
using Argent.Domain.Toolpath;
using Argent.Recognition.Isolation.Export;
using Argent.Recognition.Isolation.Protocol;

namespace Argent.Recognition.Isolation.Tests;

/// <summary>
/// Wire-contract and validator tests for 3D laser G-code export (<c>step</c>, <c>gcode</c>,
/// <c>both</c>), <see cref="LaserExportConfigDto"/>, stock cutting context, per-stock
/// <see cref="ExportToolpathSummaryDto"/>, and JSON round-tripping with
/// <see cref="RecognitionProtocol.SharedOptions"/>.
/// </summary>
public sealed class LaserExportProtocolTests : IDisposable
{
    private static readonly string SourcePath =
        Path.Combine(Path.GetTempPath(), "argent-laser-part.step");

    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "argent-laser-proto-" + Guid.NewGuid().ToString("N"));

    private readonly string _outsideDir =
        Path.Combine(Path.GetTempPath(), "argent-laser-outside-" + Guid.NewGuid().ToString("N"));

    public LaserExportProtocolTests()
    {
        Directory.CreateDirectory(_dir);
        Directory.CreateDirectory(_outsideDir);
    }

    public void Dispose()
    {
        TryDelete(_dir);
        TryDelete(_outsideDir);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private string WriteNonEmpty(string fileName, string content = "G21\nM30\n")
    {
        string full = Path.Combine(_dir, fileName);
        File.WriteAllText(full, content);
        return full;
    }

    private static ExportToolpathSummaryDto ValidSummary(
        string post = LaserExportOptions.PostGenericIsoKey,
        string kinematics = LaserExportOptions.Kinematics4AxisKey,
        string rotaryAxis = LaserExportOptions.RotaryAxisCKey) =>
        new(
            ContourCount: 4,
            PierceCount: 4,
            CutLengthMm: 620.5,
            RapidLengthMm: 185.0,
            EstimatedTimeSec: 18.4,
            CommonCutSavedCount: 1,
            MaxBevelAngleDeg: 45.0,
            PostProcessor: post,
            Kinematics: kinematics,
            RotaryAxis: rotaryAxis);

    private ExportRequest BuildRequest(
        string? format,
        LaserExportConfigDto? laser = null,
        params ExportStockDto[] stocks) =>
        new(
            ExportProtocol.ProtocolVersion,
            "corr-laser-1",
            _dir,
            stocks.Length > 0
                ? stocks
                : new[]
                {
                    new ExportStockDto(
                        Index: 1,
                        JobId: "JOB_SQ40",
                        StockLengthMm: 6000,
                        Items: new[]
                        {
                            new ExportItemDto("A#1", SourcePath, 25, 1000),
                            new ExportItemDto("A#2", SourcePath, 1027, 1000, CommonCutPartnerId: "A#1"),
                            new ExportItemDto("A#3", SourcePath, 5000, 1000, IsTailPiece: true),
                        },
                        StartGapMm: 10,
                        HeadTrimMm: 13,
                        KerfMm: 2,
                        RightClampDeadzoneMm: 150,
                        AllowClampTailRecovery: true),
                },
            EmitPreviewMesh: false,
            FrameConvention: ExportProtocol.FramePlusXStart,
            Format: format,
            Laser: laser);

    [Theory]
    [InlineData(null)]
    [InlineData(ExportProtocol.FormatStep)]
    [InlineData(ExportProtocol.FormatGCode)]
    [InlineData(ExportProtocol.FormatBoth)]
    public void Request_validator_accepts_valid_formats_laser_config_and_cutting_context(string? format)
    {
        var laser = new LaserExportConfigDto(
            PostProcessor: LaserExportOptions.PostBochuFscutKey,
            Kinematics: LaserExportOptions.Kinematics5AxisKey,
            RotaryAxis: LaserExportOptions.RotaryAxisAKey,
            FeedRateMmPerMin: 4200.0,
            RapidRateMmPerMin: 18000.0,
            LeadInLengthMm: 2.5,
            LeadInAngleDeg: 60.0,
            LeadInShape: LaserExportOptions.LeadShapeArcKey,
            LeadOutLengthMm: 1.5,
            OvercutLengthMm: 0.4,
            PierceDelayMs: 250,
            ZSafeMm: 35.0,
            CutHeightMm: 1.2,
            MaxBevelAngleDeg: 45.0,
            KerfMm: 2.0,
            EmitToolpathJson: true,
            KerfCompensationEnabled: true);

        ExportRequest request = BuildRequest(format, laser);

        Assert.Empty(ExportValidator.Validate(request));
    }

    [Theory]
    [InlineData("")]
    [InlineData("dxf")]
    [InlineData("STEP")]
    [InlineData("nc")]
    public void Request_validator_rejects_unknown_export_format(string badFormat)
    {
        ExportRequest request = BuildRequest(badFormat);

        ImmutableArray<string> violations = ExportValidator.Validate(request);

        Assert.Contains(violations, v => v.Contains("unknown export format", StringComparison.Ordinal));
    }

    [Fact]
    public void Request_validator_rejects_invalid_laser_config_enums_and_numeric_bounds()
    {
        LaserExportConfigDto[] badConfigs =
        {
            new(PostProcessor: "fanuc-unknown"),
            new(Kinematics: "6axis"),
            new(RotaryAxis: "B"),
            new(LeadInShape: "spiral"),
            new(FeedRateMmPerMin: 0),
            new(FeedRateMmPerMin: -100),
            new(FeedRateMmPerMin: double.NaN),
            new(FeedRateMmPerMin: double.PositiveInfinity),
            new(RapidRateMmPerMin: 0),
            new(LeadInLengthMm: -0.1),
            new(LeadInLengthMm: double.NaN),
            new(LeadInAngleDeg: 0),
            new(LeadInAngleDeg: 180),
            new(LeadOutLengthMm: -1.0),
            new(OvercutLengthMm: -0.5),
            new(PierceDelayMs: -1),
            new(ZSafeMm: 0),
            new(ZSafeMm: double.NegativeInfinity),
            new(CutHeightMm: -0.1),
            new(MaxBevelAngleDeg: -1.0),
            new(MaxBevelAngleDeg: 89.5),
            new(MaxBevelAngleDeg: 90.0),
            new(MaxBevelAngleDeg: double.NaN),
            new(KerfMm: -0.2),
            new(KerfMm: double.PositiveInfinity),
        };

        foreach (LaserExportConfigDto bad in badConfigs)
        {
            ExportRequest request = BuildRequest(ExportProtocol.FormatGCode, bad);
            ImmutableArray<string> violations = ExportValidator.Validate(request);
            Assert.Contains(violations, v => v.Contains("invalid laser configuration", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Request_validator_rejects_negative_or_non_finite_stock_cutting_context()
    {
        ExportStockDto validStock = BuildRequest(ExportProtocol.FormatGCode).Stocks[0];

        ExportStockDto[] badStocks =
        {
            validStock with { StartGapMm = -1 },
            validStock with { HeadTrimMm = -0.5 },
            validStock with { HeadTrimMm = double.NaN },
            validStock with { KerfMm = -2 },
            validStock with { KerfMm = double.PositiveInfinity },
            validStock with { RightClampDeadzoneMm = -10 },
        };

        foreach (ExportStockDto badStock in badStocks)
        {
            ExportRequest request = BuildRequest(ExportProtocol.FormatGCode, new LaserExportConfigDto(), badStock);
            ImmutableArray<string> violations = ExportValidator.Validate(request);
            Assert.NotEmpty(violations);
        }
    }

    [Fact]
    public void Response_validator_accepts_gcode_only_with_null_step_path_and_valid_deliverables()
    {
        string ncPath = WriteNonEmpty("JOB_SQ40_001.nc");
        string tpPath = WriteNonEmpty("JOB_SQ40_001.toolpath.json", "{\"schemaVersion\":\"argent-toolpath-v1\"}");

        ExportRequest request = BuildRequest(
            ExportProtocol.FormatGCode,
            new LaserExportConfigDto(EmitToolpathJson: true));

        var response = new ExportResponse(
            ExportProtocol.ProtocolVersion,
            request.CorrelationId,
            new[]
            {
                new ExportStockResultDto(
                    Index: 1,
                    JobId: "JOB_SQ40",
                    Status: ExportProtocol.WrittenStatus,
                    FailureReason: null,
                    Path: null,
                    PlacedCount: 3,
                    SolidCount: 3,
                    BBoxXMin: 25, BBoxXMax: 6000,
                    BBoxYMin: -20, BBoxYMax: 20,
                    BBoxZMin: -20, BBoxZMax: 20,
                    Warnings: Array.Empty<string>(),
                    GCodePath: ncPath,
                    ToolpathJsonPath: tpPath,
                    ToolpathSummary: ValidSummary()),
            });

        Assert.Empty(ExportValidator.ValidateResponse(request, response));
    }

    [Fact]
    public void Response_validator_accepts_gcode_only_with_null_toolpath_json_when_disabled()
    {
        string ncPath = WriteNonEmpty("JOB_SQ40_001.nc");

        ExportRequest request = BuildRequest(
            ExportProtocol.FormatGCode,
            new LaserExportConfigDto(EmitToolpathJson: false));

        var response = new ExportResponse(
            ExportProtocol.ProtocolVersion,
            request.CorrelationId,
            new[]
            {
                new ExportStockResultDto(
                    1, "JOB_SQ40", ExportProtocol.WrittenStatus, null, null, 3, 3,
                    25, 6000, -20, 20, -20, 20, Array.Empty<string>(),
                    GCodePath: ncPath,
                    ToolpathJsonPath: null,
                    ToolpathSummary: ValidSummary()),
            });

        Assert.Empty(ExportValidator.ValidateResponse(request, response));
    }

    [Fact]
    public void Response_validator_rejects_missing_empty_or_out_of_dir_gcode_and_missing_toolpath_json()
    {
        string validNc = WriteNonEmpty("JOB_SQ40_001.nc");
        string emptyNc = Path.Combine(_dir, "EMPTY.nc");
        File.WriteAllBytes(emptyNc, Array.Empty<byte>());
        string outsideNc = Path.Combine(_outsideDir, "OUTSIDE.nc");
        File.WriteAllText(outsideNc, "G21\n");
        string validTp = WriteNonEmpty("JOB_SQ40_001.toolpath.json", "{}");

        ExportRequest request = BuildRequest(
            ExportProtocol.FormatGCode,
            new LaserExportConfigDto(EmitToolpathJson: true));

        ExportStockResultDto BaseResult(string? gcode, string? tp, ExportToolpathSummaryDto? summary) =>
            new(1, "JOB_SQ40", ExportProtocol.WrittenStatus, null, null, 3, 3,
                25, 6000, -20, 20, -20, 20, Array.Empty<string>(),
                GCodePath: gcode, ToolpathJsonPath: tp, ToolpathSummary: summary);

        // Missing GCodePath
        Assert.Contains(
            ExportValidator.ValidateResponse(request,
                new ExportResponse(ExportProtocol.ProtocolVersion, request.CorrelationId,
                    new[] { BaseResult(null, validTp, ValidSummary()) })),
            v => v.Contains("G-code file", StringComparison.Ordinal));

        // Non-existent GCodePath
        Assert.Contains(
            ExportValidator.ValidateResponse(request,
                new ExportResponse(ExportProtocol.ProtocolVersion, request.CorrelationId,
                    new[] { BaseResult(Path.Combine(_dir, "NO_SUCH.nc"), validTp, ValidSummary()) })),
            v => v.Contains("does not exist", StringComparison.Ordinal));

        // Empty GCodePath
        Assert.Contains(
            ExportValidator.ValidateResponse(request,
                new ExportResponse(ExportProtocol.ProtocolVersion, request.CorrelationId,
                    new[] { BaseResult(emptyNc, validTp, ValidSummary()) })),
            v => v.Contains("empty", StringComparison.Ordinal));

        // Out-of-dir GCodePath
        Assert.Contains(
            ExportValidator.ValidateResponse(request,
                new ExportResponse(ExportProtocol.ProtocolVersion, request.CorrelationId,
                    new[] { BaseResult(outsideNc, validTp, ValidSummary()) })),
            v => v.Contains("outside the requested output directory", StringComparison.Ordinal));

        // Missing ToolpathJsonPath when EmitToolpathJson = true
        Assert.Contains(
            ExportValidator.ValidateResponse(request,
                new ExportResponse(ExportProtocol.ProtocolVersion, request.CorrelationId,
                    new[] { BaseResult(validNc, null, ValidSummary()) })),
            v => v.Contains("toolpath JSON file", StringComparison.Ordinal));
    }

    [Fact]
    public void Response_validator_rejects_null_or_invalid_toolpath_summary()
    {
        string ncPath = WriteNonEmpty("JOB_SQ40_001.nc");
        string tpPath = WriteNonEmpty("JOB_SQ40_001.toolpath.json", "{}");

        ExportRequest request = BuildRequest(ExportProtocol.FormatGCode, new LaserExportConfigDto());
        ExportToolpathSummaryDto valid = ValidSummary();

        ExportToolpathSummaryDto?[] badSummaries =
        {
            null,
            valid with { ContourCount = 0 },
            valid with { PierceCount = 0 },
            valid with { CutLengthMm = -1 },
            valid with { CutLengthMm = double.NaN },
            valid with { RapidLengthMm = -0.1 },
            valid with { EstimatedTimeSec = double.PositiveInfinity },
            valid with { CommonCutSavedCount = -1 },
            valid with { MaxBevelAngleDeg = -0.5 },
            valid with { PostProcessor = "" },
            valid with { Kinematics = " " },
            valid with { RotaryAxis = "" },
        };

        foreach (ExportToolpathSummaryDto? summary in badSummaries)
        {
            var response = new ExportResponse(
                ExportProtocol.ProtocolVersion,
                request.CorrelationId,
                new[]
                {
                    new ExportStockResultDto(
                        1, "JOB_SQ40", ExportProtocol.WrittenStatus, null, null, 3, 3,
                        25, 6000, -20, 20, -20, 20, Array.Empty<string>(),
                        GCodePath: ncPath,
                        ToolpathJsonPath: tpPath,
                        ToolpathSummary: summary),
                });

            ImmutableArray<string> violations = ExportValidator.ValidateResponse(request, response);
            Assert.Contains(violations, v => v.Contains("ToolpathSummary", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Response_validator_for_both_requires_distinct_step_gcode_and_toolpath_json_per_stock()
    {
        string step1 = WriteNonEmpty("JOB_001.step", "ISO-10303-21;");
        string nc1 = WriteNonEmpty("JOB_001.nc");
        string tp1 = WriteNonEmpty("JOB_001.toolpath.json", "{}");

        string step2 = WriteNonEmpty("JOB_002.step", "ISO-10303-21;");
        string nc2 = WriteNonEmpty("JOB_002.nc");
        string tp2 = WriteNonEmpty("JOB_002.toolpath.json", "{}");

        ExportRequest request = BuildRequest(
            ExportProtocol.FormatBoth,
            new LaserExportConfigDto(EmitToolpathJson: true),
            new ExportStockDto(1, "JOB", 6000, new[] { new ExportItemDto("A#1", SourcePath, 0, 500) }),
            new ExportStockDto(2, "JOB", 6000, new[] { new ExportItemDto("A#2", SourcePath, 0, 500) }));

        ExportStockResultDto r1 = new(
            1, "JOB", ExportProtocol.WrittenStatus, null, step1, 1, 1,
            0, 500, -20, 20, -20, 20, Array.Empty<string>(),
            GCodePath: nc1, ToolpathJsonPath: tp1, ToolpathSummary: ValidSummary());
        ExportStockResultDto r2 = new(
            2, "JOB", ExportProtocol.WrittenStatus, null, step2, 1, 1,
            0, 500, -20, 20, -20, 20, Array.Empty<string>(),
            GCodePath: nc2, ToolpathJsonPath: tp2, ToolpathSummary: ValidSummary());

        // Happy path: both stocks have distinct .step, .nc, and .toolpath.json files inside _dir.
        Assert.Empty(ExportValidator.ValidateResponse(
            request, new ExportResponse(ExportProtocol.ProtocolVersion, request.CorrelationId, new[] { r1, r2 })));

        // Missing .step on stock 1 must be rejected for format=both.
        ImmutableArray<string> missingStep = ExportValidator.ValidateResponse(
            request, new ExportResponse(ExportProtocol.ProtocolVersion, request.CorrelationId,
                new[] { r1 with { Path = null }, r2 }));
        Assert.Contains(missingStep, v => v.Contains("file path", StringComparison.Ordinal));

        // Missing .nc on stock 2 must be rejected for format=both.
        ImmutableArray<string> missingNc = ExportValidator.ValidateResponse(
            request, new ExportResponse(ExportProtocol.ProtocolVersion, request.CorrelationId,
                new[] { r1, r2 with { GCodePath = null } }));
        Assert.Contains(missingNc, v => v.Contains("G-code file", StringComparison.Ordinal));

        // Duplicate .nc across stocks must be rejected.
        ImmutableArray<string> dupNc = ExportValidator.ValidateResponse(
            request, new ExportResponse(ExportProtocol.ProtocolVersion, request.CorrelationId,
                new[] { r1, r2 with { GCodePath = nc1 } }));
        Assert.Contains(dupNc, v => v.Contains("already reported", StringComparison.Ordinal));

        // Duplicate .toolpath.json across stocks must be rejected.
        ImmutableArray<string> dupTp = ExportValidator.ValidateResponse(
            request, new ExportResponse(ExportProtocol.ProtocolVersion, request.CorrelationId,
                new[] { r1, r2 with { ToolpathJsonPath = tp1 } }));
        Assert.Contains(dupTp, v => v.Contains("already reported", StringComparison.Ordinal));
    }

    [Fact]
    public void Request_and_response_round_trip_cleanly_with_RecognitionProtocol_SharedOptions()
    {
        var laser = LaserExportConfigDto.FromDomain(new LaserExportOptions(
            PostProcessor: PostProcessorKind.Siemens840D,
            Kinematics: LaserKinematicsMode.FiveAxisBevel,
            RotaryAxis: LaserRotaryAxis.A,
            FeedRateMmPerMin: 3600.5,
            RapidRateMmPerMin: 16500.0,
            LeadInLengthMm: 3.25,
            LeadInAngleDeg: 50.0,
            LeadInShape: LeadShape.Arc,
            LeadOutLengthMm: 1.75,
            OvercutLengthMm: 0.3,
            PierceDelayMs: 320,
            ZSafeMm: 42.0,
            CutHeightMm: 1.5,
            MaxBevelAngleDeg: 35.0,
            KerfMm: 1.8,
            EmitToolpathJson: true,
            KerfCompensationEnabled: true));

        ExportRequest originalRequest = BuildRequest(ExportProtocol.FormatBoth, laser);
        byte[] reqBytes = JsonSerializer.SerializeToUtf8Bytes(originalRequest, RecognitionProtocol.SharedOptions);
        ExportRequest? roundTrippedRequest = JsonSerializer.Deserialize<ExportRequest>(
            reqBytes, RecognitionProtocol.SharedOptions);

        Assert.NotNull(roundTrippedRequest);
        Assert.Equal(originalRequest.ProtocolVersion, roundTrippedRequest!.ProtocolVersion);
        Assert.Equal(originalRequest.CorrelationId, roundTrippedRequest.CorrelationId);
        Assert.Equal(ExportProtocol.FormatBoth, roundTrippedRequest.Format);
        Assert.Equal(laser, roundTrippedRequest.Laser);

        ExportStockDto rtStock = Assert.Single(roundTrippedRequest.Stocks);
        Assert.Equal(10, rtStock.StartGapMm);
        Assert.Equal(13, rtStock.HeadTrimMm);
        Assert.Equal(2, rtStock.KerfMm);
        Assert.Equal(150, rtStock.RightClampDeadzoneMm);
        Assert.True(rtStock.AllowClampTailRecovery);
        Assert.Equal("A#1", rtStock.Items[1].CommonCutPartnerId);
        Assert.True(rtStock.Items[2].IsTailPiece);

        string stepPath = WriteNonEmpty("JOB_SQ40_001.step", "ISO-10303-21;");
        string ncPath = WriteNonEmpty("JOB_SQ40_001.nc");
        string tpPath = WriteNonEmpty("JOB_SQ40_001.toolpath.json", "{}");
        ExportToolpathSummaryDto summary = ValidSummary(
            LaserExportOptions.PostSiemens840DKey,
            LaserExportOptions.Kinematics5AxisKey,
            LaserExportOptions.RotaryAxisAKey);

        var originalResponse = new ExportResponse(
            ExportProtocol.ProtocolVersion,
            originalRequest.CorrelationId,
            new[]
            {
                new ExportStockResultDto(
                    1, "JOB_SQ40", ExportProtocol.WrittenStatus, null, stepPath, 3, 3,
                    25, 6000, -20, 20, -20, 20, new[] { "bevel clamped" },
                    GCodePath: ncPath,
                    ToolpathJsonPath: tpPath,
                    ToolpathSummary: summary),
            });

        byte[] respBytes = JsonSerializer.SerializeToUtf8Bytes(originalResponse, RecognitionProtocol.SharedOptions);
        ExportResponse? roundTrippedResponse = JsonSerializer.Deserialize<ExportResponse>(
            respBytes, RecognitionProtocol.SharedOptions);

        Assert.NotNull(roundTrippedResponse);
        Assert.Equal(originalResponse.CorrelationId, roundTrippedResponse!.CorrelationId);
        ExportStockResultDto rtResult = Assert.Single(roundTrippedResponse.Results);
        Assert.Equal(stepPath, rtResult.Path);
        Assert.Equal(ncPath, rtResult.GCodePath);
        Assert.Equal(tpPath, rtResult.ToolpathJsonPath);
        Assert.Equal(summary, rtResult.ToolpathSummary);
        Assert.Empty(ExportValidator.ValidateResponse(roundTrippedRequest, roundTrippedResponse));
    }

    [Fact]
    public void Response_validator_rejects_aliased_duplicate_paths_relative_paths_and_out_of_dir_unrequested_gcode()
    {
        string nc1 = WriteNonEmpty("JOB_001.nc");
        string tp1 = WriteNonEmpty("JOB_001.toolpath.json", "{}");
        string tp2 = WriteNonEmpty("JOB_002.toolpath.json", "{}");
        string aliasedNc1 = Path.Combine(_dir, ".", "JOB_001.nc");

        ExportRequest req2 = BuildRequest(
            ExportProtocol.FormatGCode,
            new LaserExportConfigDto(EmitToolpathJson: true),
            new ExportStockDto(1, "JOB", 6000, new[] { new ExportItemDto("A#1", SourcePath, 0, 500) }),
            new ExportStockDto(2, "JOB", 6000, new[] { new ExportItemDto("A#2", SourcePath, 0, 500) }));

        var aliasedResp = new ExportResponse(
            ExportProtocol.ProtocolVersion,
            req2.CorrelationId,
            new[]
            {
                new ExportStockResultDto(1, "JOB", ExportProtocol.WrittenStatus, null, null, 1, 1,
                    0, 500, -20, 20, -20, 20, Array.Empty<string>(), GCodePath: nc1, ToolpathJsonPath: tp1, ToolpathSummary: ValidSummary()),
                new ExportStockResultDto(2, "JOB", ExportProtocol.WrittenStatus, null, null, 1, 1,
                    0, 500, -20, 20, -20, 20, Array.Empty<string>(), GCodePath: aliasedNc1, ToolpathJsonPath: tp2, ToolpathSummary: ValidSummary()),
            });

        Assert.Contains(
            ExportValidator.ValidateResponse(req2, aliasedResp),
            v => v.Contains("already reported", StringComparison.Ordinal));

        // Relative path rejected even if file exists in CWD.
        var relResp = new ExportResponse(
            ExportProtocol.ProtocolVersion,
            req2.CorrelationId,
            new[]
            {
                new ExportStockResultDto(1, "JOB", ExportProtocol.WrittenStatus, null, null, 1, 1,
                    0, 500, -20, 20, -20, 20, Array.Empty<string>(), GCodePath: "relative.nc", ToolpathJsonPath: tp1, ToolpathSummary: ValidSummary()),
                new ExportStockResultDto(2, "JOB", ExportProtocol.WrittenStatus, null, null, 1, 1,
                    0, 500, -20, 20, -20, 20, Array.Empty<string>(), GCodePath: nc1, ToolpathJsonPath: tp2, ToolpathSummary: ValidSummary()),
            });
        Assert.Contains(
            ExportValidator.ValidateResponse(req2, relResp),
            v => v.Contains("outside the requested output directory", StringComparison.Ordinal));

        // STEP-only request must still reject an out-of-dir GCodePath reported by a rogue worker.
        string step1 = WriteNonEmpty("JOB_SQ40_001.step", "ISO-10303-21;");
        string outsideNc = Path.Combine(_outsideDir, "ROGUE.nc");
        File.WriteAllText(outsideNc, "G21\n");
        ExportRequest stepReq = BuildRequest(ExportProtocol.FormatStep);
        var rogueResp = new ExportResponse(
            ExportProtocol.ProtocolVersion,
            stepReq.CorrelationId,
            new[]
            {
                new ExportStockResultDto(1, "JOB_SQ40", ExportProtocol.WrittenStatus, null, step1, 3, 3,
                    25, 6000, -20, 20, -20, 20, Array.Empty<string>(), GCodePath: outsideNc),
            });
        Assert.Contains(
            ExportValidator.ValidateResponse(stepReq, rogueResp),
            v => v.Contains("outside the requested output directory", StringComparison.Ordinal));
    }
}
