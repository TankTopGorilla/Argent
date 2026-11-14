using System.Diagnostics;
using OcctSharp;
using TPNA_V2.Domain;
using TPNA_V2.Geometry.Cad;
using TPNA_V2.Geometry.Export;
using TPNA_V2.Geometry.Mapping;
using TPNA_V2.Geometry.Recognition;
using Xunit.Abstractions;

namespace TPNA_V2.Geometry.ImportTests;

/// <summary>
/// Gap 4 — a square/rectangular tube must be EXPORTED from its parametric section, never from
/// the 360-ray classifier sweep.
///
/// <para><b>The defect this pins.</b> <c>PartExporter.Measure</c> took the parametric branch only
/// for <c>RoundPipe</c>; every square and rectangular definition fell into
/// <c>SolidMeasurement.ScanSection</c>. One scan costs 9.5 s on a 260 mm square part and ~10 min
/// on a coped rect part, so a 19-placement job never finished (killed at 300 s).
/// <c>ScanSection</c> announces itself on stderr (<c>[phase] scan progress rays=...</c>) — that is
/// the production-observable signal this test asserts on, so it needs no test-only hook.</para>
///
/// <para>These tests run the exporter IN PROCESS (this project references the CAD slice), which is
/// the same code the isolated worker runs; they are not a substitute for the CLI end-to-end run.</para>
/// </summary>
[Collection(RealFixtureCollection.Name)]
public class ExportSectionTests
{
    /// <summary>Generous: a parametric measurement is milliseconds, one ray scan is ~10 s.</summary>
    private static readonly TimeSpan LoadBudget = TimeSpan.FromSeconds(60);

    private const double StockLengthMm = 6000;
    private const double GapMm = 3;

    private readonly ITestOutputHelper output;

    public ExportSectionTests(ITestOutputHelper output) => this.output = output;

    [Fact]
    public void Loading_and_framing_a_square_part_never_runs_the_ray_scan()
    {
        string step = Gap4Fixtures.Step(Gap4Fixtures.SquareGroup, "P1");
        var sw = Stopwatch.StartNew();

        string stderr;
        ExportPartOutcome outcome;
        TextWriter original = Console.Error;
        var capture = new StringWriter();
        Console.SetError(capture);
        PartExporter.ResetSectionTally();
        try
        {
            outcome = PartExporter.LoadAndFrame(new ExportPartInput("P1#1", step, 0, 260));
        }
        finally
        {
            Console.SetError(original);
            stderr = capture.ToString();
        }

        sw.Stop();
        ExportSectionTally tally = PartExporter.SectionTally;
        output.WriteLine($"P1 40x40x4 LoadAndFrame: {sw.Elapsed.TotalSeconds:F3} s (budget {LoadBudget.TotalSeconds:F0} s); " +
                         $"parametric={tally.Parametric} rayScan={tally.RayScan}");

        Assert.Null(outcome.Failure);
        // THE assertion: a square part has a parametric section, so the ray classifier must not run.
        Assert.DoesNotContain("scan progress", stderr, StringComparison.Ordinal);
        Assert.Equal(0, tally.RayScan);
        Assert.Equal(1, tally.Parametric);   // the section came from the parametric branch
        Assert.Equal(260.0, outcome.MeasuredLengthMm, 3);
        Assert.True(sw.Elapsed < LoadBudget,
            $"LoadAndFrame took {sw.Elapsed.TotalSeconds:F3} s (budget {LoadBudget.TotalSeconds:F0} s)");
    }

