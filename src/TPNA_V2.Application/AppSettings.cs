using System.Text.Json;

namespace TPNA_V2.Application;

/// <summary>
/// The last run's settings, as a host UI remembers them between sessions. Defaults match the CLI
/// defaults so a first launch with no settings file behaves like an unflagged run.
/// </summary>
public sealed record AppSettings(
    string PartsDirectory = "",
    string CuttingListPath = "",
    string OutputDirectory = "",
    double StockLengthMm = 6000,
    double StartGapMm = 0,
    double InterPartGapMm = 3,
    double RightClampDeadzoneMm = 0,
    double KerfMm = 0,
    string Strategy = "best-fit",
    bool CommonCuts = false)
{
    public static string DirectoryPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TPNA_V2");

    public static string FilePath => Path.Combine(DirectoryPath, "settings.json");
}

/// <summary>
/// Reads and writes <see cref="AppSettings"/>. Settings are a convenience, never a precondition:
/// a missing, unreadable or corrupt file yields defaults and a failed save is swallowed, so a host
/// UI can always start.
/// </summary>
public static class AppSettingsStore
{
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    private static readonly JsonSerializerOptions ReadOptions = new() { PropertyNameCaseInsensitive = true };

    public static AppSettings Load() => LoadFrom(AppSettings.FilePath);

    public static void Save(AppSettings settings) => SaveTo(AppSettings.FilePath, settings);

    internal static AppSettings LoadFrom(string path)
    {
        try
        {
            if (!File.Exists(path))
                return new AppSettings();

            string json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<AppSettings>(json, ReadOptions) ?? new AppSettings();
        }
        catch (Exception)
        {
            // Corrupt JSON, a half-written file, an ACL denial: defaults keep the UI usable.
            return new AppSettings();
        }
    }

    internal static void SaveTo(string path, AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        try
        {
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            File.WriteAllText(path, JsonSerializer.Serialize(settings, WriteOptions));
        }
        catch (Exception)
        {
            // Losing the remembered settings must never fail the run that produced them.
        }
    }
}
