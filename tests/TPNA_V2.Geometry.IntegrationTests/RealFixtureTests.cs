using TPNA_V2.Domain;
using TPNA_V2.Geometry.Mapping;

namespace TPNA_V2.Geometry.IntegrationTests;

/// <summary>
/// Real-file recognition against the approved fixture set (integration requirement 5):
/// successful mappings for every square/rectangular STEP and IGES fixture including the
/// P6 complex-cut case, with end expectations derived from the committed cutting lists.
/// </summary>
public class RealFixtureTests
{
    private const double AngleToleranceDeg = 0.01;   // measured-vs-cutting-list agreement (Phase-0.1 B9: ≤0.001°)
    private const double AreaToleranceMm2 = 0.2;     // P6 regions: report values are 265.85 / 179.53
    private const double DimToleranceMm = 0.01;      // measured-vs-nominal agreement, NOT the 0.05 screening rule

    [Fact]
    public void All_26_approved_fixtures_load_and_measure_without_review()
    {
        var failures = RealFixtures.All.Value
            .Where(o => o.Observation.Status != RecognitionStatus.Observed || o.Definition is null)
            .Select(o => $"{Path.GetFileName(o.Observation.SourcePath)}: {o.Observation.Status} {o.Observation.FailureReason}")
            .ToList();

        Assert.True(failures.Count == 0, "fixture recognition failures:\n" + string.Join("\n", failures));
        Assert.Equal(26, RealFixtures.All.Value.Count);
    }

    [Theory]
    [MemberData(nameof(RealFixtures.PartKeys), MemberType = typeof(RealFixtures))]
    public void Measured_section_matches_the_cutting_list_profile(string group, string part)
    {
        foreach (var row in TestPaths.RowsFor(group, part))
        {
            var outcome = RealFixtures.For(group, part, row.Format);
            var def = outcome.Definition!;
            var measured = (TubeProfileDimensions)def.Profile.Measured.Dimensions;

            // Profile label from the cutting list, compared orientation-agnostically
            // (as-measured axes carry no orientation claim; B8d: label order is naming only).
            var (w, h, wall) = ParseProfile(row.FileName.Contains("40x40x4") ? "40x40x4" : "40x60x3.2");
            double d1 = (double)measured.WidthMm, d2 = (double)measured.HeightMm, w1 = (double)measured.WallThicknessMm;
            double maxSide = Math.Max(d1, d2), minSide = Math.Min(d1, d2);
            Assert.True(Math.Abs(maxSide - Math.Max(w, h)) <= DimToleranceMm,
                $"{row.FileName}: measured sides {d1:F4}/{d2:F4} vs nominal {w}/{h}");
            Assert.True(Math.Abs(minSide - Math.Min(w, h)) <= DimToleranceMm,
                $"{row.FileName}: measured sides {d1:F4}/{d2:F4} vs nominal {w}/{h}");
            Assert.True(Math.Abs(w1 - wall) <= DimToleranceMm,
                $"{row.FileName}: measured wall {w1:F4} vs nominal {wall}");

            Assert.Equal(SectionShape.RectangularTube, def.Profile.Measured.Shape);
            Assert.Equal(ProfileValidationStatus.Verified, def.Profile.Status);
        }
    }

    [Theory]
    [MemberData(nameof(RealFixtures.PartKeys), MemberType = typeof(RealFixtures))]
    public void End_kinds_and_angles_match_the_cutting_list(string group, string part)
    {
        foreach (var row in TestPaths.RowsFor(group, part))
        {
            var outcome = RealFixtures.For(group, part, row.Format);
            var def = outcome.Definition!;

            // Left/right ordering along a canonically-signed axis is not established, so
            // ends are compared as a multiset; the cut STRUCTURE is what must survive.
            var expected = new[] { TestPaths.EndSpec.FromSawAngles(row.LeftCut), TestPaths.EndSpec.FromSawAngles(row.RightCut) };
            var actual = new[] { def.LeftEnd, def.RightEnd };

            bool Matches(EndCut end, TestPaths.EndSpec spec) => spec.Square
                ? end is SquareEndCut
                : spec.Normals.Length == 1
                    ? end is SimpleEndCut s && Math.Abs(s.NormalAngleDeg - spec.Normals[0]) <= AngleToleranceDeg
                    : end is ComplexEndCut c && c.Regions.Length == spec.Normals.Length
                        && spec.Normals.All(n => c.Regions.Any(r => Math.Abs(r.NormalAngleDeg - n) <= AngleToleranceDeg));

            bool direct = Matches(actual[0], expected[0]) && Matches(actual[1], expected[1]);
            bool swapped = Matches(actual[0], expected[1]) && Matches(actual[1], expected[0]);
            Assert.True(direct || swapped,
                $"{row.FileName}: ends [{Describe(actual[0])}, {Describe(actual[1])}] " +
                $"do not match cutting list [{Describe(expected[0])}, {Describe(expected[1])}]");
        }
    }

