namespace TPNA_V2.Recognition.Isolation.Export;

/// <summary>
/// The one colour table both screens read, as 0xAARRGGBB integers (this assembly is WPF-free on
/// purpose: the child process that writes the mesh must be able to stamp a colour key without
/// touching a UI type).
///
/// <para><b>Why only one part colour.</b> The 2D stock bar uses a single fill on purpose: an
/// alternating palette reads as a second, unexplained category, and a part in a special colour with
/// no shared cuts looks like a shared-cut signal (see <c>StockBarItem</c>). A 3D view that invented
/// its own rainbow would make the same part two colours on two screens. So the table has exactly one
/// entry today, and <see cref="ColourKeyFor"/> answers 0 for every part; the key is still carried in
/// the payload so a future multi-colour table is a data change in this file and nothing else.</para>
/// </summary>
public static class PreviewPalette
{
    /// <summary>The single part fill — the same #4F7CAC the 2D bars and the bar legend use.</summary>
    public const int PartArgb = unchecked((int)0xFF4F7CAC);

    /// <summary>The shared-cut signal — the same #C62828 the 2D bars draw.</summary>
    public const int CutArgb = unchecked((int)0xFFC62828);

    /// <summary>
    /// The part colour at 75 %, used as the 3D seam between two parts: the equivalent of the white
    /// hairline the 2D bar draws where parts meet. It is the SAME hue, not a second palette entry —
    /// a part is still one colour on both screens, it just has an edge in 3D.
    /// </summary>
    public const int SeamArgb = unchecked((int)0xFF3B5D81);

    /// <summary>The waste/remnant fill of the 2D capacity track.</summary>
    public const int WasteArgb = unchecked((int)0xFFECEFF1);

    /// <summary>The 2D capacity track's hairline stroke.</summary>
    public const int TrackArgb = unchecked((int)0xFFDDE3E8);

    /// <summary>Number of part colours in the table. One, for the reason in the type summary.</summary>
    public const int PaletteSize = 1;

    /// <summary>The palette index for a part id. Always 0 while the table has one entry.</summary>
    public static int ColourKeyFor(string? partId) => 0;

    /// <summary>
    /// Resolves a payload's colour key. An unknown key — a payload written by a future build with a
    /// larger table — draws in the standard part colour instead of throwing: a preview that is the
    /// wrong shade is still an honest picture of the geometry.
    /// </summary>
    public static int ArgbAt(int colourKey) => PartArgb;
}
