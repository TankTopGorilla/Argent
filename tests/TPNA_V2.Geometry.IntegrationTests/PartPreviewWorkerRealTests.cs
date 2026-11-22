using System.Diagnostics;
using System.Text.Json;
using TPNA_V2.Recognition.Isolation.Export;

namespace TPNA_V2.Geometry.IntegrationTests;

/// <summary>
/// REAL-worker tests for the <c>--preview</c> verb: one SOURCE part (not a placed solid), tessellated
/// so the import dialog can draw a part that has not been nested.
///
/// <para><b>Why the test host drives the executable.</b> The desktop may never reference OCCT
/// (<c>TPNA_V2.Desktop</c> has zero <c>PackageReference</c>), so the only thing worth testing is the
/// exchange the desktop will actually perform: launch the production worker, read the JSON it
/// writes, and parse it with the SAME <see cref="PreviewMeshJson"/> the view uses. Every test here
/// therefore asserts on process behaviour and payload content, never on an in-process CAD object.</para>
///
/// <para><b>What a triangle count alone would not prove.</b> A mesh of the wrong solid also has
/// triangles, so the fixture test cross-checks the mesh's extent along the part's own long axis
/// against the length the RECOGNISER measured from the same file.</para>
/// </summary>
public class PartPreviewWorkerRealTests
{
    private static readonly string WorkerPath = Path.Combine(
        TestPaths.RepoRoot, "src", "TPNA_V2.Recognition.Worker", "bin", "Release",
        "net10.0-windows", "TPNA_V2.Recognition.Worker.exe");

    /// <summary>P1 of the U fixture: a C channel 80x8, 860 mm long, with 30 degree mitred ends.</summary>
    private static readonly string ChannelPartPath = Path.Combine(
        TestPaths.TestFilesDir, "U profile - 80x8", "STEP", "P1-C channel 80 X 8 x 860.step");

    /// <summary>The same part exported to IGES — its twin. Recognition refuses the U fixture's IGES
    /// twins on the contour gate, which is exactly why the mesh extent is compared against the
    /// length measured from the STEP file rather than against this file's own recognition.</summary>
    private static readonly string ChannelIgesPath = Path.Combine(
        TestPaths.TestFilesDir, "U profile - 80x8", "IGES", "P1-C channel 80 X 8 x 860.igs");

    /// <summary>The exporter's own hard length gate, reused so the preview cannot be looser than the
    /// deliverable it is a preview of.</summary>
    private const double ExtentToleranceMm = 1.0;

    [Fact]
    public void The_worker_previews_the_real_channel_fixture_as_a_parseable_mesh()
    {
        Assert.True(File.Exists(WorkerPath),
            $"production worker not built — expected '{WorkerPath}' (build TPNA_V2.sln -c Release first)");
        Assert.True(File.Exists(ChannelPartPath), $"approved fixture missing: '{ChannelPartPath}'");

        string dir = NewScratchDirectory();
        try
        {
            string response = Path.Combine(dir, "preview.json");
            (int exitCode, string stderr) = RunPreview(ChannelPartPath, response);

            Assert.True(File.Exists(response), $"no preview payload written; exit={exitCode} stderr={stderr}");
            Assert.Equal(0, exitCode);

            // The desktop's own reader — not a test-only parser — must accept it.
            PreviewMeshLoad load = PreviewMeshJson.Read(response);
            Assert.True(load.IsAvailable, load.Message);

            PreviewMeshFile file = load.File!;
            Assert.Equal(PreviewMeshFormat.PartFrame, file.Frame);
            Assert.Equal(1, file.BodyCount);
            Assert.True(file.TriangleCount > 0, "the preview carried no triangles");

            PreviewBodyMesh body = file.Stocks[0].Bodies[0];
            Assert.True(body.Vertices.Length > 0);
            Assert.Equal(0, body.Vertices.Length % 3);
            foreach (double coordinate in body.Vertices)
            {
                Assert.True(double.IsFinite(coordinate), $"non-finite vertex coordinate {coordinate}");
            }

            // A part frame is centred on its own body, so the payload never depends on where the
            // CAD file happened to be authored.
            Assert.Equal(0, body.StartMm + (body.StartMm + body.LengthMm), ExtentToleranceMm);
        }
        finally
        {
            DeleteQuietly(dir);
        }
    }

