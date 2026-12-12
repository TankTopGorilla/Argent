using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Argent.Desktop.Localization;
using Argent.Desktop.ViewModels;
using Argent.Desktop.Views;

namespace Argent.Desktop.Tests;

[Collection("WpfSta")]
public sealed class AboutViewModelTests
{
    [Fact]
    public void Commands_launch_expected_uris_and_copy_email_with_localized_feedback()
    {
        try
        {
            Loc.Current.Language = Loc.English;
            var opened = new List<string>();
            string? copied = null;

            var vm = new AboutViewModel(
                version: "v0.7.2",
                openUri: uri => opened.Add(uri),
                copyText: text => copied = text);

            Assert.Equal("Argent", vm.AppName);
            Assert.Equal("v0.7.2", vm.Version);
            Assert.Equal("Berke Altay", vm.AuthorName);
            Assert.Equal("https://www.linkedin.com/in/berke-altay/", vm.LinkedInUrl);
            Assert.Equal("alltayberke@gmail.com", vm.EmailAddress);
            Assert.False(vm.HasStatusMessage);

            vm.OpenLinkedInCommand.Execute(null);
            vm.OpenEmailCommand.Execute(null);
            vm.OpenGitHubCommand.Execute(null);

            Assert.Equal(
                new[]
                {
                    "https://www.linkedin.com/in/berke-altay/",
                    "mailto:alltayberke@gmail.com",
                    "https://github.com/TankTopGorilla/Argent",
                },
                opened);
            Assert.False(vm.HasStatusMessage);

            vm.CopyEmailCommand.Execute(null);
            Assert.Equal("alltayberke@gmail.com", copied);
            Assert.True(vm.HasStatusMessage);
            Assert.Equal(Loc.Current["About.EmailCopied"], vm.StatusMessage);

            // Turkish copy feedback works too.
            Loc.Current.Language = Loc.Turkish;
            vm.CopyEmailCommand.Execute(null);
            Assert.Equal("E-posta adresi panoya kopyalandı.", vm.StatusMessage);
        }
        finally
        {
            Loc.Current.Language = Loc.English;
        }
    }

    [Fact]
    public void Failed_link_launch_surfaces_error_instead_of_throwing()
    {
        try
        {
            Loc.Current.Language = Loc.English;
            var vm = new AboutViewModel(
                openUri: _ => throw new InvalidOperationException("no browser registered"),
                copyText: _ => { });

            vm.OpenLinkedInCommand.Execute(null);

            Assert.True(vm.HasStatusMessage);
            Assert.Contains("no browser registered", vm.StatusMessage, StringComparison.Ordinal);
        }
        finally
        {
            Loc.Current.Language = Loc.English;
        }
    }

    [Fact]
    public void ShellViewModel_ShowAboutCommand_invokes_callback_and_exposes_version()
    {
        int calls = 0;
        var shell = new ShellViewModel(
            () => null,
            runner: (_, _, _) => throw new InvalidOperationException("unused"),
            showAbout: () => calls++);

        Assert.True(shell.ShowAboutCommand.CanExecute(null));
        shell.ShowAboutCommand.Execute(null);

        Assert.Equal(1, calls);
        Assert.StartsWith("v", shell.AppVersion, StringComparison.Ordinal);
        Assert.Equal($" · {shell.AppVersion}", shell.AppVersionLabel);
    }

    [Fact]
    public void AboutWindow_renders_offscreen_with_developer_and_license_cards()
    {
        int developerCards = 0;
        int licenseCards = 0;
        int pngBytes = 0;
        Exception? failure = null;

        var thread = new Thread(() =>
        {
            try
            {
                Loc.Current.Language = Loc.Turkish;
                var vm = new AboutViewModel("v0.7.2", openUri: _ => { }, copyText: _ => { });
                var window = new AboutWindow(vm);

                // Extract content so RenderTargetBitmap can rasterize the full layout offscreen.
                var content = (UIElement)window.Content;
                window.Content = null;

                var host = new Border
                {
                    Width = 510,
                    Background = window.Background,
                    DataContext = window.DataContext,
                    Resources = window.Resources,
                    Child = content,
                };

                host.Measure(new Size(510, double.PositiveInfinity));
                double height = Math.Ceiling(host.DesiredSize.Height);
                host.Arrange(new Rect(0, 0, 510, height));
                host.UpdateLayout();

                developerCards = Descendants<FrameworkElement>(host)
                    .Count(e => string.Equals(e.Tag as string, "about-developer-card", StringComparison.Ordinal));
                licenseCards = Descendants<FrameworkElement>(host)
                    .Count(e => string.Equals(e.Tag as string, "about-license-card", StringComparison.Ordinal));

                var renderedTexts = Descendants<TextBlock>(host)
                    .Select(tb => tb.Text)
                    .Where(t => !string.IsNullOrEmpty(t))
                    .ToHashSet(StringComparer.Ordinal);
                Assert.Contains("Argent", renderedTexts);
                Assert.Contains("v0.7.2", renderedTexts);
                Assert.Contains("Berke Altay", renderedTexts);
                Assert.Contains("MIT License · Copyright (c) 2026 Berke Altay", renderedTexts);

                var renderedButtons = Descendants<Button>(host)
                    .Select(b => b.Content as string)
                    .Where(t => !string.IsNullOrEmpty(t))
                    .ToHashSet(StringComparer.Ordinal);
                Assert.Contains("linkedin.com/in/berke-altay", renderedButtons);
                Assert.Contains("alltayberke@gmail.com", renderedButtons);
                Assert.Contains("github.com/TankTopGorilla/Argent", renderedButtons);

                var bitmap = new RenderTargetBitmap(510, (int)height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(host);

                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var ms = new MemoryStream();
                encoder.Save(ms);
                pngBytes = (int)ms.Length;
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                Loc.Current.Language = Loc.English;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(failure);
        Assert.Equal(1, developerCards);
        Assert.Equal(1, licenseCards);
        Assert.True(pngBytes > 2048, $"AboutWindow render produced only {pngBytes} bytes");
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
