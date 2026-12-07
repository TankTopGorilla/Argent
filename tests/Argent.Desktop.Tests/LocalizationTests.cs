using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Argent.Application;
using Argent.Desktop.Localization;
using Argent.Desktop.ViewModels;
using Argent.Recognition.Isolation.Export;

namespace Argent.Desktop.Tests;

[Collection("WpfSta")]
public sealed class LocalizationTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "argent-desktop-loc-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Every_loc_key_has_non_empty_english_and_turkish_translations()
    {
        string[] keys = Loc.Current.AllKeys.ToArray();
        Assert.NotEmpty(keys);

        foreach (string key in keys)
        {
            Assert.True(Loc.Current.TryGet(key, Loc.English, out string en), $"Missing EN translation for '{key}'");
            Assert.True(Loc.Current.TryGet(key, Loc.Turkish, out string tr), $"Missing TR translation for '{key}'");
            Assert.False(string.IsNullOrWhiteSpace(en), $"Empty EN translation for '{key}'");
            Assert.False(string.IsNullOrWhiteSpace(tr), $"Empty TR translation for '{key}'");
        }
    }

    [Fact]
    public void Loc_indexer_notifies_property_changed_when_language_flips()
    {
        try
        {
            Loc.Current.Language = Loc.English;
            Assert.Equal("Setup", Loc.Current["Nav.Setup"]);
            Assert.Equal("Job setup", Loc.Current["Setup.Title"]);

            bool indexerNotified = false;
            Loc.Current.PropertyChanged += Handler;
            try
            {
                Loc.Current.Language = Loc.Turkish;
            }
            finally
            {
                Loc.Current.PropertyChanged -= Handler;
            }

            Assert.True(indexerNotified);
            Assert.Equal("Kurulum", Loc.Current["Nav.Setup"]);
            Assert.Equal("İş Kurulumu", Loc.Current["Setup.Title"]);
            Assert.Equal("Malzeme ve Satın Alma Özeti", Loc.Current["Results.MaterialSummary"]);
            Assert.Equal("Montaj Böl…", Loc.Current["Import.SplitAssembly"]);

            void Handler(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
            {
                if (e.PropertyName == "Item[]")
                {
                    indexerNotified = true;
                }
            }
        }
        finally
        {
            Loc.Current.Language = Loc.English;
        }
    }

    [Fact]
    public void ToggleLanguageCommand_switches_en_tr_and_persists_to_AppSettings()
    {
        string settingsPath = Path.Combine(_directory, "settings.json");

        try
        {
            AppSettingsStore.SaveTo(settingsPath, new AppSettings(Language: "en"));

            var shell = new ShellViewModel(
                () => null,
                runner: (_, _, _) => throw new InvalidOperationException("unused"),
                settingsPath: settingsPath);

            Assert.Equal("en", shell.Language);
            Assert.Equal("en", Loc.Current.Language);

            Assert.True(shell.ToggleLanguageCommand.CanExecute(null));
            shell.ToggleLanguageCommand.Execute(null);

            Assert.Equal("tr", shell.Language);
            Assert.Equal("tr", Loc.Current.Language);
            Assert.Equal("Kurulum", Loc.Current["Nav.Setup"]);

            AppSettings savedTr = AppSettingsStore.LoadFrom(settingsPath);
            Assert.Equal("tr", savedTr.Language);

            // Toggling back returns to English and persists "en".
            shell.ToggleLanguageCommand.Execute(null);

            Assert.Equal("en", shell.Language);
            Assert.Equal("en", Loc.Current.Language);
            Assert.Equal("Setup", Loc.Current["Nav.Setup"]);

            AppSettings savedEn = AppSettingsStore.LoadFrom(settingsPath);
            Assert.Equal("en", savedEn.Language);
        }
        finally
        {
            Loc.Current.Language = Loc.English;
        }
    }

    [Fact]
    public void PartImportRowViewModel_surfaces_sanity_warnings_without_blocking_row()
    {
        var row = new PartImportRowViewModel(@"C:\parts\tiny.step", "tiny");
        var info = new PartRecognitionInfo(
            Succeeded: true,
            ProfileLabel: "SquareTube 40x40x4",
            LengthMm: 12.0,
            FailureReason: null,
            Warnings: ImmutableArray.Create(
                "Suspiciously short length (12 mm) — check if CAD file was exported in inches or metres."));

        row.ApplyRecognition(info);

        Assert.True(row.IsReady);
        Assert.False(row.IsFailed);
        Assert.True(row.HasWarning);
        Assert.Contains("Suspiciously short length (12 mm)", row.WarningMessage, StringComparison.Ordinal);

        // Snapshot round-trip preserves WarningMessage.
        var restored = PartImportRowViewModel.FromSnapshot(row.ToSnapshot());
        Assert.True(restored.HasWarning);
        Assert.Equal(row.WarningMessage, restored.WarningMessage);
    }

    [Fact]
    public void Live_language_switch_updates_active_view_models_and_preserves_selections()
    {
        try
        {
            Loc.Current.Language = Loc.English;
            PrototypeResult result = ResultsFixture.Create();

            var resultsVm = new ResultsViewModel(result);
            var previewVm = new PreviewViewModel(
                () => PreviewMeshLoad.Ok(PreviewMeshSynthetic.CreateMesh()),
                PreviewMeshSynthetic.CreateResult);
            previewVm.Refresh();
            var setupVm = new SetupViewModel(
                () => null,
                new AppSettings(RightClampDeadzoneMm: 0, ClampTailRecovery: true),
                remnantsStorePath: Path.Combine(_directory, "remnants.json"));
            var exportVm = new ExportViewModel(
                (_, _) => throw new InvalidOperationException("unused"),
                @"C:\out",
                result);
            exportVm.SelectedFrameConvention = Argent.Recognition.Isolation.Export.ExportProtocol.FramePlusZStart;

            Assert.Equal("Utilization", resultsVm.Summary.Single(c => c.Label == "Utilization").Label);
            Assert.Contains("Stock 1", previewVm.Headline);
            Assert.Equal("Minimize bars used", setupVm.ObjectiveOptions[0].DisplayName);
            Assert.Contains("250 mm", setupVm.ClampTailHint);

            // Switch live to Turkish.
            Loc.Current.Language = Loc.Turkish;

            Assert.Contains(resultsVm.Summary, c => c.Label == "Verimlilik");
            Assert.Contains("stok boyuna", resultsVm.Headline);
            Assert.Equal("Eksen normali (0° = düz)", resultsVm.AngleDisplayOptions[0].DisplayName);
            Assert.Contains("Stok 1", previewVm.Headline);
            Assert.Contains("üçgen", previewVm.Detail);
            Assert.Equal("En az boy sayısı", setupVm.ObjectiveOptions[0].DisplayName);
            Assert.Contains("klemp", setupVm.ClampTailHint, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("Dikey CAM (+Z ekseni, orijin başta)", exportVm.FrameConventionOptions[2].DisplayName);
            Assert.Equal(Argent.Recognition.Isolation.Export.ExportProtocol.FramePlusZStart, exportVm.SelectedFrameConvention);
            Assert.Contains("dışa aktarım", exportVm.IdleText, StringComparison.OrdinalIgnoreCase);

            // Switch back to English and verify restoration.
            Loc.Current.Language = Loc.English;

            Assert.Contains(resultsVm.Summary, c => c.Label == "Utilization");
            Assert.Contains("Stock 1", previewVm.Headline);
            Assert.Equal("Minimize bars used", setupVm.ObjectiveOptions[0].DisplayName);
            Assert.Equal(Argent.Recognition.Isolation.Export.ExportProtocol.FramePlusZStart, exportVm.SelectedFrameConvention);
        }
        finally
        {
            Loc.Current.Language = Loc.English;
        }
    }

    public void Dispose()
    {
        Loc.Current.Language = Loc.English;
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
