using System.Globalization;
using System.Text.RegularExpressions;
using Argent.Domain.Toolpath;
using Argent.Recognition.Isolation.Export;

namespace Argent.Geometry.IntegrationTests;

/// <summary>
/// End-to-end process-isolated laser G-code &amp; toolpath export tests against the real
/// <c>Argent.Recognition.Worker.exe</c> via <see cref="IsolatedExporter"/>.
/// The test host never loads OCCT — all CAD import, B-Rep contour extraction, toolpath
/// generation, pre-export validation, and G-code post-processing execute in the worker process.
/// </summary>
public sealed class LaserGCodeExportWorkerTests
{
    private static readonly string WorkerPath = Path.Combine(
        TestPaths.RepoRoot, "src", "Argent.Recognition.Worker", "bin", "Release",
        "net10.0-windows", "Argent.Recognition.Worker.exe");

    private static string Fixture(params string[] segments) =>
        Path.Combine(new[] { TestPaths.TestFilesDir }.Concat(segments).ToArray());

    private static IsolatedExporter CreateExporter()
    {
        Assert.True(File.Exists(WorkerPath),
            $"production worker not built — expected '{WorkerPath}' (build Argent.sln + Argent.Recognition.Worker -c Release first)");
        return new IsolatedExporter(new ExportOptions
        {
            WorkerPath = WorkerPath,
            Timeout = TimeSpan.FromMinutes(2),
        });
    }

    private static void AssertValidGCodeSafety(
        string gcode,
        string laserOnCode,
        string laserOffCode,
        char rotaryAxis,
        bool expectBevelAxis,
        double? maxBevelDeg = null)
    {
        Assert.False(string.IsNullOrWhiteSpace(gcode));
        Assert.DoesNotContain("NaN", gcode, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Infinity", gcode, StringComparison.OrdinalIgnoreCase);

        string[] lines = gcode.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        bool laserActive = false;
        int onCount = 0;
        int offCount = 0;
        int cutMoveCount = 0;
        int bevelMoveCount = 0;
        double maxAbsBevelSeen = 0.0;
        double? prevRotary = null;

        var axisRegex = new Regex(@"\b([XYZABC])(-?\d+(?:\.\d+)?)\b", RegexOptions.Compiled);

        foreach (string raw in lines)
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('(') || line.StartsWith(';') || line == "%")
                continue;

            if (line == laserOnCode)
            {
                Assert.False(laserActive, $"Duplicate laser-on '{laserOnCode}' while laser already active.");
                laserActive = true;
                onCount++;
                continue;
            }

            if (line == laserOffCode)
            {
                Assert.True(laserActive, $"Laser-off '{laserOffCode}' emitted while laser was off.");
                laserActive = false;
                offCount++;
                continue;
            }

            if (line.StartsWith("G00 ", StringComparison.Ordinal))
            {
                Assert.False(laserActive, $"Rapid move '{line}' attempted while laser was ON.");
            }
            else if (line.StartsWith("G01 ", StringComparison.Ordinal))
            {
                Assert.True(laserActive, $"Cut move '{line}' attempted while laser was OFF.");
                cutMoveCount++;
            }

            if (line.StartsWith("G00 ", StringComparison.Ordinal) || line.StartsWith("G01 ", StringComparison.Ordinal))
            {
                bool hasB = false;
                foreach (Match m in axisRegex.Matches(line))
                {
                    char letter = m.Groups[1].Value[0];
                    double val = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                    Assert.True(double.IsFinite(val), $"Non-finite axis value on line '{line}'.");

                    if (letter == rotaryAxis)
                    {
                        if (line.StartsWith("G01 ", StringComparison.Ordinal) && prevRotary.HasValue)
                        {
                            double delta = Math.Abs(val - prevRotary.Value);
                            Assert.True(delta <= BeforeExportValidator.MaxRotaryStepDeg + 0.01,
                                $"Rotary jump {delta:F2}° on line '{line}' exceeds limit.");
                        }

                        prevRotary = val;
                    }
                    else if (letter == 'B')
                    {
                        hasB = true;
                        bevelMoveCount++;
                        maxAbsBevelSeen = Math.Max(maxAbsBevelSeen, Math.Abs(val));
                        if (maxBevelDeg.HasValue)
                        {
                            Assert.True(Math.Abs(val) <= maxBevelDeg.Value + 0.05,
                                $"Bevel B={val:F3}° exceeds MaxBevelAngleDeg={maxBevelDeg.Value:F2}° on line '{line}'.");
                        }
                    }
                }

                if (!expectBevelAxis)
                {
                    Assert.False(hasB, $"Unexpected B axis emitted in 4-axis mode on line '{line}'.");
                }
            }
        }

