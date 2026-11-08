using TPNA_V2.Geometry.Recognition;

namespace TPNA_V2.Geometry.IntegrationTests;

public class SectionBasisTests
{
    [Theory]
    [InlineData(1, 0, 0)]
    [InlineData(0, 1, 0)]
    [InlineData(0, 0, 1)]
    [InlineData(0.5773502691896258, 0.5773502691896258, 0.5773502691896258)]
    public void The_basis_is_orthonormal_and_perpendicular_to_the_axis(double ax, double ay, double az)
    {
        var (u, v) = SolidMeasurement.SectionBasis((ax, ay, az));

        Assert.Equal(1, Len(u), 9);
        Assert.Equal(1, Len(v), 9);
        Assert.Equal(0, Dot(u, (ax, ay, az)), 9);
        Assert.Equal(0, Dot(v, (ax, ay, az)), 9);
        Assert.Equal(0, Dot(u, v), 9);
    }

    private static double Len((double X, double Y, double Z) v) =>
        Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);

    private static double Dot((double X, double Y, double Z) a, (double X, double Y, double Z) b) =>
        a.X * b.X + a.Y * b.Y + a.Z * b.Z;
}
