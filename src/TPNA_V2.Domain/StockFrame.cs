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
        double startMm)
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

        // Rows of the rotation: X = part axis, Z = thin measured direction, Y = Z × X.
        // Y = Z × X makes the triple (X, Y, Z) right-handed.
        (double X, double Y, double Z) x = axis;
        (double X, double Y, double Z) z = thin;
        (double X, double Y, double Z) y = Cross(z, x);

        // x_stock = X·p + Tx, so X·p = stationMin at the part's minimum and that
        // minimum lands exactly on startMm. Y/Z centering depends on the transformed
        // solid's bounds and is deliberately left to the caller.
        double tx = startMm - stationMinMm;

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
