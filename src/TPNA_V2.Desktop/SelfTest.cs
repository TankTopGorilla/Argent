using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Path = System.IO.Path;

namespace TPNA_V2.Desktop;

/// <summary>
/// Headless smoke check for the desktop host: renders a simple visual tree offscreen and
/// proves the PNG is non-blank. Because the app is a WinExe, results go to
/// <c>selftest/selftest.txt</c> (exit code 0/1 is the machine-readable verdict).
/// </summary>
internal static class SelfTest
{
    private const int Width = 1200;
    private const int Height = 800;
    private const long MinimumPngBytes = 1024;

    public static int Run()
    {
        string artifactDirectory = Path.Combine(LocateRepositoryRoot(), "selftest");
        Directory.CreateDirectory(artifactDirectory);
        string pngPath = Path.Combine(artifactDirectory, "render.png");
        string reportPath = Path.Combine(artifactDirectory, "selftest.txt");

        var lines = new List<string>();
        int exitCode = 1;
        try
        {
            var element = new Border
            {
                Width = Width,
                Height = Height,
                Background = Brushes.White,
                Child = BuildContent(),
            };

            element.Measure(new Size(Width, Height));
            element.Arrange(new Rect(0, 0, Width, Height));

            var bitmap = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(element);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (FileStream fs = File.Create(pngPath))
            {
                encoder.Save(fs);
            }

            long pngBytes = new FileInfo(pngPath).Length;
            int nonWhitePixels = CountNonWhitePixels(bitmap);

            bool pass = pngBytes > MinimumPngBytes && nonWhitePixels > 0;
            lines.Add(pass ? "selftest: PASS" : "selftest: FAIL");
            lines.Add($"png: {pngPath}");
            lines.Add($"png-bytes: {pngBytes.ToString(CultureInfo.InvariantCulture)}");
            lines.Add($"size: {Width}x{Height}");
            lines.Add($"non-white-pixels: {nonWhitePixels.ToString(CultureInfo.InvariantCulture)}");
            lines.Add($"reason: {(pass ? "ok" : "blank or trivial render")}");
            if (pass)
            {
                exitCode = 0;
            }
        }
        catch (Exception ex)
        {
            lines.Add("selftest: FAIL");
            lines.Add($"png: {pngPath}");
            lines.Add($"exception: {ex.GetType().FullName}: {ex.Message}");
        }
        finally
        {
            lines.Add($"exit: {exitCode.ToString(CultureInfo.InvariantCulture)}");
            File.WriteAllLines(reportPath, lines);
            foreach (string line in lines)
            {
                Console.WriteLine(line);
            }
            Console.WriteLine($"report: {reportPath}");
        }

        return exitCode;
    }

    private static FrameworkElement BuildContent()
    {
        var panel = new Grid();
        panel.Children.Add(new Rectangle
        {
            Width = 480,
            Height = 260,
            Fill = new SolidColorBrush(Color.FromRgb(0x1F, 0x6F, 0xEB)),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(48, 48, 0, 0),
        });
        panel.Children.Add(new TextBlock
        {
            Text = "TPNA_V2 offscreen render self-test",
            FontSize = 28,
            Foreground = Brushes.Black,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(48, 0, 0, 48),
        });
        return panel;
    }

    private static int CountNonWhitePixels(RenderTargetBitmap bitmap)
    {
        int stride = Width * 4;
        byte[] pixels = new byte[stride * Height];
        bitmap.CopyPixels(pixels, stride, 0);

        int nonWhite = 0;
        for (int offset = 0; offset < pixels.Length; offset += 4)
        {
            // Pbgra32: B, G, R, A.
            if (pixels[offset] != 0xFF || pixels[offset + 1] != 0xFF || pixels[offset + 2] != 0xFF)
            {
                nonWhite++;
            }
        }

        return nonWhite;
    }

    private static string LocateRepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "TPNA_V2.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        return Directory.GetCurrentDirectory();
    }
}
