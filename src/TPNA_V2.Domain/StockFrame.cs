namespace TPNA_V2.Domain;

/// <summary>
/// Builds the rigid transform that maps a measured part into the canonical stock frame:
/// the part axis becomes +X, the measured THIN section direction becomes +Z, and the
/// station minimum lands at the requested stock station. The basis is right-handed by
/// construction (X × Y = Z).
///
/// <para><b>Orientation rule (PRD §4).</b> The wide face points up/down, i.e. the THIN
/// dimension is vertical: the thin measured direction maps to +Z and the wide direction to
/// ±Y. Y/Z centering is the caller's job (it depends on the transformed solid's bounds).</para>
///
/// <para><b>What this does NOT decide.</b> Which physical end of the part is "left". The
/// measured axis carries a canonical sign chosen by recognition, so a part whose two ends
/// differ may be exported axially mirrored; callers must flag that, never assume it.</para>
/// </summary>
public static class StockFrameBuilder
{
    /// <summary>How far a direction may be from unit length before it is rejected.</summary>
    private const double UnitLengthTolerance = 1e-9;

    /// <summary>How far a section-basis dot product may be from zero before it is rejected.</summary>
    private const double PerpendicularityTolerance = 1e-9;

    /// <summary>Below this length the computed thin direction carries no usable direction.</summary>
    private const double DegenerateLength = 1e-12;

    /// <param name="axis">Unit part axis in world coordinates.</param>
    /// <param name="sectionU">First basis vector of the section plane (unit, ⟂ axis).</param>
    /// <param name="sectionV">Second basis vector (unit, ⟂ axis, ⟂ u).</param>
    /// <param name="thinDirectionAngleDeg">
    /// Measured angle of the THIN section direction inside (u, v): direction = cos·u + sin·v.
    /// </param>
    /// <param name="stationMinMm">Measured station of the part's minimum along the axis.</param>
    /// <param name="startMm">Target stock station for that minimum (absolute, includes the start clearance).</param>
    public static RigidTransform3D Build(
        (double X, double Y, double Z) axis,
        (double X, double Y, double Z) sectionU,
        (double X, double Y, double Z) sectionV,
        double thinDirectionAngleDeg,
        double stationMinMm,
        double startMm) =>
        Build(axis, sectionU, sectionV, thinDirectionAngleDeg, stationMinMm, startMm, reversed: false, stationMaxMm: 0);

    /// <summary>
    /// Builds the stock-frame rigid transform with optional 180° axial reversal about stock +Z
    /// (<paramref name="reversed"/>). When reversed, the part axis maps to <c>-X</c>, thin stays
    /// <c>+Z</c>, <c>Y = Z × X</c> keeps the frame right-handed (<c>det = +1</c>), and
    /// <c>Tx = startMm + stationMaxMm</c> maps the solid's physical X span onto
    /// <c>[startMm, startMm + (stationMaxMm - stationMinMm)]</c> with Left and Right ends swapped.
    /// </summary>
    public static RigidTransform3D Build(
        (double X, double Y, double Z) axis,
        (double X, double Y, double Z) sectionU,
        (double X, double Y, double Z) sectionV,
        double thinDirectionAngleDeg,
        double stationMinMm,
        double startMm,
        bool reversed = false,
        double stationMaxMm = 0) =>
        Build(axis, sectionU, sectionV, thinDirectionAngleDeg, stationMinMm, startMm,
            reversed, stationMaxMm, rollDegrees: 0);

