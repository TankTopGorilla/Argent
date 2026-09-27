namespace TPNA_V2.Domain;

/// <summary>
/// The canonical stock section frame (millimeters): horizontal and vertical extents
/// of the cross-section as the stock is established. Separate from as-measured
/// dimensions, which carry no orientation.
/// </summary>
public sealed record StockSectionFrame
{
    public decimal HorizontalMm { get; }
    public decimal VerticalMm { get; }

    public StockSectionFrame(decimal horizontalMm, decimal verticalMm)
    {
        if (horizontalMm <= 0 || verticalMm <= 0)
            throw new ArgumentException("Stock section extents must be positive.");
        HorizontalMm = horizontalMm;
        VerticalMm = verticalMm;
    }
}

/// <summary>
/// Domain-contract level stock orientation rules (PRD §4). No 3D rotation is
/// implemented here — this only states which frame the program establishes.
///
/// PRD §4: "For rectangular stock, the wide face points up/down: on a 40×60 profile,
/// the 60 mm faces are upper and lower." So for a rectangular profile the canonical
/// stock frame puts the WIDE side horizontal (the wide faces become upper and lower),
/// independent of how the source measurement labeled its axes.
///
/// The PRD states this rule for rectangular stock only; other families are left
/// undefined here on purpose (do not invent orientation rules).
/// </summary>
public static class StockOrientationContract
{
    public static bool TryGetCanonicalFrame(
        SectionShape shape,
        ProfileDimensions dimensions,
        out StockSectionFrame frame)
    {
        ArgumentNullException.ThrowIfNull(dimensions);

        if (shape == SectionShape.RectangularTube && dimensions is TubeProfileDimensions tube)
        {
            frame = new StockSectionFrame(
                horizontalMm: Math.Max(tube.WidthMm, tube.HeightMm),
                verticalMm: Math.Min(tube.WidthMm, tube.HeightMm));
            return true;
        }

        frame = null!;
        return false;
    }
}
