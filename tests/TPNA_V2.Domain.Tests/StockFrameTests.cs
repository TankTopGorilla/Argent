using TPNA_V2.Domain;

namespace TPNA_V2.Domain.Tests;

public class StockFrameTests
{
    [Fact]
    public void The_part_axis_becomes_x_and_the_thin_direction_becomes_z()
    {
        // axis = world X, section basis u = world Y, v = world Z, thin angle 0 => thin = Y
        RigidTransform3D t = StockFrameBuilder.Build(
            axis: (1, 0, 0), sectionU: (0, 1, 0), sectionV: (0, 0, 1),
            thinDirectionAngleDeg: 0, stationMinMm: 0, startMm: 50);

        Assert.Equal((50.0, 0.0, 0.0), t.ApplyTo(0, 0, 0));
        Assert.Equal((150.0, 0.0, 0.0), t.ApplyTo(100, 0, 0));   // along the axis => along stock X
    }

    [Fact]
    public void The_thin_direction_is_vertical_in_the_stock_frame()
    {
        RigidTransform3D t = StockFrameBuilder.Build(
            (1, 0, 0), (0, 1, 0), (0, 0, 1), thinDirectionAngleDeg: 0, stationMinMm: 0, startMm: 0);

        // world +Y is the thin direction, so it must map to stock +Z
        Assert.Equal((0.0, 0.0, 1.0), t.ApplyTo(0, 1, 0));
    }

    [Fact]
    public void The_wide_direction_lands_horizontal()
    {
        RigidTransform3D t = StockFrameBuilder.Build(
            (1, 0, 0), (0, 1, 0), (0, 0, 1), thinDirectionAngleDeg: 0, stationMinMm: 0, startMm: 0);

        // world +Z is perpendicular to the thin direction => horizontal (stock Y, sign irrelevant)
        var (x, y, z) = t.ApplyTo(0, 0, 1);
        Assert.Equal(0, x, 9);
        Assert.Equal(0, z, 9);
        Assert.Equal(1, Math.Abs(y), 9);
    }

    [Fact]
    public void The_basis_is_right_handed_and_orthonormal()
    {
        RigidTransform3D t = StockFrameBuilder.Build(
            (1, 0, 0), (0, 1, 0), (0, 0, 1), thinDirectionAngleDeg: 0, stationMinMm: 0, startMm: 0);

        var ex = t.ApplyTo(1, 0, 0);
        var ey = t.ApplyTo(0, 1, 0);
        var ez = t.ApplyTo(0, 0, 1);
        Assert.Equal(1, Length(ex), 9);
        Assert.Equal(1, Length(ey), 9);
        Assert.Equal(1, Length(ez), 9);
        Assert.Equal(0, Dot(ex, ey), 9);
        Assert.Equal(1, Dot(Cross(ex, ey), ez), 9);   // X × Y = Z
    }

    [Fact]
    public void The_rotation_applies_before_the_translation()
    {
        // Thin direction rotated 90° inside the section basis (thin = v = world +Z);
        // station min 10 -> start 110, so world X=50 is 40 past the minimum and lands
        // at stock X = 110 + 40 = 150.
        RigidTransform3D t = StockFrameBuilder.Build(
            axis: (1, 0, 0), sectionU: (0, 1, 0), sectionV: (0, 0, 1),
            thinDirectionAngleDeg: 90, stationMinMm: 10, startMm: 110);

        // ApplyTo transforms a point, so the rotated direction is the difference of two
        // images: thin direction at 90° is v = +Z, so world +Z becomes stock +Z.
        var origin = t.ApplyTo(0, 0, 0);
        var probe = t.ApplyTo(0, 0, 1);
        Assert.Equal(0, probe.X - origin.X, 9);
        Assert.Equal(0, probe.Y - origin.Y, 9);
        Assert.Equal(1, probe.Z - origin.Z, 9);
        Assert.Equal((100.0, 0.0, 0.0), origin);
        Assert.Equal((150.0, 0.0, 0.0), t.ApplyTo(50, 0, 0));
    }

    [Fact]
    public void A_non_unit_axis_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => StockFrameBuilder.Build(
            (2, 0, 0), (0, 1, 0), (0, 0, 1), 0, 0, 0));
    }

    private static double Length((double X, double Y, double Z) v) =>
        Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);

    private static double Dot((double X, double Y, double Z) a, (double X, double Y, double Z) b) =>
        a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    private static (double X, double Y, double Z) Cross(
        (double X, double Y, double Z) a, (double X, double Y, double Z) b) =>
        (a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
}
