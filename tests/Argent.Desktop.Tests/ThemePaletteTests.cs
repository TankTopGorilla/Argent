using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml.Linq;
using Argent.Desktop.Controls;
using Argent.Desktop.ViewModels;
using Argent.Desktop.Views;
using Argent.Recognition.Isolation.Export;

namespace Argent.Desktop.Tests;

/// <summary>
/// The theme has exactly one source of colour, and these tests are what keeps it that way.
///
/// <para><b>Why text and not the running app.</b> Every assertion here parses the XAML as XML. A test
/// that loaded the dictionary through WPF would need an <see cref="Application"/> and a dispatcher, and
/// would still pass on a file whose keys are correct but whose <i>values</i> are unreadable. Parsing the
/// text lets these tests police the rule that actually matters — one palette file owns every colour —
/// as well as the values, on any thread.</para>
///
/// <para><b>Why the key-resolution test exists at all.</b> WPF resolves a <c>StaticResource</c> at load
/// time and throws, but only for the view that is loaded; a view nobody opens in a test can carry a
/// typo for months. Enumerating keys across every file is the only check that sees all of them.</para>
/// </summary>
[Collection("WpfSta")]
public sealed class ThemePaletteTests
{
    private const string PaletteRelativePath = "src/Argent.Desktop/Themes/Palette.xaml";
    private const string ControlsRelativePath = "src/Argent.Desktop/Themes/Controls.xaml";

    /// <summary>Every Desktop XAML that is allowed to reference a palette key.</summary>
    private static readonly string[] ViewFiles =
    {
        "src/Argent.Desktop/App.xaml",
        "src/Argent.Desktop/MainWindow.xaml",
        "src/Argent.Desktop/Views/SetupView.xaml",
        "src/Argent.Desktop/Views/RunView.xaml",
        "src/Argent.Desktop/Views/ResultsView.xaml",
        "src/Argent.Desktop/Views/PreviewView.xaml",
        "src/Argent.Desktop/Views/ExportView.xaml",
        "src/Argent.Desktop/Views/ImportPartsWindow.xaml",
        "src/Argent.Desktop/Views/AboutWindow.xaml",
        "src/Argent.Desktop/Controls/StockBar.xaml",
        ControlsRelativePath,
    };

    // ------------------------------------------------------------------ T1

