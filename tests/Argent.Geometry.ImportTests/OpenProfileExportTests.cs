using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;
using OcctSharp;
using Argent.Domain;
using Argent.Geometry.Cad;
using Argent.Geometry.Export;
using Argent.Geometry.Mapping;
using Argent.Geometry.Recognition;

namespace Argent.Geometry.ImportTests;

/// <summary>
/// PHASE 4 — EXPORT an open profile (CHANNEL / ANGLE) oriented as the shop cuts it, WITHOUT a 360-ray
/// scan.
///
/// <para><b>The defect these tests pin.</b> <c>PartExporter.Measure</c> asks
/// <c>ParametricSectionReader</c> first; that reader only understands closed tubes
/// (<c>"RoundPipe" | "Square" | "RectangularTube"</c>) and refuses both open fixtures at the face
/// census — measured: the channel's <i>cylinder body radii are not coaxial (axis origins 76.355 mm
/// apart)</i>, the angle's <i>cylinder body group has 2 distinct radii</i>. The refusal falls through
/// to <c>RaySection</c>'s 360-ray sweep, which measured <b>38.4 s for ONE stock</b> and made the CLI
/// batch exceed its worker budget (<c>out/p4/u-export-base.log</c>).</para>
///
/// <para><b>Why <c>RayScan == 0</c> is THE assertion.</b> A test that only asserted "the export
/// succeeded" would pass on the ray path as soon as it were fast enough. <c>ExportSectionTally.RayScan</c>
/// is incremented inside <c>RaySection</c> itself, so zero is proof the new contour arm was taken.</para>
///
/// <para><b>Why the orientation is asserted on the RE-IMPORTED file, from side occupancies.</b> The
/// project rule is that a bounding box is never a nesting or export input, and the exporter's own
/// <c>ProfileAngleDeg</c> is the claim under test. So every orientation assertion below re-opens the
/// written STEP, cuts each solid at mid-length in the STOCK frame, and measures which of the four
/// sides of the outline's own minimum-area rectangle the material lies on. A hook that is present but
/// dead, or an angle that is right for the channel by coincidence, cannot satisfy that.</para>
/// </summary>
[Collection(RealFixtureCollection.Name)]   // PartExporter's section tally is process-wide
public class OpenProfileExportTests
{
    /// <summary>A parametric/contour measurement is milliseconds; one ray scan measured 38.4 s.</summary>
    private static readonly TimeSpan LoadBudget = TimeSpan.FromSeconds(20);

    private const double StockLengthMm = 6000;
    private const double GapMm = 3;

    // ---- measured on the real fixtures (out/p4/probe1.txt), never read back from the code
    private const double ChannelWebThicknessMm = 5.500;
    private const double ChannelFlangeThicknessMm = 7.789;
    private const double AngleLegThicknessMm = 9.000;
    private const double AngleLegExtentMm = 110.000;

    /// <summary>Fraction of a side the outline must cover to be called FULL / BARE.</summary>
    private const double FullFraction = 0.75;
    private const double BareFraction = 0.25;

    private readonly Xunit.Abstractions.ITestOutputHelper output;

