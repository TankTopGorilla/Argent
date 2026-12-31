using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using OcctSharp;
using Argent.Domain.Toolpath;
using Xunit.Abstractions;

namespace Argent.Geometry.ImportTests;

/// <summary>
/// Full production end-to-end chain test for non-common-cut profile interlock ("tuck"):
/// launches the compiled <c>Argent.Cli.exe</c> (which runs <c>PrototypeRunner.RunAsync</c> via the
/// real <c>Argent.Recognition.Worker.exe</c> -> <c>ReportWriter.Write</c> -> <c>PlanDocument.Load</c>
/// -> <c>ExportService.RunAsync</c> with <c>--format both --post bochu-fscut --kinematics 4axis</c>)
/// on the real <c>TestFiles/32x2TubeProfileFrame/naming/STEP</c> fixtures (P3×4, P1×3, P2×1), then:
/// <list type="bullet">
/// <item>Verifies <c>plan.json</c> placements, alternating 90°/0° P3 tucks, and P1/P2 shared miters;</item>
/// <item>Re-reads the exported <c>.step</c> via OCCT <see cref="ShapeExchange.ReadStep"/> and proves
/// <b>0.000 mm³</b> pairwise boolean intersection across ALL C(8,2) = 28 solid pairs;</item>
/// <item>Verifies the exported <c>.nc</c> (Bochu/FSCUT 4-axis) and <c>.toolpath.json</c>:
/// strict 1:1 <c>M10</c>/<c>M11</c> pairing, laser OFF before every <c>G00</c>, continuous rotary
/// (&le; 180.05°), exact common-cut dedup count (3 for P1/P2, 0 P3 cuts dropped), and 0 neighbor gouge.</item>
/// </list>
/// </summary>
[Collection(RealFixtureCollection.Name)]
public sealed class ProfileInterlockE2eTests : IDisposable
{
    private const double ZeroVolumeMm3 = 1e-6;
    private static readonly Regex AxisTokenRegex = new(@"\b([XYZABC])(-?\d+(?:\.\d+)?)\b", RegexOptions.Compiled);
    private static readonly Regex NonFiniteTokenRegex = new(@"\b(NaN|Infinity)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly ImportTestFiles files = new();
    private readonly ITestOutputHelper output;

    public ProfileInterlockE2eTests(ITestOutputHelper output) => this.output = output;

    public void Dispose() => files.Dispose();

    [Fact]
    public void Real_chain_32x2_frame_common_cuts_true_tucks_P3_shares_P1P2_exports_zero_3d_collision_and_safe_bochu_4axis_gcode()
    {
        RunChainResult chain = RunFullProductionChain(commonCuts: true, tag: "cc_true");

        // 1. Plan assertions: 1 stock (6000 mm), 0 unplaced, 8 placements.
        Assert.Equal(0, chain.UnplacedCount);
        Assert.Single(chain.Stocks);
        PlanStock stock = chain.Stocks[0];
        Assert.Equal(6000.0, stock.StockLengthMm, 1);
        Assert.Equal(8, stock.Placements.Length);

        // P3×4 must alternate 90°/0° (delta = 90° mod 180°) with CommonCutPartnerId == null and ProfileAdvanceMm ≈ -29.15 mm.
        PlanPlacement[] p3s = stock.Placements
            .Where(p => p.DefinitionId.StartsWith("P3", StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p.StartMm)
            .ToArray();
        Assert.Equal(4, p3s.Length);

        for (int i = 0; i < p3s.Length; i++)
        {
            Assert.Null(p3s[i].CommonCutPartnerId);
            Assert.True(p3s[i].RollDegrees is 0.0 or 90.0 or 180.0 or 270.0,
                $"Unexpected P3 roll {p3s[i].RollDegrees}° on {p3s[i].InstanceId}");
        }

        int p3TuckCount = 0;
        for (int i = 1; i < p3s.Length; i++)
        {
            double deltaRoll = Math.Abs(p3s[i].RollDegrees - p3s[i - 1].RollDegrees) % 180.0;
            Assert.True(Math.Abs(deltaRoll - 90.0) < 1e-3,
                $"Expected 90° roll alternation between {p3s[i - 1].InstanceId} ({p3s[i - 1].RollDegrees}°) and {p3s[i].InstanceId} ({p3s[i].RollDegrees}°)");
            Assert.True(p3s[i].ProfileAdvanceMm < -28.0 && Math.Abs(p3s[i].ProfileAdvanceMm - -29.152) < 0.3,
                $"Expected P3→P3 tuck advance ≈ -29.15 mm on {p3s[i].InstanceId}, got {p3s[i].ProfileAdvanceMm:F3} mm");
            p3TuckCount++;
        }
        Assert.Equal(3, p3TuckCount);

        // P1/P2 keep 3 shared 45° miter common cuts (CommonCutPartnerId != null, ProfileAdvanceMm == -32).
        PlanPlacement[] sharedMiters = stock.Placements
            .Where(p => p.CommonCutPartnerId is not null)
            .ToArray();
        Assert.Equal(3, sharedMiters.Length);
        foreach (PlanPlacement m in sharedMiters)
        {
            Assert.False(m.DefinitionId.StartsWith("P3", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(-32.0, m.ProfileAdvanceMm, 1);
        }

        // 2. STEP export: 8 solids, EVERY pair (28 pairs) has 0.000 mm³ OCCT boolean intersection.
        (int solidCount, int pairCount, double maxPairVol) = VerifyStepZeroPairwiseCollision(chain.StepPath, expectedSolids: 8);
        Assert.Equal(8, solidCount);
        Assert.Equal(28, pairCount);
        Assert.True(maxPairVol <= ZeroVolumeMm3);

        // 3. Toolpath JSON & Bochu FSCUT 4-axis G-code verification.
        StockToolpath toolpath = VerifyToolpathAndBochuGCode(
            chain.GCodePath,
            chain.ToolpathJsonPath,
            expectedCommonCutsSaved: 3,
            p3InstanceIds: p3s.Select(p => p.InstanceId).ToHashSet(StringComparer.Ordinal));

        output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"[common-cuts=true] 1 stock, 8 solids, 28/28 pairs maxVol={maxPairVol:E3} mm³, leftover={stock.LeftoverMm:F3} mm, P3 tucks={p3TuckCount} (adv={p3s[1].ProfileAdvanceMm:F3} mm), sharedCutsSaved={toolpath.Statistics.CommonCutSavedCount}, contours={toolpath.Statistics.ContourCount}, pierces={toolpath.Statistics.PierceCount}, cutLen={toolpath.Statistics.CutLengthMm:F1} mm"));
    }

    [Fact]
    public void Real_chain_32x2_frame_common_cuts_false_still_tucks_P3_and_exports_zero_3d_collision_and_safe_gcode()
    {
        RunChainResult chain = RunFullProductionChain(commonCuts: false, tag: "cc_false");

        Assert.Equal(0, chain.UnplacedCount);
        Assert.Single(chain.Stocks);
        PlanStock stock = chain.Stocks[0];
        Assert.Equal(6000.0, stock.StockLengthMm, 1);
        Assert.Equal(8, stock.Placements.Length);

        // ZERO common cuts anywhere when --common-cuts false.
        Assert.All(stock.Placements, p => Assert.Null(p.CommonCutPartnerId));

        // P3×4 still tuck with alternating 90°/0° rolls and negative ProfileAdvanceMm ≈ -29.15 mm!
        PlanPlacement[] p3s = stock.Placements
            .Where(p => p.DefinitionId.StartsWith("P3", StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p.StartMm)
            .ToArray();
        Assert.Equal(4, p3s.Length);
        for (int i = 1; i < p3s.Length; i++)
        {
            double deltaRoll = Math.Abs(p3s[i].RollDegrees - p3s[i - 1].RollDegrees) % 180.0;
            Assert.True(Math.Abs(deltaRoll - 90.0) < 1e-3,
                $"Expected 90° roll alternation between {p3s[i - 1].InstanceId} and {p3s[i].InstanceId}");
            Assert.True(p3s[i].ProfileAdvanceMm < -28.0 && Math.Abs(p3s[i].ProfileAdvanceMm - -29.152) < 0.3,
                $"Expected P3→P3 tuck advance ≈ -29.15 mm on {p3s[i].InstanceId}, got {p3s[i].ProfileAdvanceMm:F3} mm");
        }

        // STEP export: 8 solids, 0.000 mm³ OCCT boolean intersection across all 28 pairs.
        (int solidCount, int pairCount, double maxPairVol) = VerifyStepZeroPairwiseCollision(chain.StepPath, expectedSolids: 8);
        Assert.Equal(8, solidCount);
        Assert.Equal(28, pairCount);
        Assert.True(maxPairVol <= ZeroVolumeMm3);

        // Toolpath JSON & Bochu FSCUT 4-axis G-code: 0 common cuts saved, all cuts intact, 0 gouge.
        StockToolpath toolpath = VerifyToolpathAndBochuGCode(
            chain.GCodePath,
            chain.ToolpathJsonPath,
            expectedCommonCutsSaved: 0,
            p3InstanceIds: p3s.Select(p => p.InstanceId).ToHashSet(StringComparer.Ordinal));

        output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"[common-cuts=false] 1 stock, 8 solids, 28/28 pairs maxVol={maxPairVol:E3} mm³, leftover={stock.LeftoverMm:F3} mm, sharedCutsSaved={toolpath.Statistics.CommonCutSavedCount}, contours={toolpath.Statistics.ContourCount}, pierces={toolpath.Statistics.PierceCount}, cutLen={toolpath.Statistics.CutLengthMm:F1} mm"));
    }

    // ------------------------------------------------------------------ chain runner & verifiers

    private RunChainResult RunFullProductionChain(bool commonCuts, string tag)
    {
        string repoRoot = FindRepoRoot();
        string cliExe = Path.Combine(repoRoot, "src", "Argent.Cli", "bin", "Release", "net10.0", "Argent.Cli.exe");
        string workerExe = Path.Combine(repoRoot, "src", "Argent.Recognition.Worker", "bin", "Release", "net10.0-windows", "Argent.Recognition.Worker.exe");
        string partsDir = Path.Combine(repoRoot, "TestFiles", "32x2TubeProfileFrame", "naming", "STEP");

        Assert.True(File.Exists(cliExe), $"Argent.Cli.exe missing at {cliExe}");
        Assert.True(File.Exists(workerExe), $"Argent.Recognition.Worker.exe missing at {workerExe}");
        Assert.True(Directory.Exists(partsDir), $"Fixture folder missing at {partsDir}");

        string planOutDir = files.At($"{tag}_plan");
        string exportOutDir = files.At($"{tag}_export");
        Directory.CreateDirectory(planOutDir);
        Directory.CreateDirectory(exportOutDir);

        // Step 1: Real PrototypeRunner.RunAsync (real Argent.Recognition.Worker.exe) -> ReportWriter.Write
        string nestArgs = string.Join(" ", new[]
        {
            "nest",
            $"--parts \"{partsDir}\"",
            "--qty \"P3-32x2-TubeProfile=4\"",
            "--qty \"P1-32x2-TubeProfile=3\"",
            "--qty \"P2-32x2-TubeProfile=1\"",
            "--stock 6000",
            "--gap 3",
            "--kerf 1",
            $"--common-cuts {(commonCuts ? "true" : "false")}",
            $"--worker \"{workerExe}\"",
            $"--out \"{planOutDir}\"",
        });

        (int nestExit, string nestStdout, string nestStderr) = RunProcess(cliExe, nestArgs, repoRoot);
        Assert.True(nestExit == 0, $"Argent.Cli nest exited {nestExit}\nSTDOUT:\n{nestStdout}\nSTDERR:\n{nestStderr}");

        string planJsonPath = Path.Combine(planOutDir, "plan.json");
        Assert.True(File.Exists(planJsonPath), $"plan.json not written to {planOutDir}");

        // Step 2: Real PlanDocument.Load -> ExportService.RunAsync (STEP + Bochu FSCUT 4-axis G-code + toolpath.json)
        string exportArgs = string.Join(" ", new[]
        {
            "export",
            $"--plan \"{planJsonPath}\"",
            $"--out \"{exportOutDir}\"",
            "--format both",
            "--post bochu-fscut",
            "--kinematics 4axis",
            $"--worker \"{workerExe}\"",
        });

        (int expExit, string expStdout, string expStderr) = RunProcess(cliExe, exportArgs, repoRoot);
        Assert.True(expExit == 0, $"Argent.Cli export exited {expExit}\nSTDOUT:\n{expStdout}\nSTDERR:\n{expStderr}");

        string[] stepFiles = Directory.GetFiles(exportOutDir, "*.step");
        string[] ncFiles = Directory.GetFiles(exportOutDir, "*.nc");
        string[] tpFiles = Directory.GetFiles(exportOutDir, "*.toolpath.json");
        Assert.Single(stepFiles);
        Assert.Single(ncFiles);
        Assert.Single(tpFiles);

        (int unplaced, PlanStock[] stocks) = ParsePlanJson(planJsonPath);
        return new RunChainResult(unplaced, stocks, stepFiles[0], ncFiles[0], tpFiles[0]);
    }

    private static (int SolidCount, int PairCount, double MaxPairVolumeMm3) VerifyStepZeroPairwiseCollision(
        string stepPath,
        int expectedSolids)
    {
        using Shape compound = ShapeExchange.ReadStep(stepPath);
        Shape[] solids = compound.GetSubShapes(ShapeKind.Solid);
        try
        {
            Assert.Equal(expectedSolids, solids.Length);
            double maxVol = 0.0;
            int pairs = 0;

            for (int i = 0; i < solids.Length; i++)
            {
                double solidVol = VolumeOf(solids[i]);
                Assert.True(solidVol > 100.0 && double.IsFinite(solidVol),
                    $"solid[{i}] has unexpected volume {solidVol}");

                for (int j = i + 1; j < solids.Length; j++)
                {
                    pairs++;
                    using Shape common = solids[i].Common(solids[j]);
                    double vol = VolumeOf(common);
                    maxVol = Math.Max(maxVol, vol);
                    Assert.True(
                        vol <= ZeroVolumeMm3,
                        FormattableString.Invariant(
                            $"3D collision between exported solid[{i}] and solid[{j}]: common volume = {vol:E6} mm³"));
                }
            }

            return (solids.Length, pairs, maxVol);
        }
        finally
        {
            foreach (Shape s in solids) s.Dispose();
        }
    }

    private static StockToolpath VerifyToolpathAndBochuGCode(
        string gcodePath,
        string toolpathJsonPath,
        int expectedCommonCutsSaved,
        HashSet<string> p3InstanceIds)
    {
        string gcode = File.ReadAllText(gcodePath);
        string tpJson = File.ReadAllText(toolpathJsonPath);

        Assert.False(string.IsNullOrWhiteSpace(gcode));
        Assert.False(string.IsNullOrWhiteSpace(tpJson));
        Assert.False(NonFiniteTokenRegex.IsMatch(gcode), "G-code contains NaN/Infinity token.");
        Assert.False(NonFiniteTokenRegex.IsMatch(tpJson), "Toolpath JSON contains NaN/Infinity token.");

        StockToolpath toolpath = ToolpathJsonSerializer.Deserialize(tpJson);
        Assert.NotNull(toolpath);
        Assert.Equal(expectedCommonCutsSaved, toolpath.Statistics.CommonCutSavedCount);

        // Verify NO P3 cut was dropped (every P3 instance must retain >= 2 end-cut contours).
        foreach (string p3Id in p3InstanceIds)
        {
            int p3EndCuts = toolpath.OrderedContours.Count(c =>
                string.Equals(c.PartInstanceId, p3Id, StringComparison.Ordinal)
                && c.Kind is ContourKind.EndCutLeft or ContourKind.EndCutRight);
            Assert.True(p3EndCuts >= 2,
                $"Expected both end cuts preserved for tucked P3 part '{p3Id}' (no P3-P3 common-cut drop), found {p3EndCuts}");
        }

        // Fail-closed validator on deserialized toolpath: 0 errors (0 neighbor gouge, valid kinematics).
        var validation = BeforeExportValidator.Validate(toolpath);
        Assert.True(validation.IsValid,
            "BeforeExportValidator failed on exported toolpath: " + string.Join("; ", validation.Errors));

        // Strict Bochu/FSCUT 4-axis G-code verification: 1:1 M10/M11, laser OFF before G00, rotary <= 180.05°.
        bool laserOn = false;
        int onCount = 0;
        int offCount = 0;
        int cutMoves = 0;
        double? prevA = null;

        foreach (string rawLine in gcode.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('(') || line.StartsWith(';') || line == "%")
                continue;

            if (line == "M10")
            {
                Assert.False(laserOn, "Duplicate M10 while laser already ON");
                laserOn = true;
                onCount++;
                continue;
            }

            if (line == "M11")
            {
                Assert.True(laserOn, "M11 emitted while laser already OFF");
                laserOn = false;
                offCount++;
                continue;
            }

            if (line.StartsWith("G00 ", StringComparison.Ordinal))
            {
                Assert.False(laserOn, $"Rapid move '{line}' attempted while laser is ON");
            }
            else if (line.StartsWith("G01 ", StringComparison.Ordinal))
            {
                Assert.True(laserOn, $"Cut move '{line}' attempted while laser is OFF");
                cutMoves++;
            }

            if (line.StartsWith("G00 ", StringComparison.Ordinal) || line.StartsWith("G01 ", StringComparison.Ordinal))
            {
                foreach (Match m in AxisTokenRegex.Matches(line))
                {
                    char axis = m.Groups[1].Value[0];
                    double val = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                    Assert.True(double.IsFinite(val), $"Non-finite axis coordinate on '{line}'");
                    if (axis == 'A' || axis == 'C')
                    {
                        if (line.StartsWith("G01 ", StringComparison.Ordinal) && prevA.HasValue)
                        {
                            double step = Math.Abs(val - prevA.Value);
                            Assert.True(step <= 180.05,
                                FormattableString.Invariant($"Rotary discontinuity {step:F3}° (> 180.05°) on '{line}'"));
                        }

                        prevA = val;
                    }
                }
            }
        }

        Assert.False(laserOn, "G-code program ended with laser still ON");
        Assert.True(onCount > 0, "Expected at least one M10 laser-on pierce");
        Assert.Equal(onCount, offCount);
        Assert.True(cutMoves > 0, "Expected G01 cut moves");

        return toolpath;
    }