    [Fact]
    public void The_preview_mesh_extent_agrees_with_the_recognised_length()
    {
        // The assertion that a triangle count cannot make: the mesh must describe THIS part.
        Assert.True(File.Exists(WorkerPath),
            $"production worker not built — expected '{WorkerPath}' (build TPNA_V2.sln -c Release first)");
        Assert.True(File.Exists(ChannelPartPath), $"approved fixture missing: '{ChannelPartPath}'");

        double recognisedLength = RecognisedLength(ChannelPartPath);
        Assert.InRange(recognisedLength, 859.0, 861.0);

        string dir = NewScratchDirectory();
        try
        {
            string response = Path.Combine(dir, "preview.json");
            (int exitCode, string stderr) = RunPreview(ChannelPartPath, response);
            Assert.Equal(0, exitCode);

            PreviewMeshLoad load = PreviewMeshJson.Read(response);
            Assert.True(load.IsAvailable, load.Message);

            PreviewBodyMesh body = load.File!.Stocks[0].Bodies[0];
            var (min, max) = LongAxisExtent(body.Vertices);

            Assert.InRange(max - min, recognisedLength - ExtentToleranceMm, recognisedLength + ExtentToleranceMm);

            // Centred about its own long-axis midpoint, which is what "part frame" promises.
            Assert.InRange(min + max, -ExtentToleranceMm, ExtentToleranceMm);
        }
        finally
        {
            DeleteQuietly(dir);
        }
    }

