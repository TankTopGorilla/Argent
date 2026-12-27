using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Argent.Domain.Toolpath;

namespace Argent.Domain.Tests;

public sealed class GCodePostProcessorTests
{
    private static StockToolpath BuildSampleToolpath(LaserExportOptions options, double bevelDeg = 0.0)
    {
        var cutNormal = bevelDeg == 0.0
            ? new Vec3D(1, 0, 0)
            : new Vec3D(Math.Cos(bevelDeg * Math.PI / 180.0), 0.0, Math.Sin(bevelDeg * Math.PI / 180.0));

        var holePts = ImmutableArray.CreateBuilder<ContourSamplePoint>(16);
        for (int i = 0; i < 16; i++)
        {
            double a = (2.0 * Math.PI * i) / 16;
            holePts.Add(new ContourSamplePoint(
                new Vec3D(200.0 + (6.0 * Math.Cos(a)), 6.0 * Math.Sin(a), 20.0),
                Vec3D.UnitZ,
                new Vec3D(Math.Cos(a), Math.Sin(a), 0),
                0.0));
        }

        var hole = new ExtractedContour("H-1", ContourKind.InnerHole, true, holePts.MoveToImmutable(), 194, 206, 12 * Math.PI, false);

        var endRightPts = ImmutableArray.Create(
            new ContourSamplePoint(new Vec3D(510, 0, 20), new Vec3D(0, 0, 1), cutNormal, bevelDeg),
            new ContourSamplePoint(new Vec3D(510, 20, 0), new Vec3D(0, 1, 0), cutNormal, 0.0),
            new ContourSamplePoint(new Vec3D(510, 0, -20), new Vec3D(0, 0, -1), cutNormal, -bevelDeg),
            new ContourSamplePoint(new Vec3D(510, -20, 0), new Vec3D(0, -1, 0), cutNormal, 0.0));
        var endRight = new ExtractedContour("P1-right", ContourKind.EndCutRight, true, endRightPts, 510, 510, 160, true);

        var part1 = new ExtractedPartContours(
            "P1(test)", "p1.step", "RectangularTube", 10.0, 500.0, 40.0, 40.0, 2.0, false, 0.0, 0.0, null, false,
            ImmutableArray.Create(hole, endRight), ImmutableArray<string>.Empty);

        var input = new StockContourInput(
            StockIndex: 1,
            JobId: "JOB(01)",
            StockLengthMm: 6000.0,
            StartGapMm: 5.0,
            HeadTrimMm: 5.0,
            KerfMm: 0.2,
            RightClampDeadzoneMm: 120.0,
            AllowClampTailRecovery: false,
            FrameConvention: "plus-x-start",
            Parts: ImmutableArray.Create(part1));

        var gen = LaserToolpathPipeline.Generate(input, options);
        Assert.True(gen.IsSuccess, string.Join("; ", gen.Errors));
        return gen.Toolpath!;
    }

