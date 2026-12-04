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
/// <para><b>These values must equal <c>Themes/Palette.xaml</c>.</b> The desktop palette is the single
/// source of colour for everything on screen, but this assembly cannot reference it (it is WPF-free by
/// design, and the worker loads it). So the integers are duplicated here and
/// <c>ThemePaletteTests.Palette_agrees_with_the_shared_preview_colour_table</c> asserts the two tables
/// match. Change a colour in one without the other and that test fails, which is the point: a part
/// drawn one colour in the bar and another in the viewport is the defect this file prevents.</para>
/// </summary>
public static class PreviewPalette
{
    /// <summary>The single part fill — <c>NestedFillBrush</c> in the desktop palette.</summary>
    public const int PartArgb = unchecked((int)0xFF4B8DF8);

    /// <summary>The clamp-recovered tail piece fill — <c>TailPieceFillBrush</c> in the desktop palette.</summary>
    public const int TailPieceArgb = unchecked((int)0xFF10B981);

    /// <summary>The shared-cut signal — <c>CutMarkBrush</c> in the desktop palette.</summary>
    public const int CutArgb = unchecked((int)0xFFFF5252);

    /// <summary>
    /// The dark end of the part colour, used as the 3D seam between two parts: the equivalent of the
    /// hairline the 2D bar draws where parts meet. It is the SAME hue, not a second palette entry — a
    /// part is still one colour on both screens, it just has an edge in 3D. It has to sit 3:1 off the
    /// fill or a packed bar reads as one long member, which is why it is nearly black rather than a
    /// slightly darker blue.
    /// </summary>
    public const int SeamArgb = unchecked((int)0xFF071226);

    /// <summary>The waste/remnant fill of the 2D capacity track — <c>WasteFillBrush</c>.</summary>
    public const int WasteArgb = unchecked((int)0xFF1F293D);

    /// <summary>The capacity track's hairline stroke — <c>TrackStrokeBrush</c>.</summary>
    public const int TrackArgb = unchecked((int)0xFF4A5D80);

    /// <summary>Number of part colours in the table. One, for the reason in the type summary.</summary>
    public const int PaletteSize = 1;

    /// <summary>
    /// Six deterministic part colours used when the 3D preview's "Color by part" toggle is enabled.
    /// Tuned for legibility against the dark CAD viewport background: entry 0 matches
    /// <see cref="PartArgb"/>; none clashes with the amber selection highlight or the red shared-cut
    /// marker.
    /// </summary>
    private static readonly int[] DistinctPalette =
    {
        PartArgb,                    // 0: CAD steel blue (#4B8DF8)
        unchecked((int)0xFF2DD4BF),  // 1: luminous teal
        unchecked((int)0xFFA78BFA),  // 2: vivid violet
        unchecked((int)0xFF38BDF8),  // 3: sky cyan
        unchecked((int)0xFFA3E635),  // 4: lime-olive
        unchecked((int)0xFFE879F9),  // 5: orchid magenta
    };

    /// <summary>Number of entries in the per-part distinct palette.</summary>
    public const int DistinctPaletteSize = 6;

    /// <summary>The palette index for a part id. Always 0 while the table has one entry.</summary>
    public static int ColourKeyFor(string? partId) => 0;

    /// <summary>
    /// Resolves a payload's colour key. An unknown key — a payload written by a future build with a
    /// larger table — draws in the standard part colour instead of throwing: a preview that is the
    /// wrong shade is still an honest picture of the geometry.
    /// </summary>
    public static int ArgbAt(int colourKey) => PartArgb;

    /// <summary>
    /// Deterministic 6-colour palette helper for per-part colouring in the 3D preview.
    /// Wraps safely for any integer index (including negative indices).
    /// </summary>
    public static int DistinctArgbAt(int index)
    {
        int wrapped = ((index % DistinctPalette.Length) + DistinctPalette.Length) % DistinctPalette.Length;
        return DistinctPalette[wrapped];
    }
}