    /// <summary>
    /// Builds the stock-frame rigid transform applying a right-handed axial roll of
    /// <paramref name="rollDegrees"/> about stock <c>+X</c> followed by optional 180° axial
    /// reversal about stock <c>+Z</c> (<paramref name="reversed"/>). Always proper (<c>det = +1</c>).
    /// </summary>
    public static RigidTransform3D Build(
        (double X, double Y, double Z) axis,
        (double X, double Y, double Z) sectionU,
        (double X, double Y, double Z) sectionV,
        double thinDirectionAngleDeg,
        double stationMinMm,
        double startMm,
        bool reversed,
        double stationMaxMm,
        double rollDegrees)
    {
        RequireUnit(axis, nameof(axis));
        RequireUnit(sectionU, nameof(sectionU));
        RequireUnit(sectionV, nameof(sectionV));
        RequirePerpendicular(axis, sectionU, nameof(sectionU));
        RequirePerpendicular(axis, sectionV, nameof(sectionV));
        RequirePerpendicular(sectionU, sectionV, nameof(sectionV));
        RequireFinite(thinDirectionAngleDeg, nameof(thinDirectionAngleDeg));
        RequireFinite(stationMinMm, nameof(stationMinMm));
        RequireFinite(startMm, nameof(startMm));
        RequireFinite(stationMaxMm, nameof(stationMaxMm));
        RequireFinite(rollDegrees, nameof(rollDegrees));

        double radians = thinDirectionAngleDeg * Math.PI / 180.0;
        double cos = Math.Cos(radians);
        double sin = Math.Sin(radians);
        (double X, double Y, double Z) thin =
        (
            cos * sectionU.X + sin * sectionV.X,
            cos * sectionU.Y + sin * sectionV.Y,
            cos * sectionU.Z + sin * sectionV.Z
        );

        double thinLength = Math.Sqrt(thin.X * thin.X + thin.Y * thin.Y + thin.Z * thin.Z);
        if (!double.IsFinite(thinLength) || thinLength < DegenerateLength)
            throw new ArgumentException(
                "Thin section direction is degenerate for the given angle and section basis.",
                nameof(thinDirectionAngleDeg));
        thin = (thin.X / thinLength, thin.Y / thinLength, thin.Z / thinLength);

        // Unreversed / unrolled canonical basis: X0 = axis, Z0 = thin, Y0 = Z0 × X0 (det = +1).
        (double X, double Y, double Z) x0 = axis;
        (double X, double Y, double Z) z0 = thin;
        (double X, double Y, double Z) y0 = Cross(z0, x0);

        // Apply right-handed axial roll about +X (rotating +Y toward +Z).
        double rollNorm = ((rollDegrees % 360.0) + 360.0) % 360.0;
        (double X, double Y, double Z) yRolled;
        (double X, double Y, double Z) zRolled;
        if (Math.Abs(rollNorm) > 1e-12 && Math.Abs(rollNorm - 360.0) > 1e-12)
        {
            double rollRad = rollNorm * Math.PI / 180.0;
            double cr = Math.Cos(rollRad);
            double sr = Math.Sin(rollRad);
            yRolled = (
                cr * y0.X - sr * z0.X,
                cr * y0.Y - sr * z0.Y,
                cr * y0.Z - sr * z0.Z);
            zRolled = (
                sr * y0.X + cr * z0.X,
                sr * y0.Y + cr * z0.Y,
                sr * y0.Z + cr * z0.Z);
        }
        else
        {
            yRolled = y0;
            zRolled = z0;
        }

        // Apply optional 180° Z-flip after roll: X -> -X, Y -> -Y, Z preserved (det = +1).
        (double X, double Y, double Z) x = reversed ? (-x0.X, -x0.Y, -x0.Z) : x0;
        (double X, double Y, double Z) y = reversed ? (-yRolled.X, -yRolled.Y, -yRolled.Z) : yRolled;
        (double X, double Y, double Z) z = zRolled;

        // Unreversed: x_stock = axis·p + (startMm - stationMinMm) -> stationMinMm maps to startMm.
        // Reversed:   x_stock = -axis·p + (startMm + stationMaxMm) -> stationMaxMm maps to startMm
        //             and stationMinMm maps to startMm + (stationMaxMm - stationMinMm).
        double tx = reversed ? startMm + stationMaxMm : startMm - stationMinMm;

        return new RigidTransform3D(
            x.X, x.Y, x.Z,
            y.X, y.Y, y.Z,
            z.X, z.Y, z.Z,
            tx, 0, 0);
    }

    private static (double X, double Y, double Z) Cross(
        (double X, double Y, double Z) a,
        (double X, double Y, double Z) b) =>
        (a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    private static void RequireUnit((double X, double Y, double Z) v, string paramName)
    {
        if (!double.IsFinite(v.X) || !double.IsFinite(v.Y) || !double.IsFinite(v.Z))
            throw new ArgumentException("Direction components must be finite.", paramName);

        double length = Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);
        if (Math.Abs(length - 1) > UnitLengthTolerance)
            throw new ArgumentException("Direction must be a unit vector.", paramName);
    }

    private static void RequirePerpendicular(
        (double X, double Y, double Z) a,
        (double X, double Y, double Z) b,
        string paramName)
    {
        double dot = a.X * b.X + a.Y * b.Y + a.Z * b.Z;
        if (Math.Abs(dot) > PerpendicularityTolerance)
            throw new ArgumentException("Section basis vectors must be perpendicular.", paramName);
    }

    private static void RequireFinite(double value, string paramName)
    {
        if (!double.IsFinite(value))
            throw new ArgumentException("Value must be finite.", paramName);
    }
}