    /// <summary>
    /// Strict CNC G-code M-code pairing, safe-Z rapid retract, and invariant-format verifier.
    /// </summary>
    private static void VerifyStrictProgramInvariants(
        string gcode,
        PostProcessorProfile profile,
        int expectedContourCount,
        bool expectBevelAxis,
        char expectedRotaryAxis)
    {
        Assert.DoesNotContain("NaN", gcode, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Infinity", gcode, StringComparison.OrdinalIgnoreCase);

        string[] lines = gcode.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        bool laserOn = false;
        bool gasOn = false;
        bool atSafeZ = false;
        bool kerfCompOn = false;
        int laserOnCount = 0;
        int laserOffCount = 0;
        int g01Count = 0;

        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line == "%" || line.StartsWith("O", StringComparison.Ordinal))
                continue;

            // Skip comment lines, checking comment delimiter hygiene.
            if (profile.CommentPrefix == "(")
            {
                if (line.StartsWith("(", StringComparison.Ordinal))
                {
                    Assert.EndsWith(")", line, StringComparison.Ordinal);
                    // No nested unescaped parentheses inside ISO comments.
                    Assert.Equal(1, line.Count(ch => ch == '('));
                    Assert.Equal(1, line.Count(ch => ch == ')'));
                    continue;
                }
            }
            else if (line.StartsWith(";", StringComparison.Ordinal))
            {
                continue;
            }

            // Ensure no comma decimal separators in any motion/code line.
            Assert.DoesNotContain(",", line, StringComparison.Ordinal);

            if (line == profile.GasOnCode)
            {
                Assert.False(gasOn, "Gas turned on twice without M09");
                gasOn = true;
            }
            else if (line == profile.GasOffCode)
            {
                Assert.True(gasOn, "Gas turned off without M07");
                Assert.False(laserOn, "Gas turned off while laser was still active");
                gasOn = false;
            }
            else if (line == profile.LaserOnCode)
            {
                Assert.False(laserOn, "Laser turned on while already active");
                Assert.True(gasOn, "Laser turned on before assist gas");
                laserOn = true;
                laserOnCount++;
            }
            else if (line == profile.LaserOffCode)
            {
                Assert.True(laserOn, "Laser turned off without being active");
                Assert.False(kerfCompOn, "Laser turned off while G41 kerf compensation still active");
                laserOn = false;
                laserOffCount++;
            }
            else if (line == "G41")
            {
                Assert.True(laserOn, "G41 activated while laser off");
                kerfCompOn = true;
            }
            else if (line == "G40")
            {
                Assert.True(kerfCompOn, "G40 emitted without active G41");
                kerfCompOn = false;
            }
            else if (line.StartsWith("G00 ", StringComparison.Ordinal))
            {
                Assert.False(laserOn, $"Rapid move while laser ON: {line}");
                Assert.False(kerfCompOn, $"Rapid move while kerf compensation active: {line}");

                bool isLateral = line.Contains("X", StringComparison.Ordinal) || line.Contains("Y", StringComparison.Ordinal);
                if (isLateral)
                {
                    Assert.True(atSafeZ, $"Lateral rapid before retracting to safe Z: {line}");
                    Assert.Contains($" {expectedRotaryAxis}", line, StringComparison.Ordinal);
                    Assert.Equal(expectBevelAxis, Regex.IsMatch(line, @"\sB-?\d+\.\d+"));
                }
                else if (line.StartsWith("G00 Z", StringComparison.Ordinal))
                {
                    // Toggle safeZ based on whether this is retract (high Z) vs plunge.
                    double zVal = double.Parse(line["G00 Z".Length..], CultureInfo.InvariantCulture);
                    atSafeZ = zVal >= 40.0;
                }
            }
            else if (line.StartsWith("G01 ", StringComparison.Ordinal))
            {
                Assert.True(laserOn, $"Cutting move while laser OFF: {line}");
                Assert.Contains($" {expectedRotaryAxis}", line, StringComparison.Ordinal);
                Assert.Equal(expectBevelAxis, Regex.IsMatch(line, @"\sB-?\d+\.\d+"));
                g01Count++;
            }
        }

