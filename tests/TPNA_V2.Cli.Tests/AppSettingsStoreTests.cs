using TPNA_V2.Application;

namespace TPNA_V2.Cli.Tests;

public class AppSettingsStoreTests
{
    private static string NewTempDirectory() =>
        Path.Combine(Path.GetTempPath(), "tpna-settings-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Settings_survive_a_round_trip_and_the_file_is_created_with_its_directory()
    {
        string directory = NewTempDirectory();
        string path = Path.Combine(directory, "settings.json");
        var settings = new AppSettings(
            PartsDirectory: @"C:\parts",
            CuttingListPath: @"C:\parts\list.csv",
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
}
