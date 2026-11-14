using System.Text.Json;

namespace TPNA_V2.Application;

/// <summary>
/// One remembered run: when it started, what it read and how many stock bars the plan needed.
/// The stock count is only known once nesting has run, so the entry is appended on completion.
/// </summary>
public sealed record RecentJob(
    DateTimeOffset Timestamp,
    string PartsDirectory,
    string CuttingListPath,
    int StockCount);

/// <summary>
/// The last run's settings, as a host UI remembers them between sessions. Defaults match the CLI
/// defaults so a first launch with no settings file behaves like an unflagged run. The recent-job
/// history lives in the same record, so one file carries both.
///
/// <para>TODO(gap-3): a run can plan against a multi-length rack with finite counts
/// (<c>--stock-batch</c>, <see cref="TPNA_V2.Domain.JobSettings.Inventory"/>), but this record still remembers a
/// single <see cref="StockLengthMm"/>. Adding a <c>StockBatch[]</c> member here is the remaining
/// settings/UI work named in .hermes/plans/briefs/gap-3.md; it is deliberately deferred so the old
/// settings file keeps loading unchanged.</para>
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
    /// <summary>How many runs the history keeps; the oldest entries are the ones dropped.</summary>
    public const int MaxRecentJobs = 5;

    /// <summary>The last runs, oldest first.</summary>
    public RecentJob[] RecentJobs { get; init; } = Array.Empty<RecentJob>();

    public static string DirectoryPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TPNA_V2");

    public static string FilePath => Path.Combine(DirectoryPath, "settings.json");

    /// <summary>
    /// The same settings with <paramref name="job"/> as the newest run. The list never grows past
    /// <see cref="MaxRecentJobs"/>: the oldest entries are trimmed first.
    /// </summary>
    public AppSettings WithRecentJob(RecentJob job)
    {
        ArgumentNullException.ThrowIfNull(job);

        RecentJob[] trimmed = RecentJobs
            .Append(job)
            .Skip(Math.Max(0, RecentJobs.Length + 1 - MaxRecentJobs))
            .ToArray();

        return this with { RecentJobs = trimmed };
    }

    /// <summary>
    /// Value equality including the history. A record compares an array member by reference, so
    /// without this two settings loaded from the same file would compare unequal.
    /// </summary>
    public bool Equals(AppSettings? other) =>
        other is not null
        && PartsDirectory == other.PartsDirectory
        && CuttingListPath == other.CuttingListPath
        && OutputDirectory == other.OutputDirectory
        && StockLengthMm.Equals(other.StockLengthMm)
        && StartGapMm.Equals(other.StartGapMm)
        && InterPartGapMm.Equals(other.InterPartGapMm)
        && RightClampDeadzoneMm.Equals(other.RightClampDeadzoneMm)
        && KerfMm.Equals(other.KerfMm)
        && Strategy == other.Strategy
        && CommonCuts == other.CommonCuts
        && RecentJobs.AsSpan().SequenceEqual(other.RecentJobs);

    public override int GetHashCode() =>
        HashCode.Combine(PartsDirectory, CuttingListPath, OutputDirectory, StockLengthMm, Strategy, CommonCuts);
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
            AppSettings settings =
                JsonSerializer.Deserialize<AppSettings>(json, ReadOptions) ?? new AppSettings();

            // A hand-edited or half-written file can name the history as null; treat it as empty
            // so callers can append without a null check of their own.
            return settings.RecentJobs is null
                ? settings with { RecentJobs = Array.Empty<RecentJob>() }
                : settings;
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
