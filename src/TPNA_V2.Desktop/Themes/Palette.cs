using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace TPNA_V2.Desktop.Themes;

/// <summary>
/// Typed access to <c>Themes/Palette.xaml</c> for colours that WPF cannot resolve from XAML — the
/// 3D materials <see cref="Controls.NestViewport"/> builds in code, and the bar brushes
/// <see cref="Controls.StockBarItem"/> hands to its rectangles.
///
/// <para><b>Why a pack URI and not <c>Application.Current.Resources</c>.</b> The XAML has to work in
/// three hosts: the app (where <c>App.xaml</c> merges the palette), the offscreen self-test (which
/// builds views with no <c>Application</c> at all) and the test suite (where
/// <c>Application.ResourceAssembly</c> is the <i>test</i> assembly, not this one). A
/// <c>Application.Current</c> lookup throws in two of those. The assembly-qualified pack URI names this
/// assembly explicitly, so it resolves identically everywhere.</para>
///
/// <para><b>Why an unknown key throws.</b> A silent fallback would let a typo become a wrong colour
/// that nobody notices; the whole point of one palette is that a missing key is a defect. Callers that
/// genuinely have an optional colour should ask for it with a key that exists.</para>
/// </summary>
public static class Palette
{
    /// <summary>Assembly-qualified so it does not depend on <c>Application.ResourceAssembly</c>.</summary>
    private const string PaletteUri = "/TPNA_V2.Desktop;component/Themes/Palette.xaml";

    /// <summary>
    /// Loaded lazily and cached. <see cref="Application.LoadComponent"/> is used rather than
    /// <c>new ResourceDictionary { Source = … }</c> because the latter goes through WPF's pack
    /// web-request handler, which needs a pack scheme registered by <c>Application</c> — absent in a
    /// test host, where it throws "The URI prefix is not recognized". <c>LoadComponent</c> reads the
    /// compiled BAML straight out of this assembly, so it works in the app, the offscreen self-test
    /// and the suite identically.
    /// </summary>
    private static readonly Lazy<ResourceDictionary> Dictionary = new(Load, isThreadSafe: true);

    /// <summary>The brush for <paramref name="key"/>, frozen. Throws when the key is absent.</summary>
    public static SolidColorBrush Brush(string key)
    {
        object? value = Dictionary.Value[key];
        if (value is not SolidColorBrush brush)
        {
            throw new KeyNotFoundException(
                $"The palette has no SolidColorBrush for the key \"{key}\". " +
                $"Add it to Themes/Palette.xaml rather than hardcoding a colour.");
        }

        return brush;
    }

    /// <summary>The colour for <paramref name="key"/>. Throws when the key is absent.</summary>
    public static Color Color(string key) => Brush(key).Color;

    /// <summary>
    /// The colour for <paramref name="key"/> as the <c>0xAARRGGBB</c> integer the shared
    /// <c>PreviewPalette</c> table uses.
    /// </summary>
    public static int Argb(string key)
    {
        Color color = Color(key);
        return unchecked((color.A << 24) | (color.R << 16) | (color.G << 8) | color.B);
    }

    private static ResourceDictionary Load()
    {
        // No Freeze(): ResourceDictionary is not Freezable. The brushes inside it are frozen
        // individually by po:Freeze="True", which is what actually matters for sharing.
        return (ResourceDictionary)System.Windows.Application.LoadComponent(
            new Uri(PaletteUri, UriKind.Relative));
    }
}