        Assert.False(laserActive, "Program ended with laser still ON.");
        Assert.True(onCount >= 1, "Expected at least one laser-on event.");
        Assert.Equal(onCount, offCount);
        Assert.True(cutMoveCount >= 2, "Expected cutting moves in G-code.");
        if (expectBevelAxis)
            Assert.True(bevelMoveCount >= 2, "Expected B-axis bevel coordinates in 5-axis mode.");
        if (expectBevelAxis && maxBevelDeg.HasValue)
            Assert.True(maxAbsBevelSeen <= maxBevelDeg.Value + 0.05);
    }

    // ============================================================ (a) gcode-only + common cut

    [Fact]
    public async Task GCode_only_export_on_square_miter_common_cut_writes_nc_and_toolpath_json_without_step()
    {
        string partPath = Fixture("40x40x4SquareTubeWorkbenchChasisParts", "naming", "STEP", "P2-40x40x4 x 2.step");
        Assert.True(File.Exists(partPath), $"fixture missing: {partPath}");

        string outDir = Path.Combine(Path.GetTempPath(), "argent-laser-a-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outDir);
        try
        {
            var request = new ExportRequest(
                ProtocolVersion: ExportProtocol.ProtocolVersion,
                CorrelationId: "laser-a",
                OutputDirectory: outDir,
                Stocks: new[]
                {
                    new ExportStockDto(
                        Index: 1,
                        JobId: "SQ40_MITER",
                        StockLengthMm: 6000.0,
                        Items: new[]
                        {
                            new ExportItemDto("P2#1", partPath, StartMm: 10.0, ExpectedLengthMm: 1840.0),
                            // P2 is an X-Z 45°/45° trapezoid: rolling 180° about +X flips +Z/-Z so P2#2's
                            // left 45° miter plane is truly parallel & anti-parallel to P2#1's right miter!
                            new ExportItemDto(
                                "P2#2",
                                partPath,
                                StartMm: 1810.2,
                                ExpectedLengthMm: 1840.0,
                                IsReversed: false,
                                AllowedOverlapBeforeMm: 40.0,
                                RollDegrees: 180.0,
                                CommonCutPartnerId: "P2#1"),
                        },
                        KerfMm: 0.2),
                },
                Format: ExportProtocol.FormatGCode,
                Laser: LaserExportConfigDto.FromDomain(new LaserExportOptions(
                    PostProcessor: PostProcessorKind.GenericIso,
                    Kinematics: LaserKinematicsMode.FourAxis,
                    RotaryAxis: LaserRotaryAxis.C,
                    EmitToolpathJson: true)));

            IReadOnlyList<ExportStockResultDto> results = await CreateExporter().ExportAsync(request);
            ExportStockResultDto stock = Assert.Single(results);

            Assert.Equal(ExportProtocol.WrittenStatus, stock.Status);
            Assert.Null(stock.FailureReason);
            Assert.Null(stock.Path);
            Assert.Empty(Directory.GetFiles(outDir, "*.step"));
            Assert.Empty(Directory.GetFiles(outDir, "*.tmp"));

            Assert.NotNull(stock.GCodePath);
            Assert.NotNull(stock.ToolpathJsonPath);
            Assert.True(File.Exists(stock.GCodePath!));
            Assert.True(File.Exists(stock.ToolpathJsonPath!));
            Assert.NotNull(stock.ToolpathSummary);
            Assert.True(stock.ToolpathSummary!.CommonCutSavedCount >= 1,
                $"Expected shared miter common-cut deduplication, got CommonCutSavedCount={stock.ToolpathSummary.CommonCutSavedCount}");
            Assert.Equal(3, stock.ToolpathSummary.ContourCount); // 4 ends minus 1 shared common cut

            string gcode = await File.ReadAllTextAsync(stock.GCodePath!);
            Assert.StartsWith("%\nO0001\n", gcode, StringComparison.Ordinal);
            Assert.Contains("G90 G21 G17", gcode, StringComparison.Ordinal);
            Assert.Contains("SHARED_COMMON_CUT=P2#2", gcode, StringComparison.Ordinal);
            AssertValidGCodeSafety(gcode, "M03", "M05", 'C', expectBevelAxis: false);

            StockToolpath tp = ToolpathJsonSerializer.Deserialize(await File.ReadAllTextAsync(stock.ToolpathJsonPath!));
            Assert.Equal(StockToolpath.CurrentSchemaVersion, tp.SchemaVersion);
            Assert.Equal(3, tp.OrderedContours.Length);
            Assert.Equal(1, tp.Statistics.CommonCutSavedCount);
            Assert.Contains(tp.OrderedContours, c => c.IsSharedCommonCut && c.CommonCutPartnerId == "P2#2");
        }
        finally
        {
            try { Directory.Delete(outDir, recursive: true); } catch (IOException) { }
        }
    }

    // ============================================================ (b) both + Bochu/FSCUT + 5-axis & coped P3

    [Fact]
    public async Task Both_export_on_round_pipe_5axis_miter_and_coped_P3_with_bochu_fscut()
    {
        string pipeP1 = Fixture("32x2TubeProfileFrame", "naming", "STEP", "P1-32x2-TubeProfile.step");
        string pipeP3 = Fixture("32x2TubeProfileFrame", "naming", "STEP", "P3-32x2-TubeProfile.step");
        Assert.True(File.Exists(pipeP1), $"fixture missing: {pipeP1}");
        Assert.True(File.Exists(pipeP3), $"fixture missing: {pipeP3}");

        string outDir5 = Path.Combine(Path.GetTempPath(), "argent-laser-b5-" + Guid.NewGuid().ToString("N"));
        string outDirCope = Path.Combine(Path.GetTempPath(), "argent-laser-bc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outDir5);
        Directory.CreateDirectory(outDirCope);
        try
        {
            IsolatedExporter exporter = CreateExporter();

            // 1) Round pipe P1 (45°/45° miter) in BOTH format + Bochu/FSCUT + 5-axis bevel mode.
            var req5Axis = new ExportRequest(
                ProtocolVersion: ExportProtocol.ProtocolVersion,
                CorrelationId: "laser-b-5axis",
                OutputDirectory: outDir5,
                Stocks: new[]
                {
                    new ExportStockDto(
                        Index: 1,
                        JobId: "PIPE32_5AX",
                        StockLengthMm: 6000.0,
                        Items: new[] { new ExportItemDto("P1#1", pipeP1, StartMm: 10.0, ExpectedLengthMm: 682.0) }),
                },
                Format: ExportProtocol.FormatBoth,
                Laser: LaserExportConfigDto.FromDomain(new LaserExportOptions(
                    PostProcessor: PostProcessorKind.BochuFscut,
                    Kinematics: LaserKinematicsMode.FiveAxisBevel,
                    RotaryAxis: LaserRotaryAxis.C,
                    MaxBevelAngleDeg: 45.0,
                    EmitToolpathJson: true)));

            ExportStockResultDto stock5 = Assert.Single(await exporter.ExportAsync(req5Axis));
            Assert.Equal(ExportProtocol.WrittenStatus, stock5.Status);
            Assert.NotNull(stock5.Path);
            Assert.NotNull(stock5.GCodePath);
            Assert.NotNull(stock5.ToolpathJsonPath);
            Assert.True(File.Exists(stock5.Path!));
            Assert.True(File.Exists(stock5.GCodePath!));
            Assert.True(File.Exists(stock5.ToolpathJsonPath!));
            Assert.Empty(Directory.GetFiles(outDir5, "*.tmp"));

            Assert.NotNull(stock5.ToolpathSummary);
            Assert.Equal("bochu-fscut", stock5.ToolpathSummary!.PostProcessor);
            Assert.Equal("5axis", stock5.ToolpathSummary.Kinematics);
            Assert.InRange(stock5.ToolpathSummary.MaxBevelAngleDeg, 44.5, 45.05);

            string gcode5 = await File.ReadAllTextAsync(stock5.GCodePath!);
            Assert.Contains("M10\n", gcode5, StringComparison.Ordinal);
            Assert.Contains("M11\n", gcode5, StringComparison.Ordinal);
            Assert.Contains(" B", gcode5, StringComparison.Ordinal);
            AssertValidGCodeSafety(gcode5, "M10", "M11", 'C', expectBevelAxis: true, maxBevelDeg: 45.0);

            // 2) Coped round pipe P3 in BOTH format + Bochu/FSCUT + 4-axis mode (curved saddle end cuts).
            var reqCope = new ExportRequest(
                ProtocolVersion: ExportProtocol.ProtocolVersion,
                CorrelationId: "laser-b-cope",
                OutputDirectory: outDirCope,
                Stocks: new[]
                {
                    new ExportStockDto(
                        Index: 1,
                        JobId: "PIPE32_COPE",
                        StockLengthMm: 6000.0,
                        Items: new[] { new ExportItemDto("P3#1", pipeP3, StartMm: 10.0, ExpectedLengthMm: 790.569) }),
                },
                Format: ExportProtocol.FormatBoth,
                Laser: LaserExportConfigDto.FromDomain(new LaserExportOptions(
                    PostProcessor: PostProcessorKind.BochuFscut,
                    Kinematics: LaserKinematicsMode.FourAxis,
                    RotaryAxis: LaserRotaryAxis.C,
                    EmitToolpathJson: true)));

            ExportStockResultDto stockCope = Assert.Single(await exporter.ExportAsync(reqCope));
            Assert.Equal(ExportProtocol.WrittenStatus, stockCope.Status);
            Assert.NotNull(stockCope.Path);
            Assert.NotNull(stockCope.GCodePath);
            Assert.NotNull(stockCope.ToolpathJsonPath);
            Assert.True(File.Exists(stockCope.Path!));
            Assert.True(File.Exists(stockCope.GCodePath!));
            Assert.True(File.Exists(stockCope.ToolpathJsonPath!));
            Assert.Contains(stockCope.Warnings, w => w.Contains("flattened to 0 deg", StringComparison.OrdinalIgnoreCase));

            string gcodeCope = await File.ReadAllTextAsync(stockCope.GCodePath!);
            AssertValidGCodeSafety(gcodeCope, "M10", "M11", 'C', expectBevelAxis: false);
        }
        finally
        {
            try { Directory.Delete(outDir5, recursive: true); } catch (IOException) { }
            try { Directory.Delete(outDirCope, recursive: true); } catch (IOException) { }
        }
    }

    // ============================================================ (c) Siemens 840D on rect + open profiles + no toolpath.json

    [Fact]
    public async Task Siemens_840D_export_on_rect_and_open_profiles_omits_toolpath_json_when_disabled()
    {
        string rectP1 = Fixture("60x40x3.2RectangularTubeStairChasisParts", "naming", "STEP", "P1-40x60x3.2 x 2.step");
        string chanP1 = Fixture("U profile - 80x8", "STEP", "P1-C channel 80 X 8 x 860.step");
        string angP1 = Fixture("L Profile", "STEP", "P1-L L110X110X9(1)[11].step");
        string ibmP1 = Fixture("I Profile", "STEP", "P1-Hea HE100A(1)[1].step");

        string outDir = Path.Combine(Path.GetTempPath(), "argent-laser-c-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outDir);
        try
        {
            var request = new ExportRequest(
                ProtocolVersion: ExportProtocol.ProtocolVersion,
                CorrelationId: "laser-c-siemens",
                OutputDirectory: outDir,
                Stocks: new[]
                {
                    new ExportStockDto(1, "RECT60", 6000.0, new[] { new ExportItemDto("R1#1", rectP1, 10.0, 3460.0) }),
                    new ExportStockDto(1, "CHAN80", 6000.0, new[] { new ExportItemDto("U1#1", chanP1, 10.0, 860.0) }),
                    new ExportStockDto(1, "ANG110", 6000.0, new[] { new ExportItemDto("L1#1", angP1, 10.0, 1700.0) }),
                    new ExportStockDto(1, "IBEAM100", 6000.0, new[] { new ExportItemDto("I1#1", ibmP1, 10.0, 900.0) }),
                },
                Format: ExportProtocol.FormatGCode,
                Laser: LaserExportConfigDto.FromDomain(new LaserExportOptions(
                    PostProcessor: PostProcessorKind.Siemens840D,
                    Kinematics: LaserKinematicsMode.FourAxis,
                    RotaryAxis: LaserRotaryAxis.A,
                    PierceDelayMs: 250,
                    EmitToolpathJson: false)));

            IReadOnlyList<ExportStockResultDto> results = await CreateExporter().ExportAsync(request);
            Assert.Equal(4, results.Count);

            Assert.Empty(Directory.GetFiles(outDir, "*.step"));
            Assert.Empty(Directory.GetFiles(outDir, "*.toolpath.json"));
            Assert.Empty(Directory.GetFiles(outDir, "*.tmp"));

            foreach (ExportStockResultDto stock in results)
            {
                Assert.Equal(ExportProtocol.WrittenStatus, stock.Status);
                Assert.Null(stock.FailureReason);
                Assert.Null(stock.Path);
                Assert.Null(stock.ToolpathJsonPath);
                Assert.NotNull(stock.GCodePath);
                Assert.True(File.Exists(stock.GCodePath!));
                Assert.NotNull(stock.ToolpathSummary);
                Assert.Equal("siemens-840d", stock.ToolpathSummary!.PostProcessor);
                Assert.Equal("A", stock.ToolpathSummary.RotaryAxis);

                string gcode = await File.ReadAllTextAsync(stock.GCodePath!);
                Assert.StartsWith("; ", gcode, StringComparison.Ordinal);
                Assert.Contains("G90 G71 G64", gcode, StringComparison.Ordinal);
                Assert.Contains("G04 F0.250", gcode, StringComparison.Ordinal);
                AssertValidGCodeSafety(gcode, "M03", "M05", 'A', expectBevelAxis: false);
            }
        }
        finally
        {
            try { Directory.Delete(outDir, recursive: true); } catch (IOException) { }
        }
    }

    // ============================================================ (d) Fail-closed pre-export bevel gate

    [Fact]
    public async Task Fail_closed_5axis_bevel_overswing_fails_stock_and_deletes_all_artifacts()
    {
        string partPath = Fixture("40x40x4SquareTubeWorkbenchChasisParts", "naming", "STEP", "P2-40x40x4 x 2.step");
        string outDir = Path.Combine(Path.GetTempPath(), "argent-laser-d-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outDir);
        try
        {
            // Pre-seed stale artifacts under target names — none may survive a fail-closed failure.
            string stem = Path.Combine(outDir, "BEVEL_FAIL_001");
            await File.WriteAllTextAsync(stem + ".step", "stale step");
            await File.WriteAllTextAsync(stem + ".nc", "stale nc");
            await File.WriteAllTextAsync(stem + ".toolpath.json", "stale json");
            await File.WriteAllTextAsync(stem + ".nc.tmp", "stale tmp");

            var request = new ExportRequest(
                ProtocolVersion: ExportProtocol.ProtocolVersion,
                CorrelationId: "laser-d-fail",
                OutputDirectory: outDir,
                Stocks: new[]
                {
                    new ExportStockDto(1, "BEVEL_FAIL", 6000.0, new[]
                    {
                        new ExportItemDto("P2#1", partPath, StartMm: 10.0, ExpectedLengthMm: 1840.0),
                    }),
                },
                Format: ExportProtocol.FormatBoth,
                Laser: LaserExportConfigDto.FromDomain(new LaserExportOptions(
                    PostProcessor: PostProcessorKind.GenericIso,
                    Kinematics: LaserKinematicsMode.FiveAxisBevel,
                    MaxBevelAngleDeg: 10.0, // 45° miter exceeds 10° limit!
                    EmitToolpathJson: true)));

            ExportStockResultDto stock = Assert.Single(await CreateExporter().ExportAsync(request));

            Assert.Equal(ExportProtocol.FailedStatus, stock.Status);
            Assert.NotNull(stock.FailureReason);
            Assert.Contains("bevel", stock.FailureReason!, StringComparison.OrdinalIgnoreCase);
            Assert.Null(stock.Path);
            Assert.Null(stock.GCodePath);
            Assert.Null(stock.ToolpathJsonPath);
            Assert.Null(stock.ToolpathSummary);

            Assert.Empty(Directory.GetFiles(outDir, "*.step"));
            Assert.Empty(Directory.GetFiles(outDir, "*.nc"));
            Assert.Empty(Directory.GetFiles(outDir, "*.toolpath.json"));
            Assert.Empty(Directory.GetFiles(outDir, "*.tmp"));
        }
        finally
        {
            try { Directory.Delete(outDir, recursive: true); } catch (IOException) { }
        }
    }

    // ============================================================ (e) Head trim + clamp deadzone + tail piece

    [Fact]
    public async Task Head_trim_clamp_deadzone_and_tail_piece_work_end_to_end_via_worker()
    {
        string partPath = Fixture("40x40x4SquareTubeWorkbenchChasisParts", "naming", "STEP", "P1-40x40x4 x 2.step");
        string outDirOk = Path.Combine(Path.GetTempPath(), "argent-laser-e1-" + Guid.NewGuid().ToString("N"));
        string outDirFail = Path.Combine(Path.GetTempPath(), "argent-laser-e2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outDirOk);
        Directory.CreateDirectory(outDirFail);
        try
        {
            IsolatedExporter exporter = CreateExporter();

            // 1) Valid stock: 1000 mm bar, StartGap=10, HeadTrim=5 -> head trim at X=15;
            //    RightClampDeadzone=120 -> cuttable zone ends at X=880;
            //    A#1 at [20, 280], tail piece A#2 at [740, 1000] (IsTailPiece=true suppresses rear raw end at X=1000).
            var reqOk = new ExportRequest(
                ProtocolVersion: ExportProtocol.ProtocolVersion,
                CorrelationId: "laser-e-ok",
                OutputDirectory: outDirOk,
                Stocks: new[]
                {
                    new ExportStockDto(
                        Index: 1,
                        JobId: "CLAMP_TAIL",
                        StockLengthMm: 1000.0,
                        Items: new[]
                        {
                            new ExportItemDto("A#1", partPath, StartMm: 20.0, ExpectedLengthMm: 260.0),
                            new ExportItemDto("A#2", partPath, StartMm: 740.0, ExpectedLengthMm: 260.0, IsTailPiece: true),
                        },
                        StartGapMm: 10.0,
                        HeadTrimMm: 5.0,
                        KerfMm: 1.5,
                        RightClampDeadzoneMm: 120.0,
                        AllowClampTailRecovery: true),
                },
                Format: ExportProtocol.FormatGCode,
                Laser: LaserExportConfigDto.FromDomain(new LaserExportOptions(
                    PostProcessor: PostProcessorKind.GenericIso,
                    Kinematics: LaserKinematicsMode.FourAxis,
                    EmitToolpathJson: true)));

            ExportStockResultDto okStock = Assert.Single(await exporter.ExportAsync(reqOk));
            Assert.Equal(ExportProtocol.WrittenStatus, okStock.Status);
            Assert.NotNull(okStock.GCodePath);
            Assert.NotNull(okStock.ToolpathJsonPath);

            StockToolpath tp = ToolpathJsonSerializer.Deserialize(await File.ReadAllTextAsync(okStock.ToolpathJsonPath!));
            Assert.Equal(1.5, tp.KerfMm, 3);
            Assert.Equal(5.0, tp.HeadTrimMm, 3);
            Assert.Equal(120.0, tp.RightClampDeadzoneMm, 3);

            // 1 head-trim cutoff + 2 cuts for A#1 + 1 left cut for tail piece A#2 (rear end suppressed) = 4 contours.
            Assert.Equal(4, tp.OrderedContours.Length);
            Assert.Equal(CommonCutDeduplicator.HeadTrimContourId, tp.OrderedContours[0].ContourId);
            Assert.InRange(tp.OrderedContours[0].PiercePoint.WorldXMm, 13.0, 17.5);
            Assert.DoesNotContain(tp.OrderedContours, c => c.PartInstanceId == "A#2" && c.Kind == ContourKind.EndCutRight);

            // No move anywhere penetrates the right clamp deadzone (X <= 880.5 mm).
            foreach (ToolpathContour c in tp.OrderedContours)
            {
                Assert.True(c.PiercePoint.WorldXMm <= 880.5, $"Pierce penetrated deadzone: {c.PiercePoint.WorldXMm:F2}");
                Assert.All(c.Moves, m => Assert.True(m.Target.WorldXMm <= 880.5,
                    $"Move penetrated deadzone: {m.Target.WorldXMm:F2}"));
            }

            string gcode = await File.ReadAllTextAsync(okStock.GCodePath!);
            AssertValidGCodeSafety(gcode, "M03", "M05", 'C', expectBevelAxis: false);

            // 2) Negative control: same placement with IsTailPiece=false attempts to cut at X=1000 inside deadzone -> fail-closed!
            var reqFail = new ExportRequest(
                ProtocolVersion: ExportProtocol.ProtocolVersion,
                CorrelationId: "laser-e-deadzone-fail",
                OutputDirectory: outDirFail,
                Stocks: new[]
                {
                    new ExportStockDto(
                        Index: 1,
                        JobId: "CLAMP_FAIL",
                        StockLengthMm: 1000.0,
                        Items: new[]
                        {
                            new ExportItemDto("A#1", partPath, StartMm: 20.0, ExpectedLengthMm: 260.0),
                            new ExportItemDto("A#2", partPath, StartMm: 740.0, ExpectedLengthMm: 260.0, IsTailPiece: false),
                        },
                        RightClampDeadzoneMm: 120.0),
                },
                Format: ExportProtocol.FormatGCode,
                Laser: LaserExportConfigDto.FromDomain(LaserExportOptions.Default));

            ExportStockResultDto failStock = Assert.Single(await exporter.ExportAsync(reqFail));
            Assert.Equal(ExportProtocol.FailedStatus, failStock.Status);
            Assert.NotNull(failStock.FailureReason);
            Assert.Contains("deadzone", failStock.FailureReason!, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(Directory.GetFiles(outDirFail, "*.nc"));
            Assert.Empty(Directory.GetFiles(outDirFail, "*.toolpath.json"));
            Assert.Empty(Directory.GetFiles(outDirFail, "*.tmp"));
        }
        finally
        {
            try { Directory.Delete(outDirOk, recursive: true); } catch (IOException) { }
            try { Directory.Delete(outDirFail, recursive: true); } catch (IOException) { }
        }
    }

    // ============================================================ (f) Stale cross-format cleanup & crossing-miter guard

    [Fact]
    public async Task Switching_export_format_cleans_up_stale_sibling_artifacts_in_same_output_directory()
    {
        string partPath = Fixture("40x40x4SquareTubeWorkbenchChasisParts", "naming", "STEP", "P1-40x40x4 x 2.step");
        string outDir = Path.Combine(Path.GetTempPath(), "argent-laser-stale-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outDir);
        try
        {
            IsolatedExporter exporter = CreateExporter();
            ExportStockDto[] stocks =
            {
                new(1, "STALE_CHECK", 6000.0, new[] { new ExportItemDto("P1#1", partPath, 10.0, 260.0) }),
            };

            // 1. Export BOTH -> .step, .nc, .toolpath.json all exist.
            var resBoth = Assert.Single(await exporter.ExportAsync(new ExportRequest(
                ExportProtocol.ProtocolVersion, "stale-1", outDir, stocks,
                Format: ExportProtocol.FormatBoth,
                Laser: LaserExportConfigDto.FromDomain(LaserExportOptions.Default))));
            Assert.Equal(ExportProtocol.WrittenStatus, resBoth.Status);
            Assert.Single(Directory.GetFiles(outDir, "*.step"));
            Assert.Single(Directory.GetFiles(outDir, "*.nc"));
            Assert.Single(Directory.GetFiles(outDir, "*.toolpath.json"));

            // 2. Re-export GCODE-ONLY in same folder -> stale .step MUST be deleted!
            var resGCode = Assert.Single(await exporter.ExportAsync(new ExportRequest(
                ExportProtocol.ProtocolVersion, "stale-2", outDir, stocks,
                Format: ExportProtocol.FormatGCode,
                Laser: LaserExportConfigDto.FromDomain(LaserExportOptions.Default))));
            Assert.Equal(ExportProtocol.WrittenStatus, resGCode.Status);
            Assert.Empty(Directory.GetFiles(outDir, "*.step"));
            Assert.Single(Directory.GetFiles(outDir, "*.nc"));
            Assert.Single(Directory.GetFiles(outDir, "*.toolpath.json"));

            // 3. Re-export STEP-ONLY in same folder -> stale .nc and .toolpath.json MUST be deleted!
            var resStep = Assert.Single(await exporter.ExportAsync(new ExportRequest(
                ExportProtocol.ProtocolVersion, "stale-3", outDir, stocks,
                Format: ExportProtocol.FormatStep)));
            Assert.Equal(ExportProtocol.WrittenStatus, resStep.Status);
            Assert.Single(Directory.GetFiles(outDir, "*.step"));
            Assert.Empty(Directory.GetFiles(outDir, "*.nc"));
            Assert.Empty(Directory.GetFiles(outDir, "*.toolpath.json"));
        }
        finally
        {
            try { Directory.Delete(outDir, recursive: true); } catch (IOException) { }
        }
    }

    // ============================================================ (g) Coped I-beam P3 5-axis STEP & IGES + Open-Profile HeadTrim

    [Fact]
    public async Task Coped_IBeam_P3_STEP_and_IGES_export_cleanly_in_5axis_mode_with_3pass_head_trim()
    {
        string stepPath = Fixture("I Profile", "STEP", "P3-Hea HE100A(1)[5].step");
        string igesPath = Fixture("I Profile", "IGES", "P3-Hea HE100A(1)[5].igs");
        Assert.True(File.Exists(stepPath), $"fixture missing: {stepPath}");
        Assert.True(File.Exists(igesPath), $"fixture missing: {igesPath}");

        string outDir = Path.Combine(Path.GetTempPath(), "argent-laser-ibeam-p3-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outDir);
        try
        {
            var request = new ExportRequest(
                ProtocolVersion: ExportProtocol.ProtocolVersion,
                CorrelationId: "laser-ibeam-p3-5axis",
                OutputDirectory: outDir,
                Stocks: new[]
                {
                    new ExportStockDto(
                        Index: 1,
                        JobId: "IBEAM_P3_STEP",
                        StockLengthMm: 6000.0,
                        Items: new[] { new ExportItemDto("P3S#1", stepPath, StartMm: 30.0, ExpectedLengthMm: 1693.235) },
                        StartGapMm: 5.0,
                        HeadTrimMm: 10.0),
                    new ExportStockDto(
                        Index: 2,
                        JobId: "IBEAM_P3_IGES",
                        StockLengthMm: 6000.0,
                        Items: new[] { new ExportItemDto("P3I#1", igesPath, StartMm: 30.0, ExpectedLengthMm: 1693.235) },
                        StartGapMm: 5.0,
                        HeadTrimMm: 10.0),
                },
                Format: ExportProtocol.FormatGCode,
                Laser: LaserExportConfigDto.FromDomain(new LaserExportOptions(
                    PostProcessor: PostProcessorKind.GenericIso,
                    Kinematics: LaserKinematicsMode.FiveAxisBevel,
                    RotaryAxis: LaserRotaryAxis.C,
                    MaxBevelAngleDeg: 65.0, // True P3 miter bevel is ~61.93°; zero bogus 90° cope bevels!
                    EmitToolpathJson: true)));

            IReadOnlyList<ExportStockResultDto> results = await CreateExporter().ExportAsync(request);
            Assert.Equal(2, results.Count);

            foreach (ExportStockResultDto stock in results)
            {
                Assert.Equal(ExportProtocol.WrittenStatus, stock.Status);
                Assert.Null(stock.FailureReason);
                Assert.NotNull(stock.GCodePath);
                Assert.NotNull(stock.ToolpathJsonPath);
                Assert.True(File.Exists(stock.GCodePath!));
                Assert.True(File.Exists(stock.ToolpathJsonPath!));

                Assert.NotNull(stock.ToolpathSummary);
                Assert.InRange(stock.ToolpathSummary!.MaxBevelAngleDeg, 60.0, 64.0);

                string gcode = await File.ReadAllTextAsync(stock.GCodePath!);
                AssertValidGCodeSafety(gcode, "M03", "M05", 'C', expectBevelAxis: true, maxBevelDeg: 65.0);

                StockToolpath tp = ToolpathJsonSerializer.Deserialize(await File.ReadAllTextAsync(stock.ToolpathJsonPath!));
                // 3 separate head-trim passes (+Z flange, +Y web, -Z flange) + 6 end cuts = 9 contours.
                Assert.Equal(9, tp.OrderedContours.Length);
                var headTrims = tp.OrderedContours.Where(c => c.PartInstanceId == CommonCutDeduplicator.HeadTrimPartInstanceId).ToList();
                Assert.Equal(3, headTrims.Count);
                Assert.All(headTrims, ht => Assert.False(ht.IsClosed));
            }
        }
        finally
        {
            try { Directory.Delete(outDir, recursive: true); } catch (IOException) { }
        }
    }
}
