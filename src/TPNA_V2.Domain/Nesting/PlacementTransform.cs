namespace TPNA_V2.Domain;

/// <summary>
/// Stock-frame placement transforms for the prototype.
///
/// <para><b>What this is NOT.</b> The part's CAD-local origin is not renormalised by
/// recognition, so this translation is the axial station only and the rotation is the
/// identity: the part is cut from the stock's own section, and no reorientation is
/// claimed. It is a NOMINAL transform for the plan/report; a CAD export must first
/// establish the part-local-to-stock frame contract (deferred, see plan risks).</para>
/// </summary>
public static class PlacementTransform
{
    /// <summary>Nominal stock-frame transform for a part starting at <paramref name="startXMm"/>.</summary>
    public static RigidTransform3D StockFrame(double startXMm) =>
        new(1, 0, 0,
            0, 1, 0,
            0, 0, 1,
            startXMm, 0, 0);

    /// <summary>
    /// Nominal stock-frame transform for a part of <paramref name="lengthMm"/> starting at
    /// <paramref name="startXMm"/>, optionally flipped 180° about +Z when
    /// <paramref name="isReversed"/> is true (proper rotation <c>diag(-1, -1, 1)</c>,
    /// <c>det = +1</c>, with <c>Tx = startXMm + lengthMm</c>).
    /// </summary>
    public static RigidTransform3D StockFrame(double startXMm, double lengthMm, bool isReversed) =>
        isReversed
            ? new(-1, 0, 0,
                  0, -1, 0,
                  0, 0, 1,
                  startXMm + lengthMm, 0, 0)
            : StockFrame(startXMm);
}
