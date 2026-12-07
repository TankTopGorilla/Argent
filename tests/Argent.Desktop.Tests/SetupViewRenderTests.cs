using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Argent.Application;
using Argent.Desktop.ViewModels;
using Argent.Desktop.Views;
using Argent.Domain;

namespace Argent.Desktop.Tests;

/// <summary>
/// Renders the Setup screen offscreen the way <c>SelfTest</c> does, and proves the rack editor actually
/// reaches the visual tree with one editor per stock row. A blank render, or a view model whose rows never
/// become controls, is the failure this exists to catch.
/// </summary>
[Collection("WpfSta")]
public sealed class SetupViewRenderTests
{
    private const int Width = 1200;
    private const int Height = 800;

    [Fact]
    public void Setup_view_renders_the_rack_rows_and_is_not_blank()
    {
        int nonWhitePixels = 0;
        int pngBytes = 0;
        int rowEditors = 0;
        Exception? failure = null;

        // WPF requires STA; xunit runs on the thread pool, so the render gets its own thread.
        var thread = new Thread(() =>
        {
            try
            {
                var settings = new AppSettings(
                    PartsDirectory: @"C:\parts",
                    OutputDirectory: @"C:\out",
                    StockLengthMm: 6000);
                var vm = new SetupViewModel(() => null, settings);
                vm.StockRows.Add(new StockRowViewModel(12000, 4));
                vm.RemnantThresholdMm = 350;

                var view = new SetupView { DataContext = vm };
                var host = new Border
                {
                    Width = Width,
                    Height = Height,
                    Background = Brushes.White,
                    Child = view,
                };

                host.Measure(new Size(Width, Height));
                host.Arrange(new Rect(0, 0, Width, Height));
                host.UpdateLayout();

                rowEditors = Descendants<FrameworkElement>(view)
                    .Count(e => string.Equals(e.Tag as string, "stock-row", StringComparison.Ordinal));

                var bitmap = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(host);

                byte[] pixels = new byte[Width * Height * 4];
                bitmap.CopyPixels(pixels, Width * 4, 0);
                int nonWhite = 0;
                for (int offset = 0; offset < pixels.Length; offset += 4)
                {
                    if (pixels[offset] != 0xFF || pixels[offset + 1] != 0xFF || pixels[offset + 2] != 0xFF)
                    {
                        nonWhite++;
                    }
                }

                nonWhitePixels = nonWhite;

                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                string path = Path.Combine(
                    Path.GetTempPath(), "argent-setup-rack-" + Guid.NewGuid().ToString("N") + ".png");
                try
                {
                    using (FileStream fs = File.Create(path))
                    {
                        encoder.Save(fs);
                    }

                    pngBytes = (int)new FileInfo(path).Length;
                }
                finally
                {
                    if (File.Exists(path))
                    {
                        File.Delete(path);
                    }
                }
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(failure);
        Assert.True(pngBytes > 1024, $"the render produced {pngBytes} bytes");
        Assert.True(nonWhitePixels > 0, "the render was blank");
        Assert.Equal(2, rowEditors);
    }

    [Fact]
    public void Setup_view_renders_categorized_profile_stock_rows_and_is_not_blank()
    {
        int profileRowEditors = 0;
        Exception? failure = null;

        var thread = new Thread(() =>
        {
            try
            {
                var vm = new SetupViewModel(() => null, new AppSettings(
                    PartsDirectory: @"C:\parts",
                    OutputDirectory: @"C:\out",
                    MaterialKey: "s235"));
                vm.ProfileRackRows.Add(new ProfileRackRowViewModel(StockProfileCategory.RectangularTube, "40x40x2", 6000, 4, "s235"));
                vm.ProfileRackRows.Add(new ProfileRackRowViewModel(StockProfileCategory.RectangularTube, "40x60x2", 6000, 5, "ss304"));

                var view = new SetupView { DataContext = vm };
                var host = new Border
                {
                    Width = Width,
                    Height = Height,
                    Background = Brushes.White,
                    Child = view,
                };

                host.Measure(new Size(Width, Height));
                host.Arrange(new Rect(0, 0, Width, Height));
                host.UpdateLayout();

                profileRowEditors = Descendants<FrameworkElement>(view)
                    .Count(e => string.Equals(e.Tag as string, "profile-rack-row", StringComparison.Ordinal));
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(failure);
        Assert.Equal(2, profileRowEditors);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root)
        where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                yield return match;
            }

            foreach (T descendant in Descendants<T>(child))
            {
                yield return descendant;
            }
        }
    }
}
