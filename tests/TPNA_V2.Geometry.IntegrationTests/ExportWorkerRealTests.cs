using System.Diagnostics;
using System.Text.Json;
using TPNA_V2.Recognition.Isolation.Export;
using TPNA_V2.Recognition.Isolation.Protocol;

namespace TPNA_V2.Geometry.IntegrationTests;

/// <summary>
/// REAL-worker export tests: the production TPNA_V2.Recognition.Worker executable writes
/// STEP stock files from the transformed original part solids. The test process NEVER loads
/// OCCT — it stages a request, launches the worker and asserts on the returned JSON and the
/// produced file.
/// </summary>
public class ExportWorkerRealTests
{
    private static readonly string WorkerPath = Path.Combine(
        TestPaths.RepoRoot, "src", "TPNA_V2.Recognition.Worker", "bin", "Release",
        "net8.0-windows7.0", "TPNA_V2.Recognition.Worker.exe");

    private static readonly string PartPath = Path.Combine(
        TestPaths.TestFilesDir, "40x40x4SquareTubeWorkbenchChasisParts", "naming", "STEP",
        "P1-40x40x4 x 2.step");

    [Fact]
    public void The_worker_exports_two_placements_into_one_step_stock()
    {
        Assert.True(File.Exists(WorkerPath),
            $"production worker not built — expected '{WorkerPath}' (build TPNA_V2.sln -c Release first)");
        Assert.True(File.Exists(PartPath), $"approved fixture missing: '{PartPath}'");

        string dir = Path.Combine(Path.GetTempPath(), "tpna-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string req = Path.Combine(dir, "request.json");
            string resp = Path.Combine(dir, "response.json");
            string outDir = Path.Combine(dir, "stocks");
            Directory.CreateDirectory(outDir);

            var request = new ExportRequest(ExportProtocol.ProtocolVersion, "corr-1", outDir, new[]
            {
                new ExportStockDto(1, "JOB", 6000, new[]
                {
                    new ExportItemDto("A#1", PartPath, 0, 260),
                    new ExportItemDto("A#2", PartPath, 300, 260),
                }),
            });
            File.WriteAllBytes(req, JsonSerializer.SerializeToUtf8Bytes(request, RecognitionProtocol.SharedOptions));

            var psi = new ProcessStartInfo { FileName = WorkerPath, UseShellExecute = false, CreateNoWindow = true };
            psi.ArgumentList.Add("--export");
            psi.ArgumentList.Add(req);
            psi.ArgumentList.Add("--response");
            psi.ArgumentList.Add(resp);

            using var p = Process.Start(psi)!;
            Assert.True(p.WaitForExit(120_000), "worker did not exit");
            Assert.Equal(0, p.ExitCode);

            var response = JsonSerializer.Deserialize<ExportResponse>(
                File.ReadAllBytes(resp), RecognitionProtocol.SharedOptions)!;
            var stock = Assert.Single(response.Results);

            Assert.Equal(ExportProtocol.ProtocolVersion, response.ProtocolVersion);
            Assert.Equal("corr-1", response.CorrelationId);
            Assert.Equal(ExportProtocol.WrittenStatus, stock.Status);
            Assert.Null(stock.FailureReason);
            Assert.Equal(2, stock.PlacedCount);
            Assert.Equal(2, stock.SolidCount);
            Assert.NotNull(stock.Path);
            Assert.True(File.Exists(stock.Path), $"exported STEP file missing: '{stock.Path}'");
            // The atomic write must not leave its staging file behind.
            Assert.Empty(Directory.GetFiles(outDir, "*.tmp"));

            // Structure: the two placements are laid out in the canonical stock frame, one
            // planned length apart plus the 40 mm modelled gap.
            Assert.Equal(560, stock.BBoxXMax - stock.BBoxXMin, 1);
            Assert.Equal(0, stock.BBoxXMin, 1);
            Assert.Equal(260, stock.BBoxXMax - stock.BBoxXMin - 300, 1);

            // Section centred on the stock axis (40x40 square tube).
            Assert.Equal(0, stock.BBoxYMin + stock.BBoxYMax, 1);
            Assert.Equal(0, stock.BBoxZMin + stock.BBoxZMax, 1);
            Assert.Equal(40, stock.BBoxYMax - stock.BBoxYMin, 1);
            Assert.Equal(40, stock.BBoxZMax - stock.BBoxZMin, 1);

            // The parent's own validator accepts the worker's answer.
            Assert.Empty(ExportValidator.ValidateResponse(request, response));
        }
        finally
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
                // Diagnostic temp contents only.
            }
        }
    }

    [Fact]
    public void A_failing_stock_leaves_no_step_and_no_tmp_behind()
    {
        Assert.True(File.Exists(WorkerPath),
            $"production worker not built — expected '{WorkerPath}' (build TPNA_V2.sln -c Release first)");
        Assert.True(File.Exists(PartPath), $"approved fixture missing: '{PartPath}'");

        string dir = Path.Combine(Path.GetTempPath(), "tpna-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string resp = Path.Combine(dir, "response.json");
            string outDir = Path.Combine(dir, "stocks");
            Directory.CreateDirectory(outDir);

            // A crashed earlier run can leave BOTH a truncated final file and its temp file
            // under the name this stock will use. Neither may survive a failed run.
            string expected = Path.Combine(outDir, "JOB_002.step");
            File.WriteAllText(expected, "ISO-10303-21; stale");
            File.WriteAllText(expected + ".tmp", "ISO-10303-21; stale temp");

            // Planned length 265 mm for a 260 mm part: 5 mm off, past the 1 mm hard gate.
            var request = new ExportRequest(ExportProtocol.ProtocolVersion, "corr-2", outDir, new[]
            {
                new ExportStockDto(2, "JOB", 6000, new[]
                {
                    new ExportItemDto("A#1", PartPath, 0, 265),
                }),
            });

            ExportResponse response = RunWorker(dir, request, resp);
            var stock = Assert.Single(response.Results);

            Assert.Equal(ExportProtocol.FailedStatus, stock.Status);
            Assert.NotNull(stock.FailureReason);
            Assert.Contains("planned length 265.000", stock.FailureReason!, StringComparison.Ordinal);
            Assert.Null(stock.Path);

            // Fail-closed: no deliverable and no temp file left under any name.
            Assert.Empty(Directory.GetFiles(outDir, "*.step"));
            Assert.Empty(Directory.GetFiles(outDir, "*.tmp"));
        }
        finally
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
                // Diagnostic temp contents only.
            }
        }
    }

    [Fact]
    public void The_worker_exports_a_coped_round_pipe_without_a_ray_scan_timeout()
    {
        // The PIPE fixture's P3 is a coped round pipe. Its recognition is parametric and
        // fast, but export used to re-measure the section with the 360-ray classifier:
        // ~0.8 s per ray on this solid, so a stock never finished inside a reasonable
        // budget. A round section is rotation-invariant, so the scan's only extra output
        // (the profile angle) is meaningless — export must take the parametric section.
        Assert.True(File.Exists(WorkerPath),
            $"production worker not built — expected '{WorkerPath}' (build TPNA_V2.sln -c Release first)");
        string part = Path.Combine(
            TestPaths.TestFilesDir, "32x2TubeProfileFrame", "naming", "STEP", "P3-32x2-TubeProfile.step");
        Assert.True(File.Exists(part), $"approved fixture missing: '{part}'");

        string dir = Path.Combine(Path.GetTempPath(), "tpna-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string resp = Path.Combine(dir, "response.json");
            string outDir = Path.Combine(dir, "stocks");
            Directory.CreateDirectory(outDir);

            // One placement of the 790.569 mm coped body. The 60 s bound is far above the
            // parametric cost (~1 s) and far below the old scan (>5 min).
            var request = new ExportRequest(ExportProtocol.ProtocolVersion, "corr-pipe", outDir, new[]
            {
                new ExportStockDto(1, "PIPE", 6000, new[]
                {
                    new ExportItemDto("P3#1", part, 0, 790.569),
                }),
            });

            ExportResponse response = RunWorker(dir, request, resp, timeoutMs: 60_000);
            var stock = Assert.Single(response.Results);

            Assert.Equal(ExportProtocol.WrittenStatus, stock.Status);
            Assert.Null(stock.FailureReason);
            Assert.Equal(1, stock.SolidCount);
            Assert.InRange(stock.BBoxXMax - stock.BBoxXMin, 789.569, 791.569);

            // Round section: the exported body is centred on the stock axis. (Its bbox is
            // wider than the nominal 32 mm OD because the cope patches belong to the solid;
            // the section SHAPE is not what this regression pins.)
            Assert.Equal(0, stock.BBoxYMin + stock.BBoxYMax, 0.5);
            Assert.Equal(0, stock.BBoxZMin + stock.BBoxZMax, 0.5);
        }
        finally
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
                // Diagnostic temp contents only.
            }
        }
    }

    [Fact]
    public void The_worker_exports_a_mitered_pipe_at_its_measured_span()
    {
        // P1 is a 45/45 mitered Ø32 pipe: measured span 682.000. BRepBndLib reports
        // 695.576 because it follows the untrimmed UV rectangle of the two trimmed cut
        // faces (an OCCT/wrapper artifact — dense edge sampling and the volume both say
        // 682). The exporter must validate the TRUE stations, never the box.
        Assert.True(File.Exists(WorkerPath),
            $"production worker not built — expected '{WorkerPath}' (build TPNA_V2.sln -c Release first)");
        string part = Path.Combine(
            TestPaths.TestFilesDir, "32x2TubeProfileFrame", "naming", "STEP", "P1-32x2-TubeProfile.step");
        Assert.True(File.Exists(part), $"approved fixture missing: '{part}'");

        string dir = Path.Combine(Path.GetTempPath(), "tpna-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string resp = Path.Combine(dir, "response.json");
            string outDir = Path.Combine(dir, "stocks");
            Directory.CreateDirectory(outDir);

            var request = new ExportRequest(ExportProtocol.ProtocolVersion, "corr-miter", outDir, new[]
            {
                new ExportStockDto(1, "PIPE", 6000, new[]
                {
                    new ExportItemDto("P1#1", part, 0, 682.000),
                }),
            });

            ExportResponse response = RunWorker(dir, request, resp, timeoutMs: 60_000);
            var stock = Assert.Single(response.Results);

            Assert.Equal(ExportProtocol.WrittenStatus, stock.Status);
            Assert.Null(stock.FailureReason);
            Assert.Equal(1, stock.SolidCount);
            // True axial stations, not the bbox artifact.
            Assert.InRange(stock.BBoxXMax - stock.BBoxXMin, 681.9, 682.1);
            Assert.InRange(stock.BBoxXMin, -0.1, 0.1);
        }
        finally
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
                // Diagnostic temp contents only.
            }
        }
    }

    private static ExportResponse RunWorker(string dir, ExportRequest request, string resp, int timeoutMs = 120_000)
    {
        string req = Path.Combine(dir, "request.json");
        File.WriteAllBytes(req, JsonSerializer.SerializeToUtf8Bytes(request, RecognitionProtocol.SharedOptions));

        var psi = new ProcessStartInfo { FileName = WorkerPath, UseShellExecute = false, CreateNoWindow = true };
        psi.ArgumentList.Add("--export");
        psi.ArgumentList.Add(req);
        psi.ArgumentList.Add("--response");
        psi.ArgumentList.Add(resp);

        using var p = Process.Start(psi)!;
        bool exited = p.WaitForExit(timeoutMs);
        if (!exited)
        {
            try
            {
                p.Kill(entireProcessTree: true);
                p.WaitForExit(10_000);
            }
            catch (InvalidOperationException)
            {
                // Already gone between the timeout and the kill.
            }

            Assert.Fail($"worker did not exit within {timeoutMs} ms — export is still scanning");
        }

        Assert.Equal(0, p.ExitCode);

        return JsonSerializer.Deserialize<ExportResponse>(
            File.ReadAllBytes(resp), RecognitionProtocol.SharedOptions)!;
    }
}