    [Theory]
    [MemberData(nameof(RealFixtures.PartKeys), MemberType = typeof(RealFixtures))]
    public void Step_and_iges_twins_agree_on_every_measurement(string group, string part)
    {
        var step = RealFixtures.For(group, part, "STEP");
        var iges = RealFixtures.For(group, part, "IGES");

        var s = step.Definition!.Profile.Measured;
        var i = iges.Definition!.Profile.Measured;
        var sd = (TubeProfileDimensions)s.Dimensions;
        var idim = (TubeProfileDimensions)i.Dimensions;
        Assert.Equal(sd.WidthMm, idim.WidthMm);          // decimal equality after conversion
        Assert.Equal(sd.HeightMm, idim.HeightMm);
        Assert.Equal(sd.WallThicknessMm, idim.WallThicknessMm);
        // Axial-length agreement between format twins — a length check, NOT the contour
        // threshold (that is ContourEquivalence.CoincidenceToleranceMm = 0.1 mm) and NOT
        // the 0.05 mm dimension screen.
        Assert.True(Math.Abs(step.Observation.LengthMm!.Value - iges.Observation.LengthMm!.Value) <= 0.001,
            $"{group}/{part}: twin length disagreement");
    }

    [Fact]
    public void P6_complex_end_keeps_two_regions_and_never_becomes_one_angle()
    {
        foreach (var format in new[] { "STEP", "IGES" })
        {
            var outcome = RealFixtures.For("RECT", "P6", format);
            var def = outcome.Definition!;

            // The end carrying the compound annotation "54.14 + 35.86" is COMPLEX_CUT.
            // Region angles are the Phase-0.1 report values (normal-vs-axis).
            var ends = new[] { def.LeftEnd, def.RightEnd };
            var complex = Assert.Single(ends.OfType<ComplexEndCut>());
            Assert.False(complex.TryGetMiterAngleDeg(out _));

            Assert.Equal(2, complex.Regions.Length);
            foreach (double normal in new[] { 54.138, 35.862 })
            {
                Assert.Contains(complex.Regions, r => Math.Abs(r.NormalAngleDeg - normal) <= AngleToleranceDeg);
            }

            // Region AREAS are true face areas (mm²). The Phase-0.1 report's 265.85/179.53
            // were measured through BRepGProp.SurfaceProperties(shape, out props), which is
            // misbound in Occt.NET 7.9.0: it returns the boundary EDGE LENGTH (a perimeter —
            // their sum, 445.4, is smaller than the 599 mm² section, so they cannot be
            // areas). With the Eps overload both formats measure 317.84 / 537.84 mm².
            Assert.Contains(complex.Regions, r => Math.Abs(r.NormalAngleDeg - 54.138) <= AngleToleranceDeg
                && Math.Abs(r.AreaMm2 - 537.84) <= AreaToleranceMm2);
            Assert.Contains(complex.Regions, r => Math.Abs(r.NormalAngleDeg - 35.862) <= AngleToleranceDeg
                && Math.Abs(r.AreaMm2 - 317.84) <= AreaToleranceMm2);

            // The other end stays a simple 35.86° cut (CSV saw 54.14).
            Assert.Contains(ends, e => e is SimpleEndCut s && Math.Abs(s.NormalAngleDeg - 35.86) <= AngleToleranceDeg);
        }
    }

    [Fact]
    public void Length_evidence_is_recorded_but_stays_out_of_the_domain()
    {
        foreach (var outcome in RealFixtures.All.Value)
        {
            Assert.NotNull(outcome.Observation.LengthMm);
            // Part length is deliberately NOT a domain concept yet (placement contract TBD);
            // the manifest's cutting-list length is checked as evidence only.
            var row = TestPaths.ManifestRows.Single(r => r.Path == outcome.Observation.SourcePath);
            Assert.True(Math.Abs(outcome.Observation.LengthMm!.Value - row.LengthMm) <= 0.5,
                $"{row.FileName}: measured axial length {outcome.Observation.LengthMm:F3} vs cutting list {row.LengthMm}");
        }
    }

    private static (double W, double H, double Wall) ParseProfile(string label)
    {
        var parts = label.Split('x').Select(p => double.Parse(p, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        return (parts[0], parts[1], parts[2]);
    }

    private static string Describe(EndCut end) => end switch
    {
        SquareEndCut => "SQUARE",
        SimpleEndCut s => $"MITER({s.NormalAngleDeg:F3})",
        ComplexEndCut c => $"COMPLEX({string.Join("+", c.Regions.Select(r => r.NormalAngleDeg.ToString("F3")))})",
        ReviewRequiredEndCut r => $"REVIEW({r.Reason})",
        _ => end.GetType().Name,
    };

    private static string Describe(TestPaths.EndSpec spec) =>
        spec.Square ? "SQUARE" : $"MITER({string.Join("+", spec.Normals.Select(n => n.ToString("F3")))})";
}