    [Fact]
    public void An_unmeshable_file_returns_a_named_reason_and_no_payload()
    {
        Assert.True(File.Exists(WorkerPath),
            $"production worker not built — expected '{WorkerPath}' (build TPNA_V2.sln -c Release first)");

        string dir = NewScratchDirectory();
        try
        {
            // Prose in a .step file: parses as nothing, so there is no solid to tessellate.
            string junk = Path.Combine(dir, "not-a-part.step");
            File.WriteAllText(junk,
                "This paragraph is prose, not a STEP file. No HEADER, no DATA, no entities.");

            // A stale payload from an earlier part must not survive this failure.
            string response = Path.Combine(dir, "preview.json");
            File.WriteAllText(response, "{\"schema\":1,\"stale\":true}");

            (int exitCode, string stderr) = RunPreview(junk, response);

            Assert.NotEqual(0, exitCode);
            Assert.False(File.Exists(response), "a failed preview must not leave a payload behind");
            Assert.Contains("preview failed:", stderr, StringComparison.Ordinal);
            Assert.Contains("import", stderr, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            DeleteQuietly(dir);
        }
    }

    [Fact]
    public void An_unsupported_extension_is_rejected_by_name_before_any_CAD_work()
    {
        Assert.True(File.Exists(WorkerPath),
            $"production worker not built — expected '{WorkerPath}' (build TPNA_V2.sln -c Release first)");

        string dir = NewScratchDirectory();
        try
        {
            string notCad = Path.Combine(dir, "part.txt");
            File.WriteAllText(notCad, "not CAD at all");
            string response = Path.Combine(dir, "preview.json");

            (int exitCode, string stderr) = RunPreview(notCad, response);

            Assert.Equal(2, exitCode);
            Assert.False(File.Exists(response));
            Assert.Contains("preview", stderr, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            DeleteQuietly(dir);
        }
    }

    [Fact]
    public void The_IGES_twin_previews_or_fails_by_name_never_silently()
    {
        // Recognition refuses this fixture's IGES twin on the contour gate, but the preview path
        // never runs the section readers — it only imports, rotates and tessellates. So either
        // answer is legitimate; what is NOT legitimate is a payload with no geometry.
        Assert.True(File.Exists(WorkerPath),
            $"production worker not built — expected '{WorkerPath}' (build TPNA_V2.sln -c Release first)");
        Assert.True(File.Exists(ChannelIgesPath), $"approved fixture missing: '{ChannelIgesPath}'");

        string dir = NewScratchDirectory();
        try
        {
            string response = Path.Combine(dir, "preview.json");
            (int exitCode, string stderr) = RunPreview(ChannelIgesPath, response);

            if (exitCode == 0)
            {
                PreviewMeshLoad load = PreviewMeshJson.Read(response);
                Assert.True(load.IsAvailable, load.Message);
                Assert.True(load.File!.TriangleCount > 0);

                double recognised = RecognisedLength(ChannelPartPath);
                var (min, max) = LongAxisExtent(load.File.Stocks[0].Bodies[0].Vertices);
                Assert.InRange(max - min, recognised - ExtentToleranceMm, recognised + ExtentToleranceMm);
            }
            else
            {
                Assert.False(File.Exists(response));
                Assert.Contains("preview failed:", stderr, StringComparison.Ordinal);
            }
        }
        finally
        {
            DeleteQuietly(dir);
        }
    }

    [Fact]
    public void The_parent_launcher_returns_the_real_fixture_mesh()
    {
        // The WIRING test for the parent half: a dialog calls IsolatedPartPreviewer, not the
        // executable, so the launcher's argument list and payload read have to be exercised too.
        Assert.True(File.Exists(WorkerPath),
            $"production worker not built — expected '{WorkerPath}' (build TPNA_V2.sln -c Release first)");
        Assert.True(File.Exists(ChannelPartPath), $"approved fixture missing: '{ChannelPartPath}'");

        PartPreviewOutcome outcome = Preview(ChannelPartPath);

        Assert.True(outcome.IsAvailable, outcome.Reason);
        Assert.True(outcome.TriangleCount > 0);
        Assert.Equal(PreviewMeshFormat.PartFrame, outcome.File!.Frame);

        PreviewBodyMesh body = outcome.Body!;
        double recognised = RecognisedLength(ChannelPartPath);
        var (min, max) = LongAxisExtent(body.Vertices);
        Assert.InRange(max - min, recognised - ExtentToleranceMm, recognised + ExtentToleranceMm);
    }

    [Fact]
    public void The_parent_launcher_reports_a_missing_part_without_throwing()
    {
        // A dialog previews whatever a row names; a deleted file must be a sentence, not an
        // exception escaping into the UI thread.
        string missing = Path.Combine(TestPaths.RepoRoot, "out", "preview-junk",
            "no-such-part-" + Guid.NewGuid().ToString("N") + ".step");

        PartPreviewOutcome outcome = Preview(missing);

        Assert.False(outcome.IsAvailable);
        Assert.Contains("not found", outcome.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Null(outcome.Body);
    }

    [Fact]
    public void The_parent_launcher_returns_a_named_failure_rather_than_an_empty_mesh()
    {
        Assert.True(File.Exists(WorkerPath),
            $"production worker not built — expected '{WorkerPath}' (build TPNA_V2.sln -c Release first)");

        string dir = NewScratchDirectory();
        try
        {
            string junk = Path.Combine(dir, "junk.step");
            File.WriteAllText(junk, "prose, not geometry");

            PartPreviewOutcome outcome = Preview(junk);

            Assert.False(outcome.IsAvailable);
            Assert.False(string.IsNullOrWhiteSpace(outcome.Reason));
            // The worker's own sentence, carried through unchanged — it names the import failure.
            Assert.Contains("preview failed:", outcome.Reason, StringComparison.Ordinal);
            Assert.Null(outcome.Body);
            Assert.Equal(0, outcome.TriangleCount);
        }
        finally
        {
            DeleteQuietly(dir);
        }
    }

    [Fact]
    public void The_preview_roll_matches_the_export_frame_for_the_same_part()
    {
        // The defect this pins: the preview and the export must sit a part the SAME way round. Both
        // frames put the part axis on +X and centre the section, so the only thing that can differ is
        // the ROLL about X — and a preview rolled 90 degrees from the deliverable is a picture that
        // disagrees with the bar view the same part appears in after nesting.
        //
        // Measured basis: the export writes the THIN section extent on Z (StockFrameBuilder's PRD
        // rule, "wide face up/down"). This test does not restate that rule; it compares the two
        // worker outputs for one part and requires them to agree, so the two frames cannot drift.
        Assert.True(File.Exists(WorkerPath),
            $"production worker not built — expected '{WorkerPath}' (build TPNA_V2.sln -c Release first)");
        Assert.True(File.Exists(ChannelPartPath), $"approved fixture missing: '{ChannelPartPath}'");

        string dir = NewScratchDirectory();
        try
        {
            string response = Path.Combine(dir, "preview.json");
            Assert.Equal(0, RunPreview(ChannelPartPath, response).ExitCode);
            PreviewBodyMesh preview = PreviewMeshJson.Read(response).File!.Stocks[0].Bodies[0];

            PreviewBodyMesh exported = ExportedMesh(ChannelPartPath, NewScratchDirectory());

            foreach (int component in new[] { 1, 2 })
            {
                var (pMin, pMax) = ComponentExtent(preview.Vertices, component);
                var (eMin, eMax) = ComponentExtent(exported.Vertices, component);
                Assert.InRange(pMax - pMin, (eMax - eMin) - ExtentToleranceMm,
                    (eMax - eMin) + ExtentToleranceMm);
            }
        }
        finally
        {
            DeleteQuietly(dir);
        }
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>
    /// The mesh the EXPORT path produces for the same part, placed at station 0 on a 6000 mm stock.
    /// This is the reference the preview must agree with: same solid, same deflection, same roll.
    /// </summary>
    private static PreviewBodyMesh ExportedMesh(string partPath, string dir)
    {
        try
        {
            string requestPath = Path.Combine(dir, "request.json");
            string responsePath = Path.Combine(dir, "response.json");
            string outDir = Path.Combine(dir, "stocks");
            Directory.CreateDirectory(outDir);

            var request = new TPNA_V2.Recognition.Isolation.Export.ExportRequest(
                TPNA_V2.Recognition.Isolation.Export.ExportProtocol.ProtocolVersion, "roll", outDir,
                new[]
                {
                    new TPNA_V2.Recognition.Isolation.Export.ExportStockDto(1, "ROLL", 6000, new[]
                    {
                        new TPNA_V2.Recognition.Isolation.Export.ExportItemDto(
                            "ROLL#1", partPath, 0, 860),
                    }),
                },
                EmitPreviewMesh: true);

            File.WriteAllBytes(requestPath,
                JsonSerializer.SerializeToUtf8Bytes(request,
                    TPNA_V2.Recognition.Isolation.Protocol.RecognitionProtocol.SharedOptions));

            var psi = new ProcessStartInfo
            {
                FileName = WorkerPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("--export");
            psi.ArgumentList.Add(requestPath);
            psi.ArgumentList.Add("--response");
            psi.ArgumentList.Add(responsePath);

            using var process = Process.Start(psi)!;
            Task<string> stdout = process.StandardOutput.ReadToEndAsync();
            Task<string> stderr = process.StandardError.ReadToEndAsync();
            Assert.True(process.WaitForExit(120_000), "export worker did not exit");
            Task.WaitAll(new Task[] { stdout, stderr }, 10_000);
            Assert.Equal(0, process.ExitCode);

            string previewPath = Path.Combine(outDir, PreviewMeshFormat.FileName);
            PreviewMeshLoad load = PreviewMeshJson.Read(previewPath);
            Assert.True(load.IsAvailable, load.Message);
            return load.File!.Stocks[0].Bodies[0];
        }
        finally
        {
            DeleteQuietly(dir);
        }
    }

    /// <summary>Min/max of one coordinate component (0 = X, 1 = Y, 2 = Z) of a flat triplet list.</summary>
    private static (double Min, double Max) ComponentExtent(double[] vertices, int component)
    {
        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        for (int i = component; i < vertices.Length; i += 3)
        {
            min = Math.Min(min, vertices[i]);
            max = Math.Max(max, vertices[i]);
        }

        return (min, max);
    }

    private static PartPreviewOutcome Preview(string partPath) =>
        new TPNA_V2.Recognition.Isolation.Export.IsolatedPartPreviewer(
            new TPNA_V2.Recognition.Isolation.Export.PartPreviewOptions
            {
                WorkerPath = WorkerPath,
                Timeout = TimeSpan.FromMinutes(2),
            }).PreviewAsync(partPath).GetAwaiter().GetResult();

    /// <summary>Launches the production worker's <c>--preview</c> verb and returns its exit code.</summary>
    private static (int ExitCode, string Stderr) RunPreview(string partPath, string responsePath, int timeoutMs = 120_000)
    {
        var psi = new ProcessStartInfo
        {
            FileName = WorkerPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        psi.ArgumentList.Add("--preview");
        psi.ArgumentList.Add(partPath);
        psi.ArgumentList.Add("--response");
        psi.ArgumentList.Add(responsePath);

        using var process = Process.Start(psi)!;
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();

        if (!process.WaitForExit(timeoutMs))
        {
            try
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(10_000);
            }
            catch (InvalidOperationException)
            {
                // Already gone between the timeout and the kill.
            }

            Assert.Fail($"preview worker did not exit within {timeoutMs} ms");
        }

        Task.WaitAll(new Task[] { stdout, stderr }, 10_000);
        return (process.ExitCode, stderr.IsCompletedSuccessfully ? stderr.Result : string.Empty);
    }

    /// <summary>
    /// The length the RECOGNISER measures from the same file, through the production parent entry
    /// point. Deliberately a second process: the cross-check compares two independent worker outputs
    /// rather than trusting this test host to load the CAD runtime.
    /// </summary>
    private static double RecognisedLength(string partPath)
    {
        var recognizer = new TPNA_V2.Recognition.Isolation.IsolatedPartRecognizer(
            new TPNA_V2.Recognition.Isolation.IsolatedRecognitionOptions
            {
                WorkerPath = WorkerPath,
                Timeout = TimeSpan.FromMinutes(3),
            });

        var outcomes = recognizer.RecognizeBatchAsync(new[]
        {
            (new TPNA_V2.Domain.PartDefinitionId("PREVIEW/FIXTURE"), Path.GetFileName(partPath), partPath),
        }).GetAwaiter().GetResult();

        Assert.Single(outcomes);
        Assert.Equal(TPNA_V2.Geometry.Mapping.RecognitionStatus.Observed,
            outcomes[0].Observation.Status);
        return outcomes[0].Observation.LengthMm!.Value;
    }

    /// <summary>Min/max of the flat <c>x,y,z</c> triplet list along the part's own long axis (+X).</summary>
    private static (double Min, double Max) LongAxisExtent(double[] vertices)
    {
        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        for (int i = 0; i < vertices.Length; i += 3)
        {
            min = Math.Min(min, vertices[i]);
            max = Math.Max(max, vertices[i]);
        }

        return (min, max);
    }

    private static string NewScratchDirectory()
    {
        string dir = Path.Combine(TestPaths.RepoRoot, "out", "preview-junk",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void DeleteQuietly(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch (IOException)
        {
            // Scratch contents only.
        }
    }
}
