using TPNA_V2.Domain;
using TPNA_V2.Geometry.Mapping;
using TPNA_V2.Recognition.Isolation;
using Xunit.Abstractions;

namespace TPNA_V2.Geometry.IntegrationTests;

/// <summary>
/// End-to-end verification of clean raw-stock end span measurement across the isolated CAD worker,
/// wire protocol, and domain mapper on real STEP and IGES fixtures.
/// </summary>
public class CleanEndSpanTests
{
    private readonly ITestOutputHelper _output;

    public CleanEndSpanTests(ITestOutputHelper output) => _output = output;

    private static string WorkerPath => Path.Combine(
        TestPaths.RepoRoot, "src", "TPNA_V2.Recognition.Worker", "bin", "Release",
        "net10.0-windows", "TPNA_V2.Recognition.Worker.exe");

    [Theory]
    [InlineData("40x40x4SquareTubeWorkbenchChasisParts", "P1", "STEP")]
    [InlineData("40x40x4SquareTubeWorkbenchChasisParts", "P1", "IGES")]
    [InlineData("40x40x4SquareTubeWorkbenchChasisParts", "P3", "STEP")]
    [InlineData("40x40x4SquareTubeWorkbenchChasisParts", "P3", "IGES")]
    [InlineData("40x40x4SquareTubeWorkbenchChasisParts", "P5", "STEP")]
    [InlineData("32x2TubeProfileFrame", "P1", "STEP")]
    [InlineData("32x2TubeProfileFrame", "P3", "STEP")]
    public async Task RealFixtures_MeasureConsistentCleanEndSpans(string group, string part, string format)
    {
        string dir = Path.Combine(TestPaths.TestFilesDir, group, "naming", format);
        string ext = format == "STEP" ? ".step" : ".igs";
        string path = Directory.GetFiles(dir, "*" + ext)
            .Single(p => Path.GetFileName(p).StartsWith(part + "-", StringComparison.OrdinalIgnoreCase));

        var recognizer = new IsolatedPartRecognizer(new IsolatedRecognitionOptions
        {
            WorkerPath = WorkerPath,
            Timeout = TimeSpan.FromSeconds(120),
        });

        IReadOnlyList<RecognitionOutcome> outcomes = await recognizer.RecognizeBatchAsync(new[]
        {
            (new PartDefinitionId($"{group}/{part}@{format}"), Path.GetFileNameWithoutExtension(path), path),
        });

        RecognitionOutcome outcome = Assert.Single(outcomes);
        Assert.Equal(RecognitionStatus.Observed, outcome.Observation.Status);
        Assert.NotNull(outcome.Definition);

        ImportedPartDefinition def = outcome.Definition!;
        Assert.NotNull(def.LengthMm);
        Assert.NotNull(def.LeftEndCleanSpanMm);
        Assert.NotNull(def.RightEndCleanSpanMm);

        _output.WriteLine(
            $"{group}/{part}@{format}: len={def.LengthMm:F3} L={def.LeftEnd.Kind}({def.LeftEndCleanSpanMm:F3}) " +
            $"R={def.RightEnd.Kind}({def.RightEndCleanSpanMm:F3})");

        if (def.LeftEnd is SquareEndCut)
            Assert.InRange(def.LeftEndCleanSpanMm!.Value, 0.0, def.LengthMm!.Value + 0.01);
        else
            Assert.Equal(0.0, def.LeftEndCleanSpanMm!.Value);

        if (def.RightEnd is SquareEndCut)
            Assert.InRange(def.RightEndCleanSpanMm!.Value, 0.0, def.LengthMm!.Value + 0.01);
        else
            Assert.Equal(0.0, def.RightEndCleanSpanMm!.Value);

        // Clean both-ends-square tube (P1 of 40x40x4) has full clean span on both ends.
        if (group == "40x40x4SquareTubeWorkbenchChasisParts" && part == "P1")
        {
            Assert.IsType<SquareEndCut>(def.LeftEnd);
            Assert.IsType<SquareEndCut>(def.RightEnd);
            Assert.True(def.LeftEndCleanSpanMm!.Value >= def.LengthMm!.Value - 1.0,
                $"Expected full clean left span on P1 ({format}), got {def.LeftEndCleanSpanMm}");
            Assert.True(def.RightEndCleanSpanMm!.Value >= def.LengthMm!.Value - 1.0,
                $"Expected full clean right span on P1 ({format}), got {def.RightEndCleanSpanMm}");
        }
    }
}
