using Argent.Geometry.Export;
using Argent.Geometry.Mapping;
using Argent.Geometry.Recognition;

namespace Argent.Geometry.ImportTests;

/// <summary>
/// Gap 4 — the DECISION that turns a parametric section into the exporter's section, with no CAD
/// involved (<c>PartExporter.SectionFromParametric</c> is pure). These pin the safety contract:
///
/// <list type="bullet">
/// <item>square and rectangular tubes are now accepted (angle derived from the support profile);</item>
/// <item>a round pipe stays exactly as it was (angle 0, rotation-invariant);</item>
/// <item>a section that WAS read but cannot orient the part fails the placement
/// BY NAME — it never degrades into the 360-ray sweep that used to cost minutes.</item>
/// </list>
/// </summary>
[Collection(RealFixtureCollection.Name)] // PartExporter's section tally is process-wide
public class ParametricExportSectionTests
{
    private const int Samples = 360;

    /// <summary>Support WIDTH profile of a tube whose thin direction is at <paramref name="minimumIndex"/>.</summary>
    private static double[] Profile(int minimumIndex, double thinMm = 40, double wideMm = 60)
    {
        var widths = new double[Samples];
        for (int i = 0; i < Samples; i++)
        {
            double shape = 1 - Math.Cos((i - minimumIndex) * 2 * Math.PI / 180);
            widths[i] = thinMm + (wideMm - thinMm) * shape;
        }

        return widths;
    }

    private static ParametricSection Section(
        string family, double d1, double d2, double wall1, double wall2,
        (double X, double Y, double Z) axis, double[]? outer)
    {
        return new ParametricSection(family, d1, d2, wall1, wall2, axis, BodyFaceCount: 8,
            AxisExtentMm: 1000)
        {
            OuterWidthsMm = outer ?? Array.Empty<double>(),
            InnerWidthsMm = outer is null ? Array.Empty<double>() : new double[outer.Length],
        };
    }

    private static readonly (double X, double Y, double Z) AxisY = (0, 1, 0);

    // ------------------------------------------------------------------ accepted families

    [Fact]
    public void A_valid_square_section_is_accepted_with_the_rule_derived_angle()
    {
        // A square section's own width profile varies (40 mm across the flats, ~49.94 mm across
        // the corners on the real fixture); this one puts its minimum at sample 150 so the
        // derived angle is checkable. D1/D2 stay 40/40: the section is a square.
        double[] profile = Profile(minimumIndex: 150, thinMm: 40, wideMm: 50);
        ParametricExportSectionResult result = PartExporter.SectionFromParametric(
            Section("Square", 40, 40, 4, 4, AxisY, profile), AxisY, stationMm: 130.0);

        Assert.Null(result.Failure);
        Assert.NotNull(result.Section);
        SectionObservation section = result.Section!;
        Assert.Equal("SQUARE", section.Family);
        Assert.Equal(40.0, section.D1Mm);
        Assert.Equal(40.0, section.D2Mm);
        Assert.Equal(4.0, section.Wall1Mm);
        // The thin direction of this profile is sample 150 => 150 - 180 = -30 degrees.
        Assert.Equal(-30.0, section.ProfileAngleDeg, 12);
        Assert.Equal(130.0, section.StationMm);
        Assert.Equal(Samples, section.OuterWidths.Length);
        Assert.Equal(Samples, section.InnerWidths.Length);
    }

    [Fact]
    public void A_rect_section_keeps_the_thin_axis_first_and_its_angle()
    {
        ParametricExportSectionResult result = PartExporter.SectionFromParametric(
            Section("RectangularTube", 40, 60, 3.2, 3.2, AxisY, Profile(90, 40, 60)), AxisY, 0);

        SectionObservation section = Assert.IsType<SectionObservation>(result.Section);
        Assert.Equal("RECT", section.Family);
        Assert.Equal(40.0, section.D1Mm);   // thin axis first, like ClassifySection
        Assert.Equal(60.0, section.D2Mm);
        Assert.Equal(90.0, section.ProfileAngleDeg, 12);
    }

