using TPNA_V2.Domain;
using TPNA_V2.Geometry.Mapping;
using TPNA_V2.Recognition.Isolation;

namespace TPNA_V2.Geometry.IntegrationTests;

/// <summary>
/// The extent identity, per part, is the self-check that separates a REAL end profile from a
/// plane fitted to a surface that is not planar.
///
/// <para><b>The defect this pins.</b> P3 (Ø32×2, coped both ends) reported
/// <c>A min=-11.5088 max=62.7554</c> / <c>B min=-62.7553 max=11.5089</c>. The spread (74.25 mm)
/// is right — 32·tan(66.689°) — but the profile is centred 11.5 mm INSIDE the part at both ends,
/// so <c>span + max R − min L</c> = 790.569 + 23.0 = 813.6 against a measured 790.569. A saw
/// trim only ever REMOVES material, so <c>L ≥ ~0</c> and <c>R ≤ ~0</c>; a left profile with
/// <c>min &lt; 0</c> means the datum is wrong. The cause is in the recognise path: a cope end is
/// a SADDLE (its patches are <c>Cylinder</c> surfaces, proven by the face probe), and the code
/// fitted a plane through those patch centroids. The best-fit plane crosses the axis ~11.5 mm
/// inside the material instead of at the extreme.
/// </para>
///
/// <para><b>The invariant.</b> For every fixture part:
/// <c>span + max R − min L ≈ span</c>, i.e. the profiles must not claim material outside the
/// station span. This is the cheapest test that catches a fitted plane on a non-planar end,
/// and it fails on exactly the part a miter-only suite ignores.</para>
/// </summary>
public class ExtentIdentityTests
{
    private static string WorkerPath => Path.Combine(
        TestPaths.RepoRoot, "src", "TPNA_V2.Recognition.Worker", "bin", "Release",
        "net10.0-windows", "TPNA_V2.Recognition.Worker.exe");

    private static string File(string group, string part)
    {
        string dir = Path.Combine(TestPaths.TestFilesDir, group, "naming", "STEP");
        return Directory.GetFiles(dir, "*.step")
            .Single(p => Path.GetFileName(p).StartsWith(part + "-", StringComparison.OrdinalIgnoreCase));
    }

    private async Task<RecognitionOutcome> Measure(string group, string part)
    {
        string path = File(group, part);
        var recognizer = new IsolatedPartRecognizer(new IsolatedRecognitionOptions
        {
            WorkerPath = WorkerPath,
            Timeout = TimeSpan.FromSeconds(90),
        });

        IReadOnlyList<RecognitionOutcome> outcomes = await recognizer.RecognizeBatchAsync(new[]
        {
            (new PartDefinitionId($"{group}/{part}"), Path.GetFileNameWithoutExtension(path), path),
        });
        return Assert.Single(outcomes);
    }

    /// <summary>
    /// Both ends of a saw-trimmed part lie INSIDE their datum. A left sample below ~0 or a right
    /// sample above ~0 is a datum error (a fitted plane on a saddle), not a protruding cut.
    /// </summary>
    [Theory]
    [InlineData("32x2TubeProfileFrame", "P1")]   // 45° miter both ends (planar, must pass)
    [InlineData("32x2TubeProfileFrame", "P3")]   // coped both ends  (saddle, the defect)
    public async Task A_trimmed_end_never_reports_material_outside_its_datum(string group, string part)
    {
        RecognitionOutcome o = await Measure(group, part);
        PartObservation obs = o.Observation;
        Assert.Equal(RecognitionStatus.Observed, obs.Status);

        double tol = 0.25; // millimetres; the cut edges are exact, the datum is sampled

        if (obs.EndA?.ProfileMm is { Length: > 0 } left)
        {
            Assert.True(left.Min() > -tol,
                $"left profile reaches {left.Min():F4} mm BEFORE the left datum; a saw trim only " +
                "removes material, so this is a wrong datum (fitted plane on a non-planar end?)");
        }

        if (obs.EndB?.ProfileMm is { Length: > 0 } right)
        {
            Assert.True(right.Max() < tol,
                $"right profile reaches {right.Max():F4} mm PAST the right datum; a saw trim only " +
                "removes material, so this is a wrong datum (fitted plane on a non-planar end?)");
        }
    }

    /// <summary>
    /// The identity that names the defect in one number:
    /// <c>extent = span + max R − min L</c> must equal the edge-sampled span.
    /// </summary>
    [Theory]
    [InlineData("32x2TubeProfileFrame", "P1")]
    [InlineData("32x2TubeProfileFrame", "P2")]
    [InlineData("32x2TubeProfileFrame", "P3")]
    public async Task The_profile_extent_reproduces_the_measured_span(string group, string part)
    {
        RecognitionOutcome o = await Measure(group, part);
        PartObservation obs = o.Observation;
        Assert.Equal(RecognitionStatus.Observed, obs.Status);

        double span = obs.LengthMm!.Value;
        double minL = obs.EndA?.ProfileMm is { Length: > 0 } l ? l.Min() : 0;
        double maxR = obs.EndB?.ProfileMm is { Length: > 0 } r ? r.Max() : 0;
        double derived = span + maxR - minL;

        Assert.True(Math.Abs(derived - span) <= 0.25,
            $"{part}: derived extent {derived:F3} mm (span {span:F3} + maxR {maxR:F3} − minL {minL:F3}) " +
            $"must equal the measured span {span:F3} mm; a gap means an end profile was solved " +
            "against a fitted plane instead of measured material");
    }
}
