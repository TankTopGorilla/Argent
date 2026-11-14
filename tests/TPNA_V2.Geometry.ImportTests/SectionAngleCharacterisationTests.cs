using TPNA_V2.Geometry.Mapping;
using TPNA_V2.Geometry.Recognition;

namespace TPNA_V2.Geometry.ImportTests;

/// <summary>
/// CHARACTERISATION of the ray path's profile-angle convention: these pass BEFORE the angle
/// rule is extracted into <c>SectionProfileAngle</c> and must keep passing afterwards, so they
/// are the proof that sharing the rule did not move the scan path's numbers.
///
/// <para>NO CAD in this file: a <see cref="SectionScan"/> is handed a synthetic 360-sample
/// support-width profile, so the classifier's arithmetic is pinned without the native kernel.
/// A support WIDTH is <c>r(theta) + r(theta + 180)</c> (the convention
/// <see cref="SolidMeasurement.ClassifySection"/> consumes), which is why the synthetic
/// single-width array is built with an 180-degree period.</para>
/// </summary>
public class SectionAngleCharacterisationTests
{
    private const int Rays = 360;

    /// <summary>
    /// A scan whose summed width profile is <c>40 + 10 * (1 - cos((i - 150) * 2pi / 180))</c>:
    /// minimum 40 mm at sample 150, maximum 60 mm at 240. Sample 150 is past the 90 the rule
    /// flips, so the expected angle is -30 (150 - 180).
    /// </summary>
    private static SectionScan TiltedRectScan()
    {
        var outer = new double[Rays];
        var inner = new double[Rays];
        for (int i = 0; i < Rays; i++)
        {
            double shape = 1 - Math.Cos((i - 150) * 2 * Math.PI / 180);
            outer[i] = 20 + 5 * shape;   // summed: 40 + 10 * shape
            inner[i] = 18 + 5 * shape;   // summed: 36 + 10 * shape => 2 mm wall
        }

        return new SectionScan(outer, inner, StationMm: 100.0);
    }

    [Fact]
    public void ClassifySection_derives_the_angle_from_the_first_minimum_width_sample()
    {
        SectionObservation section = SolidMeasurement.ClassifySection(TiltedRectScan());

        // The minimum width sits at sample 150 => 150 degrees => past 90 => 150 - 180.
        Assert.Equal("RECT", section.Family);
        Assert.Equal(40.0, section.D1Mm, 9);
        // d2 is the SMALLEST width among the samples within ~2.9 degrees of perpendicular to
        // sample 150, so on this smooth synthetic profile it is 59.9756 rather than exactly 60.
        // (A real rectangular section is flat across its wide side, which is why the fixture
        // comparison reads 60.000000 on both paths.) Pinned loosely: the extraction below only
        // touches the profile-angle lines, never this search.
        Assert.Equal(60.0, section.D2Mm, 1);
        Assert.Equal(2.0, section.Wall1Mm, 9);
        Assert.Equal(-30.0, section.ProfileAngleDeg, 12);
        // The classifier's own evidence arrays are the SUMMED widths, in case anything downstream
        // ever needs to compare them sample-for-sample with a parametric profile.
        Assert.Equal(Rays, section.OuterWidths.Length);
        Assert.Equal(40.0, section.OuterWidths[150], 9);
        Assert.Equal(60.0, section.OuterWidths[240], 9);
    }

    [Fact]
    public void ClassifySection_of_a_round_scan_reports_angle_zero()
    {
        var outer = new double[Rays];
        var inner = new double[Rays];
        Array.Fill(outer, 16.0);
        Array.Fill(inner, 14.0);

        SectionObservation section = SolidMeasurement.ClassifySection(new SectionScan(outer, inner, 0));

        Assert.Equal("ROUND", section.Family);
        Assert.Equal(0.0, section.ProfileAngleDeg);
        Assert.Equal(32.0, section.D1Mm, 9);
        Assert.Equal(2.0, section.Wall1Mm, 9);
    }
}