    /// <summary>
    /// Every resource key a view asks for must exist. A typo in a <c>StaticResource</c> is a load-time
    /// crash for that view and a silent absence for anyone reading the diff.
    /// </summary>
    [Fact]
    public void Every_resource_key_a_view_references_resolves_in_the_palette()
    {
        Dictionary<string, string> palette = ReadPalette();
        Assert.True(palette.Count > 0, $"{PaletteRelativePath} declares no keys");

        XDocument controlsDoc = Load(ControlsRelativePath);
        var controlsKeys = new HashSet<string>(
            controlsDoc.Descendants()
                .Select(e => e.Attribute(XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value)
                .Where(v => !string.IsNullOrEmpty(v))
                .Select(v => v!),
            StringComparer.Ordinal);

        var unresolved = new List<string>();
        foreach (string relative in ViewFiles)
        {
            XDocument document = Load(relative);
            bool mergesControls = document.Descendants()
                .Any(e => e.Name.LocalName == "ResourceDictionary" &&
                          (e.Attribute("Source")?.Value?.EndsWith("Themes/Controls.xaml", StringComparison.OrdinalIgnoreCase) ?? false));

            // Keys the file defines itself (DataTemplates, styles, converters) are legitimate targets.
            var local = new HashSet<string>(
                document.Descendants()
                    .Select(e => e.Attribute(XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value)
                    .Where(v => !string.IsNullOrEmpty(v))
                    .Select(v => v!),
                StringComparer.Ordinal);

            foreach ((string key, int line) in ReferencedKeys(document))
            {
                if (palette.ContainsKey(key) || local.Contains(key) || (mergesControls && controlsKeys.Contains(key)))
                {
                    continue;
                }

                unresolved.Add($"{relative}:{line} references {{{key}}} which no dictionary defines");
            }
        }

        Assert.True(
            unresolved.Count == 0,
            "unresolved resource keys:" + Environment.NewLine + string.Join(Environment.NewLine, unresolved));
    }

    /// <summary>Every palette entry is a frozen-able SolidColorBrush with a literal colour.</summary>
    [Fact]
    public void Every_palette_entry_is_a_solid_colour_brush_with_a_hex_colour()
    {
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XDocument palette = Load(PaletteRelativePath);

        var bad = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (XElement element in palette.Descendants(presentation + "SolidColorBrush"))
        {
            string? key = element.Attribute(XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value;
            string? colour = element.Attribute("Color")?.Value;

            if (string.IsNullOrWhiteSpace(key))
            {
                bad.Add("a SolidColorBrush has no x:Key");
                continue;
            }

            if (!seen.Add(key))
            {
                bad.Add($"{key} is declared twice");
            }

            if (colour is null || !colour.StartsWith('#') || !IsHexColour(colour))
            {
                bad.Add($"{key} has colour \"{colour}\" which is not a hex literal");
            }
        }

        Assert.True(bad.Count == 0, string.Join(Environment.NewLine, bad));
        Assert.True(seen.Count >= 45, $"only {seen.Count} palette keys: the palette looks truncated");
    }

    // ------------------------------------------------------------------ T2

    /// <summary>
    /// No Desktop XAML outside the palette may contain a colour literal. This is the "single source of
    /// colour" rule made executable: without it, the next edit re-introduces a hardcoded hex and the
    /// palette silently stops being the palette.
    /// </summary>
    [Fact]
    public void No_desktop_xaml_outside_the_palette_contains_a_hex_colour_literal()
    {
        string[] offenders = HexLiteralsOutsidePalette();

        Assert.True(
            offenders.Length == 0,
            "colour literals outside " + PaletteRelativePath + ":" + Environment.NewLine +
            string.Join(Environment.NewLine, offenders));
    }

    /// <summary>
    /// The scan behind <see cref="No_desktop_xaml_outside_the_palette_contains_a_hex_colour_literal"/>,
    /// separated so the mutation check can prove it is the scan and not something else doing the work.
    /// </summary>
    internal static string[] HexLiteralsOutsidePalette()
    {
        string root = RepoRoot();
        var offenders = new List<string>();

        foreach (string path in Directory.EnumerateFiles(
                     Path.Combine(root, "src", "Argent.Desktop"), "*.xaml", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (string.Equals(relative, PaletteRelativePath, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string[] lines = File.ReadAllLines(path);
            for (int i = 0; i < lines.Length; i++)
            {
                // A URL fragment or an XML entity is not a colour; only #RGB/#RRGGBB/#AARRGGBB are.
                foreach (string token in lines[i].Split(new[] { ' ', '"', '\'', '=', ';', ',', '(', ')' }))
                {
                    if (token.StartsWith('#') && IsHexColour(token))
                    {
                        offenders.Add($"{relative}:{i + 1}  {token}");
                    }
                }
            }
        }

        return offenders.OrderBy(o => o, StringComparer.Ordinal).ToArray();
    }

    // ------------------------------------------------------------------ T3

    /// <summary>
    /// The 2D bar and the 3D viewport must agree, because a part drawn in one colour in the bar and
    /// another in the viewport is the defect the shared table exists to prevent. The table lives in a
    /// WPF-free assembly, so this test is the only thing that can compare the two.
    /// </summary>
    [Fact]
    public void Palette_agrees_with_the_shared_preview_colour_table()
    {
        Dictionary<string, string> palette = ReadPalette();

        AssertAgrees(palette, "NestedFillBrush", PreviewPalette.PartArgb);
        AssertAgrees(palette, "TailPieceFillBrush", PreviewPalette.TailPieceArgb);
        AssertAgrees(palette, "NestedSeamBrush", PreviewPalette.SeamArgb);
        AssertAgrees(palette, "WasteFillBrush", PreviewPalette.WasteArgb);
        AssertAgrees(palette, "TrackStrokeBrush", PreviewPalette.TrackArgb);
        AssertAgrees(palette, "CutMarkBrush", PreviewPalette.CutArgb);
    }

    // ------------------------------------------------------------------ T4

    /// <summary>
    /// Text must survive a workshop screen read off-axis under glare, so body text has a 7:1 floor
    /// rather than WCAG AA's 4.5:1. Semantic edges need 3:1 against their own wash to be a boundary
    /// at all.
    /// </summary>
    [Fact]
    public void Body_text_and_semantic_pairs_meet_the_contrast_floors()
    {
        Dictionary<string, string> p = ReadPalette();

        // (foreground, background, floor) — the pairs the views actually put together.
        (string Fg, string Bg, double Floor)[] pairs =
        {
            ("TextPrimaryBrush", "PanelBrush", 7.0),
            ("TextPrimaryBrush", "SurfaceBrush", 7.0),
            ("TextPrimaryBrush", "PanelSunkenBrush", 7.0),
            ("TextSecondaryBrush", "PanelBrush", 7.0),
            ("TextSecondaryBrush", "SurfaceBrush", 7.0),
            ("TextMutedBrush", "PanelBrush", 4.5),
            ("TextMutedBrush", "SurfaceBrush", 4.5),
            ("TextMutedBrush", "PanelSunkenBrush", 4.5),
            ("TextOnAccentBrush", "AccentBrush", 4.5),
            ("TextOnAccentBrush", "DangerBrush", 4.5),
            ("RailTextBrush", "RailBrush", 7.0),
            ("RailMutedBrush", "RailBrush", 4.5),
            ("DisabledTextBrush", "DisabledSurfaceBrush", 4.5),
            ("ControlBrush", "PanelBrush", 1.1),
            ("TextSecondaryBrush", "ControlBrush", 4.5),
            ("HairlineStrongBrush", "PanelBrush", 3.0),
            ("FocusRingBrush", "PanelBrush", 3.0),
            ("NestedTextBrush", "NestedSurfaceBrush", 7.0),
            ("NestedFillBrush", "WasteFillBrush", 3.0),
            ("NestedSeamBrush", "NestedFillBrush", 3.0),
            ("CutMarkBrush", "PanelBrush", 3.0),
            ("OkBorderBrush", "OkSurfaceBrush", 3.0),
            ("OkTextBrush", "OkSurfaceBrush", 7.0),
            ("BlockedBorderBrush", "BlockedSurfaceBrush", 3.0),
            ("BlockedTextBrush", "BlockedSurfaceBrush", 7.0),
            ("ReviewBorderBrush", "ReviewSurfaceBrush", 3.0),
            ("ReviewTextBrush", "ReviewSurfaceBrush", 7.0),
            ("WarningBorderBrush", "WarningSurfaceBrush", 3.0),
            ("WarningTextBrush", "WarningSurfaceBrush", 7.0),
            ("NoticeBorderBrush", "NoticeSurfaceBrush", 3.0),
            ("NoticeTextBrush", "NoticeSurfaceBrush", 7.0),
            // The 3D stock envelope and selection highlight must read clearly on both PanelBrush and
            // ViewportBackgroundBrush so the remnant outline and selected parts stand out cleanly.
            ("EnvelopeBrush", "PanelBrush", 3.0),
            ("EnvelopeBrush", "ViewportBackgroundBrush", 3.0),
            ("SelectedPartBrush", "PanelBrush", 3.0),
            ("SelectedPartBrush", "ViewportBackgroundBrush", 3.0),
            ("SeparatorBrush", "NestedFillBrush", 3.0),
        };

        var failures = new List<string>();
        foreach ((string fg, string bg, double floor) in pairs)
        {
            double ratio = Contrast(Rgb(p[fg]), Rgb(p[bg]));
            if (ratio < floor)
            {
                failures.Add(
                    $"{fg} on {bg} = {ratio.ToString("0.00", CultureInfo.InvariantCulture)}:1, floor {floor}");
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    // ------------------------------------------------------------------ T5

    /// <summary>
    /// The four outcome states must stay apart after simulating the three common colour deficiencies.
    /// Measured reason this test exists: an earlier candidate set collapsed to a worst deuteranopia
    /// separation of dE 10 (indistinguishable) while looking perfectly different to normal vision, and
    /// the old palette shipped <c>Review</c> and <c>Warning</c> as the same <c>#F59E0B</c>.
    /// </summary>
    [Fact]
    public void The_four_outcome_states_stay_apart_under_three_colour_deficiencies()
    {
        Dictionary<string, string> p = ReadPalette();
        string[] states = { "Ok", "Blocked", "Review", "Warning" };

        // Machado, Oliveira & Fernandes (2009), severity 1.0, applied in linear RGB.
        (string Name, double[,] Matrix)[] deficiencies =
        {
            ("deuteranopia", new[,] { { 0.152286, 1.052583, -0.204868 }, { 0.114503, 0.786281, 0.099216 }, { -0.003882, -0.048116, 1.051998 } }),
            ("protanopia", new[,] { { 0.11238, 0.88762, 0.0 }, { 0.11238, 0.88762, 0.0 }, { 0.00401, -0.00401, 1.0 } }),
            ("tritanopia", new[,] { { 1.0, 0.0, 0.0 }, { 0.0, 0.395913, 0.604087 }, { 0.0, 0.0, 1.0 } }),
        };

        var failures = new List<string>();
        foreach ((string name, double[,] matrix) in deficiencies)
        {
            for (int i = 0; i < states.Length; i++)
            {
                for (int j = i + 1; j < states.Length; j++)
                {
                    string ka = states[i] + "BorderBrush";
                    string kb = states[j] + "BorderBrush";
                    double delta = DeltaE76(Simulate(Rgb(p[ka]), matrix), Simulate(Rgb(p[kb]), matrix));
                    if (delta < 22.0)
                    {
                        failures.Add($"{name}: {ka} vs {kb} dE {delta.ToString("0.00", CultureInfo.InvariantCulture)} < 22");
                    }
                }
            }
        }

        // Lightness is the one channel no deficiency removes, so it is asserted separately: if two
        // states differ only in hue, a monochrome print (or a greyscale photo of the screen) loses it.
        for (int i = 0; i < states.Length; i++)
        {
            for (int j = i + 1; j < states.Length; j++)
            {
                double gap = Math.Abs(Lab(Rgb(p[states[i] + "BorderBrush"]))[0] - Lab(Rgb(p[states[j] + "BorderBrush"]))[0]);
                if (gap < 6.0)
                {
                    failures.Add($"L*: {states[i]} vs {states[j]} gap {gap.ToString("0.00", CultureInfo.InvariantCulture)} < 6");
                }
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    // ------------------------------------------------------------------ T6

    /// <summary>
    /// Each view must load on its own and paint itself with the palette. This is the test that catches a
    /// view missing its merge: WPF resolves a resource against the element tree, so a view with no
    /// dictionary either throws here or paints nothing.
    /// </summary>
    [Fact]
    public void Every_view_loads_and_paints_itself_with_the_palette()
    {
        Dictionary<string, string> palette = ReadPalette();
        Color expected = Rgb(palette["SurfaceBrush"]);

        var screens = new Dictionary<string, (Color? Background, Exception? Failure)>();
        var thread = new Thread(() =>
        {
            try
            {
                screens["SetupView"] = Probe(() => new SetupView { DataContext = new SetupViewModel(() => null, new Argent.Application.AppSettings()) });
                screens["RunView"] = Probe(() => new RunView());
                screens["ResultsView"] = Probe(() => new ResultsView { DataContext = new ResultsViewModel(ResultsFixture.Create()) });
                screens["PreviewView"] = Probe(() => new PreviewView { DataContext = new PreviewViewModel(() => PreviewMeshLoad.Unavailable("no payload")) });
                screens["ExportView"] = Probe(() => new ExportView { DataContext = new ExportViewModel((_, _) => throw new InvalidOperationException("never"), string.Empty) });
                screens["ImportPartsWindow"] = Probe(() => new ImportPartsWindow(new ImportPartsViewModel(
                    () => null,
                    (_, _) => System.Threading.Tasks.Task.FromResult<IReadOnlyList<Argent.Application.PartRecognitionInfo>>(Array.Empty<Argent.Application.PartRecognitionInfo>()),
                    (_, _) => System.Threading.Tasks.Task.FromResult(PartPreviewOutcome.Unavailable("no preview")))));
                screens["AboutWindow"] = Probe(() => new AboutWindow(new AboutViewModel("v0.7.2")));
                screens["MainWindow"] = Probe(() => new MainWindow());
                // StockBar is a component, not a screen: it has no surface of its own, so it is only
                // required to LOAD (its keys include the part fill and the cut mark).
                screens["StockBar"] = Probe(() => new StockBar());
            }
            catch (Exception ex)
            {
                screens["harness"] = (null, ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        var failures = new List<string>();
        foreach ((string name, (Color? background, Exception? failure)) in screens)
        {
            if (failure is not null)
            {
                failures.Add($"{name} failed to load: {failure.GetType().Name}: {failure.Message}");
                continue;
            }

            // A component has no surface; every screen must paint the palette's surface.
            if (name is "StockBar")
            {
                continue;
            }

            if (background is null)
            {
                failures.Add($"{name} loaded but its root has no Background, so the palette never reached it");
                continue;
            }

            if (background.Value != expected)
            {
                failures.Add($"{name} background {background.Value} is not SurfaceBrush {expected}");
            }
        }

        // The list must be complete: a new screen nobody added here would otherwise escape in silence.
        Assert.Equal(9, screens.Count);
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    private static (Color? Background, Exception? Failure) Probe(Func<FrameworkElement> build)
    {
        try
        {
            FrameworkElement element = build();
            element.Measure(new Size(1200, 800));
            element.Arrange(new Rect(0, 0, 1200, 800));
            element.UpdateLayout();

            return (element switch
            {
                Control control => control.Background is SolidColorBrush brush ? brush.Color : null,
                Panel panel => panel.Background is SolidColorBrush brush ? brush.Color : null,
                _ => null,
            }, null);
        }
        catch (Exception ex)
        {
            return (null, ex);
        }
    }

    // ------------------------------------------------------------------ helpers

    private static void AssertAgrees(Dictionary<string, string> palette, string key, int argb)
    {
        Color expected = Color.FromArgb(
            (byte)((argb >> 24) & 0xFF),
            (byte)((argb >> 16) & 0xFF),
            (byte)((argb >> 8) & 0xFF),
            (byte)(argb & 0xFF));
        Color actual = Rgb(palette[key]);

        Assert.Equal(expected, actual);
    }

    /// <summary>Palette key → colour text, read from the file as text.</summary>
    private static Dictionary<string, string> ReadPalette()
    {
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XDocument document = Load(PaletteRelativePath);

        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (XElement element in document.Descendants(presentation + "SolidColorBrush"))
        {
            string? key = element.Attribute(XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value;
            string? colour = element.Attribute("Color")?.Value;
            if (key is not null && colour is not null)
            {
                map[key] = colour;
            }
        }

        return map;
    }

    /// <summary>Every <c>{StaticResource K}</c> / <c>{DynamicResource K}</c> in a document, with its line.</summary>
    private static IEnumerable<(string Key, int Line)> ReferencedKeys(XDocument document)
    {
        foreach (XElement element in document.Descendants())
        {
            foreach (XAttribute attribute in element.Attributes())
            {
                foreach (string token in MarkupTokens(attribute.Value))
                {
                    // {StaticResource Foo}, {DynamicResource Foo}, {Binding X, Converter={StaticResource Foo}}
                    foreach (string marker in new[] { "StaticResource", "DynamicResource" })
                    {
                        int at = token.IndexOf(marker, StringComparison.Ordinal);
                        if (at < 0) continue;

                        string rest = token[(at + marker.Length)..].TrimStart(' ', '\t');
                        int end = 0;
                        while (end < rest.Length && (char.IsLetterOrDigit(rest[end]) || rest[end] is '_' or '.'))
                        {
                            end++;
                        }

                        if (end > 0)
                        {
                            yield return (rest[..end], LineOf(document, attribute));
                        }
                    }
                }
            }
        }
    }

    /// <summary>Splits an attribute value into its markup-extension tokens, brace-balanced.</summary>
    private static IEnumerable<string> MarkupTokens(string value)
    {
        int i = 0;
        while (i < value.Length)
        {
            if (value[i] != '{')
            {
                i++;
                continue;
            }

            int depth = 0;
            int start = i;
            for (; i < value.Length; i++)
            {
                if (value[i] == '{') depth++;
                else if (value[i] == '}')
                {
                    depth--;
                    if (depth == 0)
                    {
                        i++;
                        break;
                    }
                }
            }

            yield return value[start..Math.Min(i, value.Length)];
        }
    }

    /// <summary>
    /// XDocument does not keep source lines, so the line number is recovered by finding the attribute
    /// value in the file. Approximate by design: it only has to point a human at the right place.
    /// </summary>
    private static int LineOf(XDocument document, XAttribute attribute)
    {
        string? path = document.BaseUri is { Length: > 0 } uri && uri.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
            ? new Uri(uri).LocalPath
            : null;
        if (path is null || !File.Exists(path))
        {
            return 0;
        }

        string needle = attribute.Value;
        string[] lines = File.ReadAllLines(path);
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].Contains(needle, StringComparison.Ordinal))
            {
                return i + 1;
            }
        }

        return 0;
    }

    private static XDocument Load(string relativePath)
    {
        string path = Path.Combine(RepoRoot(), relativePath.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(path), $"{relativePath} does not exist");
        return XDocument.Load(path, LoadOptions.SetBaseUri);
    }

    private static bool IsHexColour(string token)
    {
        if (token.Length is not (4 or 5 or 7 or 9) || token[0] != '#')
        {
            return false;
        }

        for (int i = 1; i < token.Length; i++)
        {
            if (!Uri.IsHexDigit(token[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Argent.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Argent.sln not found");
    }

    // ------------------------------------------------------------------ colour maths

    /// <summary>"#RRGGBB" or "#AARRGGBB" to a WPF colour.</summary>
    private static Color Rgb(string hex)
    {
        string h = hex.TrimStart('#');
        if (h.Length == 3)
        {
            h = string.Concat(h.Select(c => new string(c, 2)));
        }

        if (h.Length == 6)
        {
            h = "FF" + h;
        }

        Assert.Equal(8, h.Length);
        return Color.FromArgb(
            byte.Parse(h[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            byte.Parse(h[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            byte.Parse(h[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            byte.Parse(h[6..8], NumberStyles.HexNumber, CultureInfo.InvariantCulture));
    }

    /// <summary>WCAG 2.1 relative-luminance contrast ratio.</summary>
    private static double Contrast(Color a, Color b)
    {
        double la = Luminance(a);
        double lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(Color c) =>
        (0.2126 * Linear(c.R)) + (0.7152 * Linear(c.G)) + (0.0722 * Linear(c.B));

    private static double Linear(byte channel)
    {
        double v = channel / 255.0;
        return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
    }

    private static Color Simulate(Color c, double[,] m)
    {
        double r = Linear(c.R), g = Linear(c.G), b = Linear(c.B);
        byte Channel(int row)
        {
            double v = (m[row, 0] * r) + (m[row, 1] * g) + (m[row, 2] * b);
            v = Math.Clamp(v, 0.0, 1.0);
            double s = v <= 0.0031308 ? 12.92 * v : (1.055 * Math.Pow(v, 1 / 2.4)) - 0.055;
            return (byte)Math.Round(Math.Clamp(s, 0.0, 1.0) * 255);
        }

        return Color.FromRgb(Channel(0), Channel(1), Channel(2));
    }

    private static double[] Lab(Color c)
    {
        double r = Linear(c.R), g = Linear(c.G), b = Linear(c.B);
        double x = (0.4124564 * r) + (0.3575761 * g) + (0.1804375 * b);
        double y = (0.2126729 * r) + (0.7151522 * g) + (0.0721750 * b);
        double z = (0.0193339 * r) + (0.1191920 * g) + (0.9503041 * b);

        static double F(double t) => t > 216.0 / 24389.0 ? Math.Cbrt(t) : ((841.0 / 108.0) * t) + (4.0 / 29.0);

        double fx = F(x / 0.95047), fy = F(y), fz = F(z / 1.08883);
        return new[] { (116 * fy) - 16, 500 * (fx - fy), 200 * (fy - fz) };
    }

    private static double DeltaE76(Color a, Color b)
    {
        double[] la = Lab(a), lb = Lab(b);
        double dl = la[0] - lb[0], da = la[1] - lb[1], db = la[2] - lb[2];
        return Math.Sqrt((dl * dl) + (da * da) + (db * db));
    }
}