    [Fact]
    public void Every_stock_of_the_square_job_is_written_without_a_ray_scan()
    {
        IReadOnlyList<Gap4Fixtures.Row> table = Gap4Fixtures.PartTable(
            Gap4Fixtures.SquareGroup, Gap4Fixtures.SquareCsv);

        // Longest first, then first-fit into 6000 mm stocks — the stock length and gap the job's
        // own nest run uses (out/gap4: stocks=4 unplaced=0). Packed to 5800 so the measured spans
        // still have 200 mm of slack against the exporter's station check.
        var pending = new List<(string Prefix, double LengthMm)>();
        foreach (Gap4Fixtures.Row row in table)
            for (int copy = 0; copy < row.Quantity; copy++)
                pending.Add((row.Prefix, row.LengthMm));
        pending.Sort((a, b) => b.LengthMm.CompareTo(a.LengthMm));

        var stocks = new List<List<(string Prefix, double LengthMm)>>();
        foreach ((string prefix, double length) in pending)
        {
            List<(string Prefix, double LengthMm)>? target = stocks.FirstOrDefault(s =>
                s.Sum(x => x.LengthMm) + GapMm * s.Count + length <= StockLengthMm - 200);
            if (target is null)
            {
                target = new List<(string Prefix, double LengthMm)>();
                stocks.Add(target);
            }

            target.Add((prefix, length));
        }

        string dir = Path.Combine(Path.GetTempPath(), "tpna-gap4-export", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            PartExporter.ResetSectionTally();
            var sw = Stopwatch.StartNew();
            int written = 0;
            int solids = 0;
            for (int s = 0; s < stocks.Count; s++)
            {
                var items = new List<ExportPartInput>();
                double at = 0;
                for (int i = 0; i < stocks[s].Count; i++)
                {
                    (string prefix, double length) = stocks[s][i];
                    items.Add(new ExportPartInput(
                        $"{prefix}#{i}", Gap4Fixtures.Step(Gap4Fixtures.SquareGroup, prefix), at, length));
                    at += length + GapMm;
                }

                string path = Path.Combine(dir, $"stock-{s + 1}.step");
                ExportStockOutcome outcome = PartExporter.WriteStock(s + 1, "gap4", path, items, StockLengthMm);
                output.WriteLine(
                    $"stock {s + 1}: {outcome.Status} placements={outcome.PlacedCount} solids={outcome.SolidCount} " +
                    $"{(outcome.FailureReason is null ? string.Empty : "reason=" + outcome.FailureReason)}");

                Assert.Null(outcome.FailureReason);
                Assert.Equal(ExportStockOutcome.Written, outcome.Status);
                Assert.Equal(items.Count, outcome.SolidCount);
                written++;
                solids += outcome.SolidCount;
            }

            sw.Stop();
            ExportSectionTally tally = PartExporter.SectionTally;
            output.WriteLine($"stocks={written} solids={solids} in {sw.Elapsed.TotalSeconds:F3} s; " +
                             $"parametric={tally.Parametric} rayScan={tally.RayScan} " +
                             $"unusableProfile={tally.UnusableProfile} readerRefused={tally.ReaderRefused}");

            Assert.Equal(4, written);
            Assert.Equal(19, solids);
            // The whole job (7 distinct files, 19 placements, 4 stocks) must be parametric.
            Assert.Equal(0, tally.RayScan);
            Assert.True(tally.Parametric >= 7, $"parametric sections measured: {tally.Parametric}");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    // ------------------------------------------------------------------ angle agreement

    [Fact]
    public void The_parametric_angle_of_a_square_matches_the_ray_classifier()
    {
        (Shape shape, ImportedSolid solid) = Import(Gap4Fixtures.Step(Gap4Fixtures.SquareGroup, "P1"));
        try
        {
            var (axis, station) = Station(shape);
            ParametricSection parametric = ReadParametric(shape);
            Assert.True(SectionProfileAngle.TryFromSupportWidths(
                parametric.OuterWidthsMm, out double derived, out int index));

            SectionObservation ray = PartExporter.RaySection(shape, axis, station);
            double delta = Math.Abs(derived - ray.ProfileAngleDeg);
            double worst = WorstSample(parametric.OuterWidthsMm, ray.OuterWidths);
            output.WriteLine($"square P1: parametric={derived:F9} (sample {index}) ray={ray.ProfileAngleDeg:F9} " +
                             $"delta={delta:F9} mod90={Modulo90(delta):F9} profileDeltaMax={worst:E3} mm");

            // 1) The two profiles are the same 360 support widths in the same section basis.
            Assert.True(worst <= 1e-3, $"profiles differ by {worst:E3} mm");

            // 2) The derived angle points at a minimum of the RAY profile.
            double rayMin = ray.OuterWidths.Min();
            int at = ((index % ray.OuterWidths.Length) + ray.OuterWidths.Length) % ray.OuterWidths.Length;
            Assert.True(Math.Abs(ray.OuterWidths[at] - rayMin) <= 1e-3,
                $"parametric angle points at sample {at} whose ray width {ray.OuterWidths[at]:F6} " +
                $"is not the ray minimum {rayMin:F6}");

            // 3) A SQUARE is four-fold symmetric: the width profile has four equal minima (measured
            //    ties at samples 0/90/180/270), so its angle is defined modulo 90 and the ray path
            //    picks among them by floating-point noise. See the sub-plan, risk R1.
            Assert.True(Modulo90(delta) <= 0.01,
                $"square angle agreement is {Modulo90(delta):F9} degrees (limit 0.01)");
        }
        finally
        {
            solid.Dispose();
        }
    }

    [Fact]
    public void The_parametric_angle_of_a_rect_matches_the_ray_classifier_and_keeps_the_thin_axis_vertical()
    {
        string step = Gap4Fixtures.Step(Gap4Fixtures.RectGroup, "P1");
        (Shape shape, ImportedSolid solid) = Import(step);
        try
        {
            var (axis, station) = Station(shape);
            ParametricSection parametric = ReadParametric(shape);
            Assert.True(SectionProfileAngle.TryFromSupportWidths(
                parametric.OuterWidthsMm, out double derived, out int index));

            SectionObservation ray = PartExporter.RaySection(shape, axis, station);
            double delta = Math.Abs(derived - ray.ProfileAngleDeg);
            output.WriteLine($"rect P1: parametric={derived:F9} (sample {index}) ray={ray.ProfileAngleDeg:F9} " +
                             $"delta={delta:F9} parametricD={parametric.D1Mm:F4}x{parametric.D2Mm:F4} " +
                             $"rayD={ray.D1Mm:F4}x{ray.D2Mm:F4}");

            // A 60x40 section's width minimum is UNIQUE, so the exact agreement is required here.
            Assert.True(delta <= 0.01, $"rect angle agreement is {delta:F9} degrees (limit 0.01)");
            Assert.Equal(40.0, Math.Min(parametric.D1Mm, parametric.D2Mm), 3);
            Assert.Equal(40.0, ray.D1Mm, 3);   // thin axis first on both paths
            Assert.Equal(60.0, ray.D2Mm, 3);
        }
        finally
        {
            solid.Dispose();
        }

        // And the placed solid must have the THIN axis vertical (stock Z), never swapped: a 90
        // degree error here is a silent, expensive defect — the part exports rotated.
        ExportPartOutcome placed = PartExporter.LoadAndFrame(new ExportPartInput("rect#1", step, 0, 3460));
        Assert.Null(placed.Failure);
        using (placed)
        {
            Shape? moved = placed.Shape;
            Assert.NotNull(moved);
            var (y0, y1) = SolidMeasurement.Stations(moved!, (0, 1, 0));
            var (z0, z1) = SolidMeasurement.Stations(moved!, (0, 0, 1));
            output.WriteLine($"placed rect extents: Y={y1 - y0:F4} Z={z1 - z0:F4} (thin 40 must be Z)");

            Assert.Equal(40.0, z1 - z0, 3);
            Assert.Equal(60.0, y1 - y0, 3);
        }
    }

    // ------------------------------------------------------------------ helpers

    private static (Shape Shape, ImportedSolid Solid) Import(string step)
    {
        ImportedSolid? solid = CadImporter.TryImport(step, out string failure, out bool parsedButNoSolid);
        Assert.True(solid is not null, $"import failed: {failure} (parsedButNoSolid={parsedButNoSolid})");
        return (solid!.Shape, solid);
    }

    private static ((double X, double Y, double Z) Axis, double Station) Station(Shape shape)
    {
        var axis = SolidMeasurement.DetectAxis(shape, out _);
        var (tMin, tMax) = SolidMeasurement.Stations(shape, axis);
        return (axis, tMin + 0.5 * (tMax - tMin));
    }

    private static ParametricSection ReadParametric(Shape shape)
    {
        bool ok = ParametricSectionReader.TryRead(shape, out ParametricSection? section, out string? reason);
        Assert.True(ok, "parametric read refused the part: " + reason);
        return section!;
    }

    private static double WorstSample(double[] left, double[] right)
    {
        Assert.Equal(left.Length, right.Length);
        double worst = 0;
        for (int i = 0; i < left.Length; i++)
            worst = Math.Max(worst, Math.Abs(left[i] - right[i]));
        return worst;
    }

    private static double Modulo90(double delta)
    {
        double wrapped = Math.Abs(delta) % 90;
        return Math.Min(wrapped, 90 - wrapped);
    }
}