    private static (int UnplacedCount, PlanStock[] Stocks) ParsePlanJson(string path)
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement root = doc.RootElement;

        int unplaced = 0;
        var stocks = new List<PlanStock>();

        foreach (JsonElement job in root.GetProperty("jobs").EnumerateArray())
        {
            if (job.TryGetProperty("unplaced", out JsonElement unp))
                unplaced += unp.GetArrayLength();

            foreach (JsonElement s in job.GetProperty("stocks").EnumerateArray())
            {
                double stockLength = s.TryGetProperty("stockLengthMm", out JsonElement sl) && sl.ValueKind == JsonValueKind.Number
                    ? sl.GetDouble()
                    : root.GetProperty("settings").GetProperty("stockLengthMm").GetDouble();
                double leftover = s.GetProperty("leftoverMm").GetDouble();

                var placements = new List<PlanPlacement>();
                foreach (JsonElement p in s.GetProperty("placements").EnumerateArray())
                {
                    string instanceId = p.GetProperty("instanceId").GetString()!;
                    string defId = p.GetProperty("definitionId").GetString()!;
                    double lengthMm = p.GetProperty("lengthMm").GetDouble();
                    double startMm = p.GetProperty("startMm").GetDouble();
                    string? partner = p.TryGetProperty("commonCutPartnerId", out JsonElement cp) && cp.ValueKind == JsonValueKind.String
                        ? cp.GetString()
                        : null;
                    double roll = p.TryGetProperty("rollDegrees", out JsonElement r) && r.ValueKind == JsonValueKind.Number
                        ? r.GetDouble()
                        : 0.0;
                    double adv = p.TryGetProperty("profileAdvanceMm", out JsonElement a) && a.ValueKind == JsonValueKind.Number
                        ? a.GetDouble()
                        : 0.0;

                    placements.Add(new PlanPlacement(instanceId, defId, lengthMm, startMm, partner, roll, adv));
                }

                stocks.Add(new PlanStock(stockLength, leftover, placements.ToArray()));
            }
        }

