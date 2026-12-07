using System.Collections.Immutable;
using Argent.Application;
using Argent.Domain;

namespace Argent.Cli.Tests;

public class AppSettingsStoreTests
{
    private static string NewTempDirectory() =>
        Path.Combine(Path.GetTempPath(), "argent-settings-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Settings_survive_a_round_trip_and_the_file_is_created_with_its_directory()
    {
        string directory = NewTempDirectory();
        string path = Path.Combine(directory, "settings.json");
        var settings = new AppSettings(
            PartsDirectory: @"C:\parts",
            OutputDirectory: @"C:\out",
            StockLengthMm: 6500,
            StartGapMm: 12,
            InterPartGapMm: 4.5,
            RightClampDeadzoneMm: 7,
            KerfMm: 1.5,
            Strategy: "ffd",
            CommonCuts: true);

        try
        {
            AppSettingsStore.SaveTo(path, settings);

            Assert.True(File.Exists(path));
            Assert.Equal(settings, AppSettingsStore.LoadFrom(path));
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void A_missing_file_reads_as_defaults()
    {
        string directory = NewTempDirectory();
        string path = Path.Combine(directory, "settings.json");

        try
        {
            Assert.Equal(new AppSettings(), AppSettingsStore.LoadFrom(path));
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Corrupt_json_reads_as_defaults_instead_of_throwing()
    {
        string directory = NewTempDirectory();
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "settings.json");

        try
        {
            File.WriteAllText(path, "{ \"stockLengthMm\": \"not a number\", ");

            Assert.Equal(new AppSettings(), AppSettingsStore.LoadFrom(path));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// The file an existing installation already has on disk: every key it could have written before the
    /// rack existed, and no <c>stockBatches</c>. It must load as the one-unlimited-length job it was.
    ///
    /// <para><c>PartTablePath</c> is a key this build no longer has, kept on purpose: a settings file
    /// written by an older installation must still load, and the loader ignores members it does not
    /// know rather than resetting the whole file to defaults.</para>
    /// </summary>
    private const string LegacySettingsJson = """
        {
          "PartsDirectory": "C:\\parts",
          "PartTablePath": "C:\\parts\\listing.csv",
          "OutputDirectory": "C:\\out",
          "StockLengthMm": 6500,
          "StartGapMm": 12,
          "InterPartGapMm": 4.5,
          "RightClampDeadzoneMm": 7,
          "KerfMm": 1.5,
          "Strategy": "ffd",
          "CommonCuts": true,
          "RecentJobs": []
        }
        """;

    [Fact]
    public void An_old_settings_file_without_a_stock_batches_key_loads_with_an_empty_rack()
    {
        string directory = NewTempDirectory();
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "settings.json");

        try
        {
            File.WriteAllText(path, LegacySettingsJson);

            AppSettings loaded = AppSettingsStore.LoadFrom(path);

            Assert.Equal(6500, loaded.StockLengthMm);
            Assert.Equal(1.5, loaded.KerfMm);
            Assert.Equal("ffd", loaded.Strategy);
            Assert.True(loaded.CommonCuts);
            Assert.True(loaded.StockBatches.IsDefaultOrEmpty);
            Assert.Equal(300, loaded.RemnantThresholdMm);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void A_rack_round_trips_through_the_settings_file()
    {
        string directory = NewTempDirectory();
        string path = Path.Combine(directory, "settings.json");
        var settings = new AppSettings(
            PartsDirectory: @"C:\parts",
            StockLengthMm: 12000,
            StockBatches: ImmutableArray.Create(new StockBatch(6000, 3), new StockBatch(12000, 1)),
            RemnantThresholdMm: 450);

        try
        {
            AppSettingsStore.SaveTo(path, settings);
            AppSettings loaded = AppSettingsStore.LoadFrom(path);

            Assert.Equal(2, loaded.StockBatches.Length);
            Assert.Equal(new StockBatch(6000, 3), loaded.StockBatches[0]);
            Assert.Equal(new StockBatch(12000, 1), loaded.StockBatches[1]);
            Assert.Equal(450, loaded.RemnantThresholdMm);
            Assert.Equal(settings, loaded);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// The rack stays out of the file when it is the legacy single length: an older build of the app must
    /// read back exactly the file it wrote, and a user who never opens the rack must not gain a key.
    /// </summary>
    [Fact]
    public void A_legacy_settings_file_is_rewritten_without_a_stock_batches_key()
    {
        string directory = NewTempDirectory();
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "settings.json");

        try
        {
            File.WriteAllText(path, LegacySettingsJson);

            AppSettingsStore.SaveTo(path, AppSettingsStore.LoadFrom(path));

            string rewritten = File.ReadAllText(path);

            // Prove a save actually happened before reading the absence of the rack key as a property
            // of the writer: RemnantThresholdMm is a new key this build writes on every save, and the
            // legacy file it replaced did not contain it.
            Assert.Contains("\"RemnantThresholdMm\": 300", rewritten, StringComparison.Ordinal);
            Assert.DoesNotContain("StockBatches", rewritten, StringComparison.OrdinalIgnoreCase);

            AppSettings reloaded = AppSettingsStore.LoadFrom(path);
            Assert.True(reloaded.StockBatches.IsDefaultOrEmpty);
            Assert.Equal(6500, reloaded.StockLengthMm);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// The record carries a hand-written value equality (because a record compares an array member by
    /// reference). The rack and the remnant minimum must take part in it, or two settings the operator
    /// cannot tell apart compare unequal — and <c>Assert.Equal(saved, loaded)</c> stops meaning
    /// "the file round-tripped".
    /// </summary>
    [Fact]
    public void Two_settings_that_differ_only_in_the_rack_are_not_equal()
    {
        var three = new AppSettings(
            PartsDirectory: @"C:\parts",
            StockBatches: ImmutableArray.Create(new StockBatch(6000, 3)));
        var four = new AppSettings(
            PartsDirectory: @"C:\parts",
            StockBatches: ImmutableArray.Create(new StockBatch(6000, 4)));
        var sameAsThree = new AppSettings(
            PartsDirectory: @"C:\parts",
            StockBatches: ImmutableArray.Create(new StockBatch(6000, 3)));

        Assert.NotEqual(three, four);
        Assert.Equal(three, sameAsThree);
        Assert.Equal(three.GetHashCode(), sameAsThree.GetHashCode());

        Assert.NotEqual(
            new AppSettings(PartsDirectory: @"C:\parts", RemnantThresholdMm: 300),
            new AppSettings(PartsDirectory: @"C:\parts", RemnantThresholdMm: 450));
    }

    /// <summary>
    /// A hand-edited file can name the rack as null. The other settings in that file must survive: the
    /// whole file must not reset to defaults over a null array.
    /// </summary>
    [Fact]
    public void A_null_stock_batches_key_reads_as_the_legacy_default()
    {
        string directory = NewTempDirectory();
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "settings.json");

        try
        {
            File.WriteAllText(path, """{ "stockLengthMm": 7000, "stockBatches": null }""");

            AppSettings loaded = AppSettingsStore.LoadFrom(path);

            Assert.Equal(7000, loaded.StockLengthMm);
            Assert.True(loaded.StockBatches.IsDefaultOrEmpty);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Saved_parts_and_assembly_multiplier_round_trip_through_settings_file()
    {
        string directory = NewTempDirectory();
        string path = Path.Combine(directory, "settings.json");
        var settings = new AppSettings(
            PartsDirectory: @"C:\parts",
            OutputDirectory: @"C:\out",
            SavedParts: ImmutableArray.Create(
                new SavedPartEntry(@"C:\parts\TubeA.step", 4),
                new SavedPartEntry(@"C:\parts\TubeB.stp", 2)),
            AssemblyMultiplier: 3);

        try
        {
            AppSettingsStore.SaveTo(path, settings);
            AppSettings loaded = AppSettingsStore.LoadFrom(path);

            Assert.Equal(2, loaded.SavedParts.Length);
            Assert.Equal(new SavedPartEntry(@"C:\parts\TubeA.step", 4), loaded.SavedParts[0]);
            Assert.Equal(new SavedPartEntry(@"C:\parts\TubeB.stp", 2), loaded.SavedParts[1]);
            Assert.Equal(3, loaded.AssemblyMultiplier);
            Assert.Equal(settings, loaded);
            Assert.Equal(settings.GetHashCode(), loaded.GetHashCode());
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Default_saved_parts_is_omitted_on_save_and_null_saved_parts_reads_as_default()
    {
        string directory = NewTempDirectory();
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "settings.json");

        try
        {
            var settingsWithoutParts = new AppSettings(PartsDirectory: @"C:\parts", StockLengthMm: 6500);
            AppSettingsStore.SaveTo(path, settingsWithoutParts);

            string json = File.ReadAllText(path);
            Assert.DoesNotContain("SavedParts", json, StringComparison.OrdinalIgnoreCase);

            AppSettings reloaded = AppSettingsStore.LoadFrom(path);
            Assert.True(reloaded.SavedParts.IsDefaultOrEmpty);
            Assert.Equal(1, reloaded.AssemblyMultiplier);
            Assert.Equal(settingsWithoutParts, reloaded);

            File.WriteAllText(path, """{ "stockLengthMm": 7200, "savedParts": null, "assemblyMultiplier": 2 }""");
            AppSettings fromNull = AppSettingsStore.LoadFrom(path);
            Assert.Equal(7200, fromNull.StockLengthMm);
            Assert.True(fromNull.SavedParts.IsDefaultOrEmpty);
            Assert.Equal(2, fromNull.AssemblyMultiplier);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Two_settings_that_differ_in_saved_parts_or_multiplier_are_not_equal()
    {
        var a = new AppSettings(
            SavedParts: ImmutableArray.Create(new SavedPartEntry(@"C:\parts\A.step", 2)),
            AssemblyMultiplier: 1);
        var b = new AppSettings(
            SavedParts: ImmutableArray.Create(new SavedPartEntry(@"C:\parts\A.step", 3)),
            AssemblyMultiplier: 1);
        var c = new AppSettings(
            SavedParts: ImmutableArray.Create(new SavedPartEntry(@"C:\parts\A.step", 2)),
            AssemblyMultiplier: 2);
        var sameAsA = new AppSettings(
            SavedParts: ImmutableArray.Create(new SavedPartEntry(@"C:\parts\A.step", 2)),
            AssemblyMultiplier: 1);

        Assert.NotEqual(a, b);
        Assert.NotEqual(a, c);
        Assert.Equal(a, sameAsA);
        Assert.Equal(a.GetHashCode(), sameAsA.GetHashCode());
    }

    [Fact]
    public void Objective_and_profile_stock_racks_round_trip_through_settings_file()
    {
        string directory = NewTempDirectory();
        string path = Path.Combine(directory, "settings.json");
        var settings = new AppSettings(
            PartsDirectory: @"C:\parts",
            Strategy: "auto",
            Objective: NestObjective.MaximizeLongestRemnant,
            ProfileStockRacks: ImmutableArray.Create(
                new ProfileStockRack(
                    "Square 50x50x3",
                    ImmutableArray.Create(new StockBatch(3000, 4), new StockBatch(6000, int.MaxValue))),
                new ProfileStockRack(
                    "Pipe 60x3",
                    ImmutableArray.Create(new StockBatch(12000, 2)))));

        try
        {
            AppSettingsStore.SaveTo(path, settings);
            AppSettings loaded = AppSettingsStore.LoadFrom(path);

            Assert.Equal(NestObjective.MaximizeLongestRemnant, loaded.Objective);
            Assert.Equal(2, loaded.ProfileStockRacks.Length);
            Assert.Equal(settings, loaded);
            Assert.Equal(settings.GetHashCode(), loaded.GetHashCode());

            // Default ProfileStockRacks is omitted on write; null on read maps safely to default.
            var minimal = new AppSettings(PartsDirectory: @"C:\parts");
            AppSettingsStore.SaveTo(path, minimal);
            string json = File.ReadAllText(path);
            Assert.DoesNotContain("ProfileStockRacks", json, StringComparison.OrdinalIgnoreCase);

            File.WriteAllText(path, """{ "stockLengthMm": 6500, "objective": "max-remnant", "profileStockRacks": null }""");
            AppSettings fromHandEdited = AppSettingsStore.LoadFrom(path);
            Assert.Equal(6500, fromHandEdited.StockLengthMm);
            Assert.Equal(NestObjective.MaximizeLongestRemnant, fromHandEdited.Objective);
            Assert.True(fromHandEdited.ProfileStockRacks.IsDefaultOrEmpty);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void HeadTrimMm_round_trips_participates_in_equality_and_defaults_to_zero_for_legacy_files()
    {
        string directory = NewTempDirectory();
        string path = Path.Combine(directory, "settings.json");
        try
        {
            var withHeadTrim = new AppSettings(PartsDirectory: @"C:\parts", KerfMm: 2, HeadTrimMm: 15.5);
            var differentHeadTrim = new AppSettings(PartsDirectory: @"C:\parts", KerfMm: 2, HeadTrimMm: 20);
            Assert.NotEqual(withHeadTrim, differentHeadTrim);

            AppSettingsStore.SaveTo(path, withHeadTrim);
            AppSettings loaded = AppSettingsStore.LoadFrom(path);

            Assert.Equal(15.5, loaded.HeadTrimMm, 6);
            Assert.Equal(withHeadTrim, loaded);
            Assert.Equal(withHeadTrim.GetHashCode(), loaded.GetHashCode());

            // Legacy JSON without HeadTrimMm defaults to 0.
            File.WriteAllText(path, LegacySettingsJson);
            AppSettings legacy = AppSettingsStore.LoadFrom(path);
            Assert.Equal(0.0, legacy.HeadTrimMm);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Legacy_directory_migration_copies_settings_remnants_and_recent_snapshots_without_overwriting()
    {
        string root = NewTempDirectory();
        string legacyDir = Path.Combine(root, "TPNA_V2");
        string targetDir = Path.Combine(root, "Argent");

        try
        {
            Directory.CreateDirectory(Path.Combine(legacyDir, "recent"));
            var legacySettings = new AppSettings(PartsDirectory: @"C:\legacy-parts", StockLengthMm: 6500, ClampTailRecovery: true);
            AppSettingsStore.SaveTo(Path.Combine(legacyDir, "settings.json"), legacySettings);
            File.WriteAllText(Path.Combine(legacyDir, "remnants.json"), """{"version":1,"remnants":[]}""");
            File.WriteAllText(Path.Combine(legacyDir, "recent", "snap-1.json"), """{"id":"snap-1"}""");

            AppSettingsStore.EnsureMigratedFromLegacy(targetDir, legacyDir);

            Assert.True(File.Exists(Path.Combine(targetDir, "settings.json")));
            Assert.True(File.Exists(Path.Combine(targetDir, "remnants.json")));
            Assert.True(File.Exists(Path.Combine(targetDir, "recent", "snap-1.json")));
            AppSettings loaded = AppSettingsStore.LoadFrom(Path.Combine(targetDir, "settings.json"));
            Assert.Equal(@"C:\legacy-parts", loaded.PartsDirectory);
            Assert.Equal(6500, loaded.StockLengthMm);
            Assert.True(loaded.ClampTailRecovery);

            // Second call must never overwrite already-existing Argent settings, yet must still
            // copy any missing legacy remnants or recent snapshots left behind by a partial upgrade.
            var updatedSettings = loaded with { StockLengthMm = 9000 };
            AppSettingsStore.SaveTo(Path.Combine(targetDir, "settings.json"), updatedSettings);
            File.Delete(Path.Combine(targetDir, "remnants.json"));
            File.WriteAllText(Path.Combine(legacyDir, "recent", "snap-2.json"), """{"id":"snap-2"}""");

            AppSettingsStore.EnsureMigratedFromLegacy(targetDir, legacyDir);

            Assert.Equal(9000, AppSettingsStore.LoadFrom(Path.Combine(targetDir, "settings.json")).StockLengthMm);
            Assert.True(File.Exists(Path.Combine(targetDir, "remnants.json")));
            Assert.True(File.Exists(Path.Combine(targetDir, "recent", "snap-2.json")));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
}