    public OpenProfileExportTests(Xunit.Abstractions.ITestOutputHelper output) => this.output = output;

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Argent.sln"))) return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException("Argent.sln not found above " + AppContext.BaseDirectory);
    }

    private static string Fixture(params string[] segments) =>
        Path.Combine(new[] { RepoRoot() }.Concat(segments).ToArray());

    private const string ChannelP1 = "P1-C channel 80 X 8 x 860.step";
    private const string AngleP1 = "P1-L L110X110X9(1)[11].step";
    private const string AngleP2 = "P2-L L110X110X9(1)[1].step";
    private const string AngleP3 = "P3-L L110X110X9(1)[2].step";
    private const string AngleP4 = "P4-L L110X110X9(1)[8].step";

    private static string ChannelStep(string file = ChannelP1) =>
        Fixture("TestFiles", "U profile - 80x8", "STEP", file);

    private static string AngleStep(string file = AngleP1) =>
        Fixture("TestFiles", "L Profile", "STEP", file);

    private static string IBeamStep(string file) =>
        Fixture("TestFiles", "I Profile", "STEP", file);

    // ============================================================ 1. no ray scan (THE assertion)

    [Fact]
    public void A_channel_placement_frames_with_ZERO_ray_scans()
    {
        string step = ChannelStep();
        Assert.True(File.Exists(step), "fixture missing: " + step);

        TextWriter original = Console.Error;
        var capture = new StringWriter();
        Console.SetError(capture);
        PartExporter.ResetSectionTally();
        var sw = Stopwatch.StartNew();
        ExportPartOutcome outcome;
        try
        {
            outcome = PartExporter.LoadAndFrame(new ExportPartInput("P1#1", step, 0, 860));
        }
        finally
        {
            Console.SetError(original);
        }

        sw.Stop();
        ExportSectionTally tally = PartExporter.SectionTally;
        output.WriteLine($"channel P1: {sw.Elapsed.TotalSeconds:F3} s, parametric={tally.Parametric} " +
                         $"openProfile={tally.OpenProfile} rayScan={tally.RayScan} " +
                         $"unusable={tally.UnusableProfile} readerRefused={tally.ReaderRefused}");

        Assert.Null(outcome.Failure);
        using (outcome)
        {
            Assert.Equal(860.0, outcome.MeasuredLengthMm, 3);
        }

        // THE assertion: the 360-ray sweep increments RayScan inside RaySection; it must not run.
        Assert.Equal(0, tally.RayScan);
        Assert.Equal(1, tally.OpenProfile);      // the section came from the OPEN arm
        Assert.DoesNotContain("scan progress", capture.ToString(), StringComparison.Ordinal);
        Assert.True(sw.Elapsed < LoadBudget,
            $"framing the channel took {sw.Elapsed.TotalSeconds:F3} s (budget {LoadBudget.TotalSeconds:F0} s)");
    }

    [Fact]
    public void An_angle_placement_frames_with_ZERO_ray_scans()
    {
        string step = AngleStep();
        Assert.True(File.Exists(step), "fixture missing: " + step);

        TextWriter original = Console.Error;
        var capture = new StringWriter();
        Console.SetError(capture);
        PartExporter.ResetSectionTally();
        var sw = Stopwatch.StartNew();
        ExportPartOutcome outcome;
        try
        {
            outcome = PartExporter.LoadAndFrame(new ExportPartInput("P1#1", step, 0, 1700));
        }
        finally
        {
            Console.SetError(original);
        }

        sw.Stop();
        ExportSectionTally tally = PartExporter.SectionTally;
        output.WriteLine($"angle P1: {sw.Elapsed.TotalSeconds:F3} s, parametric={tally.Parametric} " +
                         $"openProfile={tally.OpenProfile} rayScan={tally.RayScan} " +
                         $"unusable={tally.UnusableProfile} readerRefused={tally.ReaderRefused}");

        Assert.Null(outcome.Failure);
        using (outcome)
        {
            Assert.Equal(1700.0, outcome.MeasuredLengthMm, 3);
        }

        Assert.Equal(0, tally.RayScan);
        Assert.Equal(1, tally.OpenProfile);
        Assert.DoesNotContain("scan progress", capture.ToString(), StringComparison.Ordinal);
        Assert.True(sw.Elapsed < LoadBudget,
            $"framing the angle took {sw.Elapsed.TotalSeconds:F3} s (budget {LoadBudget.TotalSeconds:F0} s)");
    }

    // ============================================================ 2. orientation, from the re-imported file

    /// <summary>
    /// THE CHANNEL ORIENTATION PROOF. Writes a real stock containing ONE channel, re-opens it, and
    /// measures the outline at mid-length in the STOCK frame:
    /// <list type="number">
    /// <item>a FULL-thickness band of material at the TOP (+Z) — the web, 5.500 mm measured;</item>
    /// <item>a BARE side at the BOTTOM (−Z) — the open mouth;</item>
    /// <item>the two flanges are vertical: the section's Z extent is the outline's SHORT extent
    /// (45.000, the flange projection) and its Y extent is the long one (80.000, the mouth).</item>
    /// </list>
    /// A bounding box would be satisfied by any roll; these three are side occupancies and
    /// thicknesses.
    /// </summary>
    [Fact]
    public void The_exported_channel_keeps_the_web_UP_and_the_mouth_DOWN()
    {
        string dir = Path.Combine(Path.GetTempPath(), "argent-p4-u", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "channel.step");
            PartExporter.ResetSectionTally();
            ExportStockOutcome stock = PartExporter.WriteStock(
                1, "p4", path,
                new[] { new ExportPartInput("P1#1", ChannelStep(), 0, 860) },
                StockLengthMm);

            output.WriteLine($"channel stock: {stock.Status} solids={stock.SolidCount} " +
                             $"X=[{stock.BBoxXMin:F4},{stock.BBoxXMax:F4}] " +
                             $"Y=[{stock.BBoxYMin:F4},{stock.BBoxYMax:F4}] " +
                             $"Z=[{stock.BBoxZMin:F4},{stock.BBoxZMax:F4}] " +
                             $"rayScan={PartExporter.SectionTally.RayScan} " +
                             $"reason={stock.FailureReason ?? "-"}");
            Assert.Equal(ExportStockOutcome.Written, stock.Status);
            Assert.Equal(1, stock.SolidCount);

            StockSection section = ReadStockSection(path, solidIndex: 0);
            foreach (string line in section.Describe()) output.WriteLine("   " + line);

            // 1) the WEB is the top face. The web is a slab perpendicular to the outline's SHORT axis,
            //    spanning the whole mouth width; in the stock frame the SHORT axis is vertical (+Z),
            //    so a sweep along Z at the middle of the mouth width crosses the web and nothing else.
            //    Measured on the real fixture: 5.500 mm (out/p4/probe3.txt).
            output.WriteLine($"   material run along +Z at mid-mouth = {section.RunAlongZMm:F4} mm " +
                             $"(web {ChannelWebThicknessMm:F3}), touching +Z = {section.RunTouchesPlusZ}");
            Assert.True(section.RunTouchesPlusZ,
                "the web must be the +Z (UP) face: no material interval reaches the top of the section");
            Assert.Equal(ChannelWebThicknessMm, section.RunAlongZMm, 0.05);

            // 2) the MOUTH is the bottom: the −Z side is BARE
            output.WriteLine($"   occupancy at -Z = {section.OccupancyAtMinusZMm:F4} (bare <= {BareFraction})");
            Assert.True(section.OccupancyAtMinusZMm <= BareFraction,
                $"the open face must point -Z (DOWN); occupancy at -Z measured " +
                $"{section.OccupancyAtMinusZMm:F4}, at +Z {section.OccupancyAtPlusZMm:F4}");

            // 3) the flanges are vertical: Z carries the SHORT extent (45.000 flange projection),
            //    Y the LONG one (80.000 mouth width) — i.e. the part has NOT been rolled 90 degrees.
            output.WriteLine($"   section extents: Y={section.ExtentYMm:F4} Z={section.ExtentZMm:F4} " +
                             $"(mouth 80 in Y, flange 45 in Z)");
            Assert.Equal(80.000, section.ExtentYMm, 0.05);
            Assert.Equal(45.000, section.ExtentZMm, 0.05);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    /// <summary>
    /// THE ANGLE ORIENTATION PROOF. Writes a stock containing ONE angle and measures the outline at
    /// mid-length in the STOCK frame:
    /// <list type="number">
    /// <item>one leg's outer face is the BOTTOM face: a FULL occupancy at −Z;</item>
    /// <item>the section's Z extent is exactly one leg (110.000) and its Y extent is the same
    /// 110.000 — an equal-leg angle laid with a leg flat;</item>
    /// <item>the open corner is at the TOP: the two inner (bare) faces meet in the +Z half, which the
    /// material run at the TOP of the section proves (at the top the section is only the standing
    /// leg's thickness, 9.000 mm, not 110).</item>
    /// </list>
    /// </summary>
    [Fact]
    public void The_exported_angle_lays_a_leg_FLAT_and_leaves_the_open_corner_UP()
    {
        string dir = Path.Combine(Path.GetTempPath(), "argent-p4-l", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "angle.step");
            PartExporter.ResetSectionTally();
            ExportStockOutcome stock = PartExporter.WriteStock(
                1, "p4", path,
                new[] { new ExportPartInput("P1#1", AngleStep(), 0, 1700) },
                StockLengthMm);

            output.WriteLine($"angle stock: {stock.Status} solids={stock.SolidCount} " +
                             $"Z=[{stock.BBoxZMin:F4},{stock.BBoxZMax:F4}] " +
                             $"rayScan={PartExporter.SectionTally.RayScan} " +
                             $"reason={stock.FailureReason ?? "-"}");
            Assert.Equal(ExportStockOutcome.Written, stock.Status);
            Assert.Equal(1, stock.SolidCount);

            StockSection section = ReadStockSection(path, solidIndex: 0);
            foreach (string line in section.Describe()) output.WriteLine("   " + line);

            // 1) a leg's outer face is the BOTTOM face: the −Z side is FULL (a leg lies flat there)
            output.WriteLine($"   occupancy at -Z = {section.OccupancyAtMinusZMm:F4} (full >= {FullFraction})");
            Assert.True(section.OccupancyAtMinusZMm >= FullFraction,
                $"a leg's outer face must lie flat on -Z; occupancy at -Z measured " +
                $"{section.OccupancyAtMinusZMm:F4}, at +Z {section.OccupancyAtPlusZMm:F4}");

            // 2) both section extents are one leg — an equal-leg angle, laid flat, not rolled 90 deg
            output.WriteLine($"   section extents: Y={section.ExtentYMm:F4} Z={section.ExtentZMm:F4} " +
                             $"(one leg {AngleLegExtentMm:F3})");
            Assert.Equal(AngleLegExtentMm, section.ExtentYMm, 0.05);
            Assert.Equal(AngleLegExtentMm, section.ExtentZMm, 0.05);

            // 3) the OPEN CORNER is UP: a sweep along Z at the FAR edge of the mouth width (a quarter in
            //    from the standing leg) crosses ONE material interval, the flat leg's own thickness
            //    (9.000) — above it is open air, which is what makes the corner open at the top.
            output.WriteLine($"   material run along +Z at the far edge = {section.RunAtFarEdgeMm:F4} mm " +
                             $"(leg {AngleLegThicknessMm:F3}), touching -Z = {section.FarEdgeTouchesMinusZ}");
            Assert.True(section.FarEdgeTouchesMinusZ,
                "the flat leg's outer face must be the -Z (BOTTOM) face");
            Assert.Equal(AngleLegThicknessMm, section.RunAtFarEdgeMm, 0.05);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    // ============================================================ 3. re-import + disjointness

    /// <summary>
    /// A written open-profile stock must RE-OPEN as exactly one solid per placement, and the placed
    /// parts must be disjoint (pairwise boolean intersection volume 0 mm3 — a real geometric test, not
    /// a span comparison). Three channel placements, one stock.
    /// </summary>
    [Fact]
    public void The_exported_open_stock_reimports_with_the_expected_solids_and_is_DISJOINT()
    {
        string dir = Path.Combine(Path.GetTempPath(), "argent-p4-disjoint", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "channel-stock.step");
            var items = new List<ExportPartInput>();
            double at = 0;
            for (int i = 0; i < 3; i++)
            {
                items.Add(new ExportPartInput($"P1#{i + 1}", ChannelStep(), at, 860));
                at += 860 + GapMm;
            }

            PartExporter.ResetSectionTally();
            ExportStockOutcome stock = PartExporter.WriteStock(1, "p4", path, items, StockLengthMm);
            output.WriteLine($"3-placement stock: {stock.Status} solids={stock.SolidCount} " +
                             $"rayScan={PartExporter.SectionTally.RayScan}");
            Assert.Equal(ExportStockOutcome.Written, stock.Status);
            Assert.Equal(3, stock.SolidCount);
            Assert.Equal(0, PartExporter.SectionTally.RayScan);

            using Shape compound = ShapeExchange.ReadStep(path);
            Shape[] solids = compound.GetSubShapes(ShapeKind.Solid);
            Assert.Equal(3, solids.Length);

            for (int i = 0; i < solids.Length; i++)
            {
                var (x0, x1) = SolidMeasurement.Stations(solids[i], (1, 0, 0));
                output.WriteLine($"   solid {i}: X=[{x0:F4},{x1:F4}] span={x1 - x0:F4} " +
                                 $"volume={Volume(solids[i]):F3} mm3");
                Assert.Equal(860.0, x1 - x0, 3);
            }

            for (int i = 0; i < solids.Length; i++)
            {
                for (int j = i + 1; j < solids.Length; j++)
                {
                    using Shape common = solids[i].Common(solids[j]);
                    double overlap = Volume(common);
                    output.WriteLine($"   solids {i}&{j} intersection = {overlap:E3} mm3");
                    Assert.True(Math.Abs(overlap) <= 1e-6,
                        $"solids {i} and {j} overlap by {overlap:E6} mm3 - the stock is not disjoint");
                }
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    // ============================================================ 4. the closed tube is untouched

    /// <summary>
    /// THE CLOSED-TUBE GATE. A square-tube stock exported after this change must be NUMERICALLY
    /// identical to the pre-change export, and must still never scan.
    ///
    /// <para><b>Why not a file hash.</b> Measured this session: <c>ShapeExchange.WriteStep</c> stamps a
    /// wall-clock time and a per-process translator counter into every file, so two writes of the SAME
    /// in-memory compound one second apart differ (<c>5831792e…</c> vs <c>41febd8a…</c>,
    /// <c>out/p4/probe2.txt</c> §A). "Byte-identical output" is therefore not a testable claim about a
    /// STEP file — what is testable, and what the gate means, is that every measured number is
    /// unchanged: per-solid station spans, per-solid volume, solid count, and zero ray scans.</para>
    /// </summary>
    [Fact]
    public void A_closed_square_tube_export_is_numerically_unchanged_and_never_scans()
    {
        string step = Gap4Fixtures.Step(Gap4Fixtures.SquareGroup, "P1");
        string dir = Path.Combine(Path.GetTempPath(), "argent-p4-sq", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "sq.step");
            PartExporter.ResetSectionTally();
            ExportStockOutcome stock = PartExporter.WriteStock(
                1, "sq", path,
                new[] { new ExportPartInput("P1#1", step, 0, 260) },
                StockLengthMm);

            output.WriteLine($"square stock: {stock.Status} solids={stock.SolidCount} " +
                             $"parametric={PartExporter.SectionTally.Parametric} " +
                             $"openProfile={PartExporter.SectionTally.OpenProfile} " +
                             $"rayScan={PartExporter.SectionTally.RayScan} " +
                             $"reason={stock.FailureReason ?? "-"}");
            Assert.Equal(ExportStockOutcome.Written, stock.Status);
            Assert.Equal(1, stock.SolidCount);

            // The closed path must be the PARAMETRIC one, exactly as before.
            Assert.Equal(1, PartExporter.SectionTally.Parametric);
            Assert.Equal(0, PartExporter.SectionTally.OpenProfile);
            Assert.Equal(0, PartExporter.SectionTally.RayScan);

            using Shape compound = ShapeExchange.ReadStep(path);
            Shape[] solids = compound.GetSubShapes(ShapeKind.Solid);
            Shape solid = Assert.Single(solids);

            var (x0, x1) = SolidMeasurement.Stations(solid, (1, 0, 0));
            var (y0, y1) = SolidMeasurement.Stations(solid, (0, 1, 0));
            var (z0, z1) = SolidMeasurement.Stations(solid, (0, 0, 1));
            double volume = Volume(solid);
            output.WriteLine($"   solid: X=[{x0:F4},{x1:F4}] Y=[{y0:F4},{y1:F4}] Z=[{z0:F4},{z1:F4}] " +
                             $"volume={volume:F3}");

            // Measured on the PRE-CHANGE export through this same exporter
            // (out/p4/probe3.txt, out/p4/probe3-stocks/sq.step): span 260.000, Y and Z both 40.000
            // centred on 0, volume 139047.076 mm3.
            Assert.Equal(260.0, x1 - x0, 3);
            Assert.Equal(40.0, y1 - y0, 3);
            Assert.Equal(40.0, z1 - z0, 3);
            Assert.Equal(-20.0, y0, 3);
            Assert.Equal(-20.0, z0, 3);
            Assert.Equal(139047.076, volume, 0.01);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    /// <summary>
    /// The whole closed square JOB (7 distinct files, 19 placements, 4 stocks) must still export with
    /// <c>RayScan == 0</c> and <c>OpenProfile == 0</c> — the closed path must not acquire the new arm.
    /// </summary>
    [Fact]
    public void The_whole_square_job_exports_without_touching_the_open_arm_or_the_ray_path()
    {
        IReadOnlyList<Gap4Fixtures.Row> table = Gap4Fixtures.PartTable(
            Gap4Fixtures.SquareGroup, Gap4Fixtures.SquareCsv);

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

        string dir = Path.Combine(Path.GetTempPath(), "argent-p4-sqjob", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            PartExporter.ResetSectionTally();
            var sw = Stopwatch.StartNew();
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

                ExportStockOutcome outcome = PartExporter.WriteStock(
                    s + 1, "sqjob", Path.Combine(dir, $"stock-{s + 1}.step"), items, StockLengthMm);
                Assert.Equal(ExportStockOutcome.Written, outcome.Status);
                solids += outcome.SolidCount;
            }

            sw.Stop();
            ExportSectionTally tally = PartExporter.SectionTally;
            output.WriteLine($"square job: stocks={stocks.Count} solids={solids} in {sw.Elapsed.TotalSeconds:F3} s; " +
                             $"parametric={tally.Parametric} openProfile={tally.OpenProfile} rayScan={tally.RayScan}");

            Assert.Equal(4, stocks.Count);
            Assert.Equal(19, solids);
            Assert.Equal(0, tally.RayScan);
            Assert.Equal(0, tally.OpenProfile);
            Assert.True(tally.Parametric >= 7, $"parametric sections measured: {tally.Parametric}");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    // ============================================ 4b. EVERY POSE orients the same way (frame rotation)

    /// <summary>
    /// THE POSE-INVARIANCE PROOF, and the test that pins the reader's frame-rotation CARRY.
    ///
    /// <para>The four real angle parts are the same profile in four poses, and their minimum-area
    /// frames sit at <b>0°, 90°, −90° and 90°</b> inside the section basis (measured, see
    /// <c>OpenProfileFacingRuleTests.Measured</c>). An orientation rule that used a CONSTANT frame
    /// angle would orient P1 and roll the other three. A mutant that replaces the carried rotation with
    /// <c>(1, 0)</c> leaves this benchmark green when only P1 is exported — which is exactly what
    /// happened on the first run: mutation 3 SURVIVED until this test existed
    /// (<c>out/p4/mut3.log</c>: 8/8 passed with the carry destroyed).</para>
    ///
    /// <para>Every pose must therefore export with the SAME physical facing: a leg's outer face FULL on
    /// the bottom (−Z), the open corner at the top, the section 110 x 110, and ZERO ray scans.</para>
    /// </summary>
    /// <para>Each pose carries its own planned length (measured from the fixture): the four parts are
    /// 1700 / 1020 / 1720 / 1300 mm. Passing one length for all four failed three of them on the LENGTH
    /// gate before any geometry was measured — a test defect, not a production one.</para>
    [Theory]
    [InlineData(AngleP1, 1700.0)]
    [InlineData(AngleP2, 1020.0)]
    [InlineData(AngleP3, 1720.0)]
    [InlineData(AngleP4, 1300.0)]
    public void Every_angle_pose_exports_a_leg_FLAT_and_the_open_corner_UP(string file, double lengthMm)
    {
        string dir = Path.Combine(Path.GetTempPath(), "argent-p4-pose", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "angle.step");
            PartExporter.ResetSectionTally();
            ExportStockOutcome stock = PartExporter.WriteStock(
                1, "p4", path,
                new[] { new ExportPartInput("P1#1", AngleStep(file), 0, lengthMm) },
                StockLengthMm);

            output.WriteLine($"{file}: {stock.Status} solids={stock.SolidCount} " +
                             $"rayScan={PartExporter.SectionTally.RayScan} " +
                             $"reason={stock.FailureReason ?? "-"}");
            Assert.Equal(ExportStockOutcome.Written, stock.Status);
            Assert.Equal(1, stock.SolidCount);

            // The wire, per pose: no pose may reach the ray path.
            Assert.Equal(0, PartExporter.SectionTally.RayScan);
            Assert.Equal(1, PartExporter.SectionTally.OpenProfile);

            StockSection section = ReadStockSection(path, solidIndex: 0);
            foreach (string line in section.Describe()) output.WriteLine("   " + line);

            // The SAME physical facing in every pose: a leg flat on the bottom, open corner up.
            Assert.True(section.OccupancyAtMinusZMm >= FullFraction,
                $"{file}: a leg's outer face must lie flat on -Z; occupancy at -Z measured " +
                $"{section.OccupancyAtMinusZMm:F4}, at +Z {section.OccupancyAtPlusZMm:F4}");
            Assert.Equal(AngleLegExtentMm, section.ExtentYMm, 0.05);
            Assert.Equal(AngleLegExtentMm, section.ExtentZMm, 0.05);
            Assert.True(section.FarEdgeTouchesMinusZ,
                $"{file}: the flat leg's outer face must be the -Z (BOTTOM) face");
            Assert.Equal(AngleLegThicknessMm, section.RunAtFarEdgeMm, 0.05);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    // ============================================================ 5. the refusal is reachable

    /// <summary>
    /// THE NEGATIVE CONTROL at export level: a concave open outline whose occupancy matches NEITHER
    /// locked rule must FAIL the placement by name — never export it in an arbitrary orientation, and
    /// never fall into the ray path to "decide".
    ///
    /// <para>The shape is <c>Gap5Solids.VNotchedBar()</c>: an 80 x 50 solid bar with ONE V notch in its
    /// top face, run along the full length. At the mid-length cut the outline has exactly ONE reflex run,
    /// so it passes the mouth screen and REACHES THE SIDE-OCCUPANCY ARM — the rule this phase adds. Its
    /// occupancies are three full sides and a notched side covered 0.2500: not full, not bare, so there
    /// is no mouth between two legs. That is neither a channel (3 full + a BARE mouth) nor an angle
    /// (2 ADJACENT full), and the exporter must refuse the placement by name and must not scan.</para>
    /// <para><b>Two weaker fixtures rejected by measurement, recorded so they are not re-tried.</b>
    /// <c>KeywayBar</c>: its keyway ends at 90 mm of a 200 mm bar, so the mid-span cut is a plain CIRCLE
    /// and the refusal comes from the CONVEXITY arm (<c>out/p4/green-import2.log</c>).
    /// <c>SlottedBar</c>: its slot is open at the top face, so the outline carries TWO reflex runs and
    /// the one-mouth screen refuses it (<c>out/p4/green-import3v.log</c>). Both prove the ray path is not
    /// entered, but neither reaches the occupancy rule — a weaker test wearing the strong one's name.</para>
    /// </summary>
    [Fact]
    public void An_open_outline_that_matches_neither_rule_is_REFUSED_by_name_not_exported()
    {
        string dir = Path.Combine(Path.GetTempPath(), "argent-p4-refuse", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string step = Path.Combine(dir, "v-notched-bar.step");
            using (Shape shape = Gap5Solids.VNotchedBar())
            {
                ShapeExchange.WriteStep(shape, step);
            }

            PartExporter.ResetSectionTally();
            ExportPartOutcome outcome = PartExporter.LoadAndFrame(
                new ExportPartInput("bar#1", step, 0, 200));
            using (outcome)
            {
                ExportSectionTally tally = PartExporter.SectionTally;
                output.WriteLine($"v-notched bar: failure='{outcome.Failure}' shape={(outcome.Shape is null ? "null" : "present")} " +
                                 $"openProfile={tally.OpenProfile} rayScan={tally.RayScan} " +
                                 $"unusable={tally.UnusableProfile} readerRefused={tally.ReaderRefused}");

                Assert.NotNull(outcome.Failure);
                Assert.Null(outcome.Shape);      // nothing to write: no arbitrary orientation escapes

                // The refusal names the shape it refused, in the reader's own vocabulary.
                Assert.Contains("channel", outcome.Failure, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("angle", outcome.Failure, StringComparison.OrdinalIgnoreCase);

                // ...and it came from the OCCUPANCY arm, not an earlier screen. Without this the test
                // would still pass on a shape refused for having two mouths or for convexity, i.e. it
                // would not exercise the rule this phase adds at all (measured: two such fixtures).
                Assert.Contains("full side", outcome.Failure, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("reflex run", outcome.Failure, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("CONVEX", outcome.Failure, StringComparison.OrdinalIgnoreCase);

                // A refusal is a VERDICT, not a licence to scan.
                Assert.Equal(0, tally.RayScan);
                Assert.Equal(0, tally.OpenProfile);
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    // ============================================================ oracles

    /// <summary>
    /// One solid's mid-length cross-section, measured in the STOCK frame from the file on disk. Every
    /// number is a side occupancy or a material interval of the outline's own minimum-area rectangle —
    /// no bounding box is consulted for orientation.
    /// </summary>
    /// <param name="ExtentYMm">Section extent along stock Y (horizontal).</param>
    /// <param name="ExtentZMm">Section extent along stock Z (vertical).</param>
    /// <param name="OccupancyAtPlusZMm">Outline coverage of the side at the section's +Z extreme.</param>
    /// <param name="OccupancyAtMinusZMm">Outline coverage of the side at the section's −Z extreme.</param>
    /// <param name="RunAlongZMm">Material run along Z at the middle of Y (the mouth width, for a
    /// channel; the standing leg's face for an angle).</param>
    /// <param name="RunTouchesPlusZ">True when that run reaches the top (+Z) of the section.</param>
    /// <param name="RunAtFarEdgeMm">Material run along Z at 3/4 of the Y range, i.e. away from the
    /// standing leg of an angle or from one flange of a channel.</param>
    /// <param name="FarEdgeTouchesMinusZ">True when the far-edge run reaches the bottom (−Z).</param>
    private sealed record StockSection(
        double ExtentYMm,
        double ExtentZMm,
        double OccupancyAtPlusZMm,
        double OccupancyAtMinusZMm,
        double RunAlongZMm,
        bool RunTouchesPlusZ,
        double RunAtFarEdgeMm,
        bool FarEdgeTouchesMinusZ)
    {
        public IEnumerable<string> Describe()
        {
            yield return $"stock section: Y extent {ExtentYMm:F4}, Z extent {ExtentZMm:F4}";
            yield return $"  occupancy at +Z {OccupancyAtPlusZMm:F4} (UP), at -Z {OccupancyAtMinusZMm:F4} (DOWN)";
            yield return $"  run along Z at mid-mouth {RunAlongZMm:F4} mm (touches +Z: {RunTouchesPlusZ}); " +
                         $"at the far edge {RunAtFarEdgeMm:F4} mm (touches -Z: {FarEdgeTouchesMinusZ})";
        }
    }

    private static StockSection ReadStockSection(string path, int solidIndex)
    {
        using Shape compound = ShapeExchange.ReadStep(path);
        Shape[] solids = compound.GetSubShapes(ShapeKind.Solid);
        Assert.True(solidIndex < solids.Length,
            $"the stock re-reads as {solids.Length} solids; solid {solidIndex} does not exist");
        Shape solid = solids[solidIndex];

        var (x0, x1) = SolidMeasurement.Stations(solid, (1, 0, 0));
        double mid = 0.5 * (x0 + x1);

        // Cut PERPENDICULAR TO THE STOCK AXIS (+X). In that basis SectionContourMath reports
        // u = +Z and v = −Y (measured: out/p4/probe3.txt), so u is the vertical axis and v the
        // horizontal one with its sign inverted.
        bool read = ContourSectionReader.TryRead(solid, (1, 0, 0), mid, out SectionContour? contour, out string? why);
        Assert.True(read, $"the exported solid's mid-length section must read: {why}");

        ContourLoop outer = contour!.Loops.Single(l => l.IsOuter);
        var (minU, maxU, minV, maxV) = SectionContourMath.Extents(outer);
        double lowU = Math.Min(minU, maxU), highU = Math.Max(minU, maxU);
        double lowV = Math.Min(minV, maxV), highV = Math.Max(minV, maxV);

        // u runs along +Z, v along −Y: extents map straight across, occupancies swap sides.
        double extentY = highV - lowV;
        double extentZ = highU - lowU;
        double occPlusZ = Occupancy(outer, highU, along: Axis.U, lowU, highU, lowV, highV);
        double occMinusZ = Occupancy(outer, lowU, along: Axis.U, lowU, highU, lowV, highV);

        // Material run along u (i.e. vertically) at a chosen fraction of v.
        RunTail midRun = RunAlongU(outer, vFraction: 0.5, lowU, highU, lowV, highV);
        RunTail farRun = RunAlongU(outer, vFraction: 0.75, lowU, highU, lowV, highV);

        return new StockSection(extentY, extentZ, occPlusZ, occMinusZ,
            midRun.RunMm, midRun.TouchesHigh, farRun.RunMm, farRun.TouchesLow);
    }

    private enum Axis { U, V }

    /// <summary>
    /// Arc length of the outline lying ON the side at <paramref name="limit"/> — the same definition
    /// <c>ContourSectionReader.SideOccupancy</c> uses, applied directly in the section's own (u, v).
    /// </summary>
    private static double Occupancy(
        ContourLoop loop, double limit, Axis along, double lowU, double highU, double lowV, double highV)
    {
        bool alongU = along == Axis.U;
        double sideLength = alongU ? highV - lowV : highU - lowU;
        double sum = 0;
        for (int i = 0; i < loop.Points.Length; i++)
        {
            (double aU, double aV) = loop.Points[i];
            (double bU, double bV) = loop.Points[(i + 1) % loop.Points.Length];
            double aFixed = alongU ? aU : aV, bFixed = alongU ? bU : bV;
            if (Math.Abs(aFixed - limit) > 0.05 || Math.Abs(bFixed - limit) > 0.05) continue;
            double aAlong = alongU ? aV : aU, bAlong = alongU ? bV : bU;
            sum += Math.Abs(bAlong - aAlong);
        }

        return sum / sideLength;
    }

    /// <summary>
    /// The material interval crossed by a ray along U at <paramref name="vFraction"/> of the V range,
    /// restricted to the interval that reaches the HIGH-U (top) side; false when no interval does.
    /// This is the "how thick is the member against the top face" measurement: 5.500 for a channel's
    /// web seen from +Z, 9.000 for an angle's flat leg seen from the top of the standing leg.
    /// </summary>
    /// <summary>
    /// WHICH END a run reaches, both reported. A run that reaches the TOP proves "thick material
    /// against the top face" (a channel's web seen from +Z); a run that reaches the BOTTOM proves "a
    /// member's outer face lies flat on the bottom" (an angle's leg). Reporting only one end made the
    /// angle test ask a top-face question and read the answer as a bottom-face fact.
    /// </summary>
    private readonly record struct RunTail(double RunMm, bool TouchesHigh, bool TouchesLow);

    private static RunTail RunAlongU(
        ContourLoop loop, double vFraction, double lowU, double highU, double lowV, double highV)
    {
        double at = lowV + vFraction * (highV - lowV);
        var crossings = new List<double>();
        for (int i = 0; i < loop.Points.Length; i++)
        {
            (double aU, double aV) = loop.Points[i];
            (double bU, double bV) = loop.Points[(i + 1) % loop.Points.Length];
            if ((aV > at) == (bV > at)) continue;
            double span = bV - aV;
            if (Math.Abs(span) < 1e-15) continue;
            crossings.Add(aU + (bU - aU) * (at - aV) / span);
        }

        crossings.Sort();
        if (crossings.Count < 2) return new RunTail(0.0, false, false);

        // Prefer the interval that reaches the +U extreme; otherwise the last (highest) interval. Both
        // end-flags are always answered from the interval actually reported.
        int chosen = crossings.Count - 2;
        for (int i = 0; i + 1 < crossings.Count; i += 2)
        {
            if (crossings[i + 1] >= highU - 0.05) chosen = i;
        }

        double reported = crossings[chosen + 1] - crossings[chosen];
        bool high = crossings[chosen + 1] >= highU - 0.05;
        bool low = crossings[chosen] <= lowU + 0.05;
        return new RunTail(reported, high, low);
    }

    private static double Volume(Shape shape) =>
        shape.InspectProperties(InspectionPropertyKind.Volume).Mass;

    [Fact]
    public void Exported_HE100A_IBeam_stock_frames_with_zero_ray_scans_consistent_orientation_and_zero_interference()
    {
        string dir = Path.Combine(Path.GetTempPath(), "argent-p2-ibeam", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string p1 = IBeamStep("P1-Hea HE100A(1)[1].step");
            string p2 = IBeamStep("P2-Hea HE100A(1)[2].step");
            string p3 = IBeamStep("P3-Hea HE100A(1)[5].step");
            string p4 = IBeamStep("P4-Hea HE100A(1)[7].step");
            string stockPath = Path.Combine(dir, "ibeam-stock.step");

            PartExporter.ResetSectionTally();
            ExportStockOutcome stock = PartExporter.WriteStock(
                1, "ibeam-test", stockPath,
                new[]
                {
                    new ExportPartInput("P3#1", p3, StartMm: 0.0, ExpectedLengthMm: 1693.235294),
                    new ExportPartInput("P2#1", p2, StartMm: 1696.235294, ExpectedLengthMm: 1600.0),
                    new ExportPartInput("P1#1", p1, StartMm: 3196.235294, ExpectedLengthMm: 900.0, AllowedOverlapBeforeMm: 100.0),
                    new ExportPartInput("P4#1", p4, StartMm: 4099.235294, ExpectedLengthMm: 1357.735027),
                },
                StockLengthMm);

            Assert.Equal(ExportStockOutcome.Written, stock.Status);
            Assert.Null(stock.FailureReason);
            Assert.Equal(4, stock.SolidCount);
            Assert.Equal(0, PartExporter.SectionTally.RayScan);
            Assert.Equal(4, PartExporter.SectionTally.OpenProfile);

            // Re-open the exported STEP and verify every solid sits with flanges horizontal
            // (Z in [-48, +48], Y in [-50, +50]) and ZERO pairwise 3D boolean interference.
            using Shape compound = ShapeExchange.ReadStep(stockPath);
            Shape[] solids = compound.GetSubShapes(ShapeKind.Solid);
            Assert.Equal(4, solids.Length);

            for (int i = 0; i < solids.Length; i++)
            {
                StockSection section = ReadStockSection(stockPath, solidIndex: i);
                Assert.Equal(100.000, section.ExtentYMm, 0.05);
                Assert.Equal(96.000, section.ExtentZMm, 0.05);
                Assert.True(section.OccupancyAtPlusZMm >= FullFraction,
                    $"solid[{i}] top flange (+Z) must be full, got {section.OccupancyAtPlusZMm:F4}");
                Assert.True(section.OccupancyAtMinusZMm >= FullFraction,
                    $"solid[{i}] bottom flange (-Z) must be full, got {section.OccupancyAtMinusZMm:F4}");
            }

            // Pairwise boolean intersection volume across all placed solids must be 0 mm^3
            // (including the 45-degree miter common cut between P2#1 and P1#1!).
            for (int i = 0; i < solids.Length; i++)
            {
                for (int j = i + 1; j < solids.Length; j++)
                {
                    using Shape common = solids[i].Common(solids[j]);
                    double overlapVol = common.GetSubShapes(ShapeKind.Solid).Sum(Volume);
                    Assert.True(overlapVol <= 1e-3,
                        $"exported I-beam solids[{i}] and [{j}] interfere with volume {overlapVol:F6} mm^3");
                }
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