    [Fact]
    public void A_round_pipe_section_is_unchanged_with_angle_zero()
    {
        // Rotation-invariant: the profile is not needed and an absent one is NOT a failure.
        ParametricExportSectionResult result = PartExporter.SectionFromParametric(
            Section("RoundPipe", 32, 32, 2, 2, AxisY, outer: null), AxisY, 5.0);

        Assert.Null(result.Failure);
        SectionObservation section = Assert.IsType<SectionObservation>(result.Section);
        Assert.Equal("ROUND", section.Family);
        Assert.Equal(0.0, section.ProfileAngleDeg);
        Assert.Equal(32.0, section.D1Mm);
    }

    // ------------------------------------------------------------------ named refusals

    [Fact]
    public void A_square_section_without_a_support_profile_fails_by_name()
    {
        ParametricExportSectionResult result = PartExporter.SectionFromParametric(
            Section("Square", 40, 40, 4, 4, AxisY, outer: null), AxisY, 0);

        Assert.Null(result.Section);
        Assert.NotNull(result.Failure);
        Assert.Contains("parametric section has no usable support profile", result.Failure);
        // The whole point: a valid parametric section must NOT fall into the ray sweep.
        Assert.False(result.IsRayFallback);
    }

    [Fact]
    public void A_short_support_profile_fails_by_name()
    {
        double[] shortProfile = new double[Samples - 1];
        Array.Fill(shortProfile, 40.0);

        ParametricExportSectionResult result = PartExporter.SectionFromParametric(
            Section("Square", 40, 40, 4, 4, AxisY, shortProfile), AxisY, 0);

        Assert.Contains("parametric section has no usable support profile", result.Failure);
        Assert.Contains("359", result.Failure); // the sample count is reported, not implied
    }

    [Fact]
    public void A_support_profile_with_a_non_finite_sample_fails_by_name()
    {
        double[] profile = Profile(0);
        profile[42] = double.PositiveInfinity;

        ParametricExportSectionResult result = PartExporter.SectionFromParametric(
            Section("Square", 40, 40, 4, 4, AxisY, profile), AxisY, 0);

        Assert.Null(result.Section);
        Assert.Contains("parametric section has no usable support profile", result.Failure);
    }

    [Fact]
    public void A_profile_built_on_another_axis_fails_by_name()
    {
        // The profile is sampled in SectionBasis(p.Axis); the frame is built in SectionBasis(axis).
        // Transferring an angle between different bases would silently rotate the part.
        ParametricExportSectionResult result = PartExporter.SectionFromParametric(
            Section("Square", 40, 40, 4, 4, axis: (1, 0, 0), outer: Profile(0)),
            axis: (0, 1, 0), stationMm: 0);

        Assert.Null(result.Section);
        Assert.Contains("disagrees with the measured axis", result.Failure);
        Assert.False(result.IsRayFallback);
    }

    [Fact]
    public void A_round_pipe_with_an_inverted_axis_fails_by_name()
    {
        ParametricExportSectionResult result = PartExporter.SectionFromParametric(
            Section("RoundPipe", 32, 32, 2, 2, AxisY, outer: null),
            axis: (0, -1, 0), stationMm: 5.0);

        Assert.Null(result.Section);
        Assert.Contains("disagrees with the measured axis", result.Failure);
        Assert.False(result.IsRayFallback);
    }

    [Fact]
    public void A_family_without_an_export_convention_fails_by_name()
    {
        ParametricExportSectionResult result = PartExporter.SectionFromParametric(
            Section("SigmaProfile", 45, 45, 2, 2, AxisY, Profile(0)), AxisY, 0);

        Assert.Null(result.Section);
        Assert.Contains("no export convention", result.Failure);
        Assert.False(result.IsRayFallback);
    }
}