        return (unplaced, stocks.ToArray());
    }

    private static (int ExitCode, string Stdout, string Stderr) RunProcess(string exePath, string arguments, string workingDir)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            Arguments = arguments,
            WorkingDirectory = workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        using Process proc = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start {exePath}");
        Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = proc.StandardError.ReadToEndAsync();

        bool exited = proc.WaitForExit(TimeSpan.FromMinutes(3));
        if (!exited)
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException($"Process timed out: {exePath} {arguments}");
        }

        return (proc.ExitCode, stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult());
    }

    private static double VolumeOf(Shape shape)
    {
        if (shape.GetSubShapes(ShapeKind.Solid).Length == 0)
            return 0;

        double mass;
        try
        {
            mass = shape.InspectProperties(InspectionPropertyKind.Volume).Mass;
        }
        catch (OcctException)
        {
            try
            {
                mass = shape.InspectAdaptiveProperties(InspectionPropertyKind.Volume, 1e-3).Properties.Mass;
            }
            catch (OcctException)
            {
                return double.PositiveInfinity;
            }
        }

        return double.IsFinite(mass) ? Math.Abs(mass) : double.PositiveInfinity;
    }

    private static string FindRepoRoot([CallerFilePath] string sourceFile = "")
    {
        foreach (string? start in new[] { AppContext.BaseDirectory, Path.GetDirectoryName(sourceFile) })
        {
            DirectoryInfo? dir = string.IsNullOrEmpty(start) ? null : new DirectoryInfo(start);
            while (dir is not null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "Argent.sln")))
                    return dir.FullName;
                dir = dir.Parent;
            }
        }

        throw new InvalidOperationException("Could not locate Argent.sln above " + AppContext.BaseDirectory);
    }

    private sealed record PlanPlacement(
        string InstanceId,
        string DefinitionId,
        double LengthMm,
        double StartMm,
        string? CommonCutPartnerId,
        double RollDegrees,
        double ProfileAdvanceMm);

    private sealed record PlanStock(
        double StockLengthMm,
        double LeftoverMm,
        PlanPlacement[] Placements);

    private sealed record RunChainResult(
        int UnplacedCount,
        PlanStock[] Stocks,
        string StepPath,
        string GCodePath,
        string ToolpathJsonPath);
}