        Assert.False(laserOn, "Program ended with laser still ON");
        Assert.False(gasOn, "Program ended with gas still ON");
        Assert.False(kerfCompOn, "Program ended with kerf compensation active");
        Assert.True(atSafeZ, "Program did not retract to safe Z at end");
        Assert.Equal(expectedContourCount, laserOnCount);
        Assert.Equal(laserOnCount, laserOffCount);
        Assert.True(g01Count > 0);
    }

    [Fact]
    public void GenericIsoDialect_EmitsFanucSyntaxWithStrictPairing()
    {
        var opts = LaserExportOptions.Default with
        {
            PostProcessor = PostProcessorKind.GenericIso,
            Kinematics = LaserKinematicsMode.FourAxis,
            RotaryAxis = LaserRotaryAxis.A,
            PierceDelayMs = 250,
        };
        var toolpath = BuildSampleToolpath(opts);

        string gcode = GCodePostProcessor.Emit(toolpath, opts);
        string[] lines = gcode.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal("%", lines[0]);
        Assert.Equal("O0001", lines[1]);
        Assert.Equal("%", lines[^1]);
        Assert.Contains("G90 G21 G17", lines);
        Assert.Contains("M07", lines);
        Assert.Contains("M03", lines);
        Assert.Contains("G04 P250", lines);
        Assert.Contains("M05", lines);
        Assert.Contains("M09", lines);
        Assert.Contains("M30", lines);

        VerifyStrictProgramInvariants(
            gcode,
            GCodePostProcessor.GetProfile(PostProcessorKind.GenericIso),
            toolpath.OrderedContours.Length,
            expectBevelAxis: false,
            expectedRotaryAxis: 'A');
    }

    [Fact]
    public void BochuFscutDialect_EmitsTubeProIsoMetadataAndM10M11()
    {
        var opts = LaserExportOptions.Default with
        {
            PostProcessor = PostProcessorKind.BochuFscut,
            Kinematics = LaserKinematicsMode.FiveAxisBevel,
            RotaryAxis = LaserRotaryAxis.C,
            PierceDelayMs = 200,
            KerfCompensationEnabled = true,
        };
        var toolpath = BuildSampleToolpath(opts, bevelDeg: 35.0);

        string gcode = GCodePostProcessor.Emit(toolpath, opts);
        string[] lines = gcode.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.NotEqual("%", lines[0]);
        Assert.DoesNotContain("O0001", lines);
        Assert.Contains("G90 G21", lines);
        Assert.Contains("M07", lines);
        Assert.Contains("M10", lines);
        Assert.Contains("G04 P200", lines);
        Assert.Contains("M11", lines);
        Assert.Contains("M09", lines);
        Assert.Contains("M30", lines);
        Assert.Contains("G41", lines);
        Assert.Contains("G40", lines);
        Assert.Contains(lines, l => l.Contains("JOB:", StringComparison.Ordinal) && l.Contains("STOCK:", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("PROFILE:", StringComparison.Ordinal) && l.Contains("SECTION:", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("KERF:", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("KINEMATICS: 5axis", StringComparison.Ordinal) && l.Contains("POST: bochu-fscut", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("B35.000", StringComparison.Ordinal));

        VerifyStrictProgramInvariants(
            gcode,
            GCodePostProcessor.GetProfile(PostProcessorKind.BochuFscut),
            toolpath.OrderedContours.Length,
            expectBevelAxis: true,
            expectedRotaryAxis: 'C');
    }

    [Fact]
    public void Siemens840DDialect_EmitsSemicolonCommentsG71G64AndSecondsDwell()
    {
        var opts = LaserExportOptions.Default with
        {
            PostProcessor = PostProcessorKind.Siemens840D,
            Kinematics = LaserKinematicsMode.FiveAxisBevel,
            RotaryAxis = LaserRotaryAxis.C,
            PierceDelayMs = 200,
        };
        var toolpath = BuildSampleToolpath(opts, bevelDeg: 25.0);

        string gcode = GCodePostProcessor.Emit(toolpath, opts);
        string[] lines = gcode.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.StartsWith("; ", lines[0], StringComparison.Ordinal);
        Assert.DoesNotContain(lines, l => l.StartsWith("(", StringComparison.Ordinal));
        Assert.Contains("G90 G71 G64", lines);
        Assert.Contains("M07", lines);
        Assert.Contains("M03", lines);
        Assert.Contains("G04 F0.200", lines);
        Assert.Contains("M05", lines);
        Assert.Contains("M09", lines);
        Assert.Contains("M30", lines);

        VerifyStrictProgramInvariants(
            gcode,
            GCodePostProcessor.GetProfile(PostProcessorKind.Siemens840D),
            toolpath.OrderedContours.Length,
            expectBevelAxis: true,
            expectedRotaryAxis: 'C');
    }

    [Fact]
    public void Emit_UnderCommaDecimalLocale_UsesStrictInvariantDecimalDots()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            var opts = LaserExportOptions.Default with
            {
                PostProcessor = PostProcessorKind.Siemens840D,
                PierceDelayMs = 150,
            };
            var toolpath = BuildSampleToolpath(opts);
            string gcode = GCodePostProcessor.Emit(toolpath, opts);

            Assert.Contains("G04 F0.150", gcode, StringComparison.Ordinal);
            VerifyStrictProgramInvariants(
                gcode,
                GCodePostProcessor.GetProfile(PostProcessorKind.Siemens840D),
                toolpath.OrderedContours.Length,
                expectBevelAxis: false,
                expectedRotaryAxis: 'C');
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public void Emit_FailClosedThrowsOnNonFiniteCoordinates()
    {
        var toolpath = BuildSampleToolpath(LaserExportOptions.Default);
        var corruptedMove = toolpath.OrderedContours[0].Moves[1] with
        {
            Target = toolpath.OrderedContours[0].Moves[1].Target with { XMm = double.NaN },
        };
        var corruptedContour = toolpath.OrderedContours[0] with
        {
            Moves = toolpath.OrderedContours[0].Moves.SetItem(1, corruptedMove),
        };
        var corrupted = toolpath with
        {
            OrderedContours = toolpath.OrderedContours.SetItem(0, corruptedContour),
        };

        Assert.Throws<InvalidOperationException>(() => GCodePostProcessor.Emit(corrupted));
    }

    [Fact]
    public void ToolpathJsonSerializer_RoundTripsAndRejectsNaNAndWritesAtomicallyWithoutBom()
    {
        var opts = LaserExportOptions.Default with
        {
            PostProcessor = PostProcessorKind.BochuFscut,
            Kinematics = LaserKinematicsMode.FiveAxisBevel,
        };
        var toolpath = BuildSampleToolpath(opts, bevelDeg: 30.0);

        string json = ToolpathJsonSerializer.Serialize(toolpath);
        Assert.Contains("\"schemaVersion\": \"argent-toolpath-v1\"", json, StringComparison.Ordinal);
        Assert.Contains("\"orderedContours\":", json, StringComparison.Ordinal);
        Assert.Contains("\"fiveAxisBevel\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("NaN", json, StringComparison.Ordinal);

        StockToolpath roundTripped = ToolpathJsonSerializer.Deserialize(json);
        Assert.Equal(toolpath.SchemaVersion, roundTripped.SchemaVersion);
        Assert.Equal(toolpath.JobId, roundTripped.JobId);
        Assert.Equal(toolpath.StockLengthMm, roundTripped.StockLengthMm);
        Assert.Equal(toolpath.OrderedContours.Length, roundTripped.OrderedContours.Length);
        Assert.Equal(toolpath.Statistics.PierceCount, roundTripped.Statistics.PierceCount);
        Assert.Equal(toolpath.Statistics.CutLengthMm, roundTripped.Statistics.CutLengthMm, precision: 6);
        Assert.Equal(toolpath.Options.PostProcessor, roundTripped.Options.PostProcessor);
        Assert.Equal(toolpath.Options.Kinematics, roundTripped.Options.Kinematics);

        // Fail-closed strict number handling rejects NaN.
        var bad = toolpath with { KerfMm = double.NaN };
        Assert.ThrowsAny<Exception>(() => ToolpathJsonSerializer.Serialize(bad));

        // Atomic UTF-8 without BOM write + directory creation + overwrite + no leftover .tmp file.
        string tempRoot = Path.Combine(Path.GetTempPath(), "argent_toolpath_test_" + Guid.NewGuid().ToString("N"));
        string nestedTarget = Path.Combine(tempRoot, "sub", "stock_1.toolpath.json");
        try
        {
            ToolpathJsonSerializer.WriteAtomicUtf8(nestedTarget, json);
            Assert.True(File.Exists(nestedTarget));
            Assert.False(File.Exists(nestedTarget + ".tmp"));

            byte[] bytes = File.ReadAllBytes(nestedTarget);
            Assert.True(bytes.Length > 3);
            Assert.False(bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "File must be UTF-8 without BOM");
            Assert.Equal(json, File.ReadAllText(nestedTarget));

            // Overwrite atomically.
            ToolpathJsonSerializer.WriteAtomicUtf8(nestedTarget, "{\"ok\":true}\n");
            Assert.Equal("{\"ok\":true}\n", File.ReadAllText(nestedTarget));
            Assert.False(File.Exists(nestedTarget + ".tmp"));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Theory]
    [InlineData(PostProcessorKind.GenericIso, LaserRotaryAxis.C)]
    [InlineData(PostProcessorKind.GenericIso, LaserRotaryAxis.A)]
    [InlineData(PostProcessorKind.BochuFscut, LaserRotaryAxis.C)]
    [InlineData(PostProcessorKind.BochuFscut, LaserRotaryAxis.A)]
    [InlineData(PostProcessorKind.Siemens840D, LaserRotaryAxis.C)]
    [InlineData(PostProcessorKind.Siemens840D, LaserRotaryAxis.A)]
    public void AllDialectsAndRotaryAxes_PassStrictPairingAndZeroPierceDelayOmitsG04(
        PostProcessorKind post,
        LaserRotaryAxis rotary)
    {
        var opts = LaserExportOptions.Default with
        {
            PostProcessor = post,
            RotaryAxis = rotary,
            PierceDelayMs = 0,
        };
        var toolpath = BuildSampleToolpath(opts);
        string gcode = GCodePostProcessor.Emit(toolpath, opts);

        Assert.DoesNotContain("G04", gcode, StringComparison.Ordinal);
        VerifyStrictProgramInvariants(
            gcode,
            GCodePostProcessor.GetProfile(post),
            toolpath.OrderedContours.Length,
            expectBevelAxis: false,
            expectedRotaryAxis: rotary == LaserRotaryAxis.A ? 'A' : 'C');
    }

    [Fact]
    public void Emit_SanitizesPercentAndControlCharsInCommentsAndRejectsNegativePierceDelay()
    {
        var opts = LaserExportOptions.Default with { PostProcessor = PostProcessorKind.GenericIso };
        var toolpath = BuildSampleToolpath(opts) with { JobId = "JOB%99\x01\r\n(bad)" };

        string gcode = GCodePostProcessor.Emit(toolpath, opts);
        string[] lines = gcode.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        // '%' may appear ONLY as the first and last tape-delimiter lines, never inside comments.
        for (int i = 1; i < lines.Length - 1; i++)
        {
            Assert.DoesNotContain("%", lines[i], StringComparison.Ordinal);
            Assert.DoesNotContain("\x01", lines[i], StringComparison.Ordinal);
        }

        Assert.Contains("JOBPCT99", gcode, StringComparison.Ordinal);
        VerifyStrictProgramInvariants(
            gcode,
            GCodePostProcessor.GetProfile(PostProcessorKind.GenericIso),
            toolpath.OrderedContours.Length,
            expectBevelAxis: false,
            expectedRotaryAxis: 'C');

        // Negative PierceDelayMs must fail closed.
        var badContour = toolpath.OrderedContours[0] with { PierceDelayMs = -10 };
        var badToolpath = toolpath with { OrderedContours = toolpath.OrderedContours.SetItem(0, badContour) };
        Assert.Throws<InvalidOperationException>(() => GCodePostProcessor.Emit(badToolpath, opts));
    }
}
