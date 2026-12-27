using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Argent.Domain;
using Argent.Domain.Toolpath;

namespace Argent.Application;

/// <summary>
/// One remembered run: when it started, which parts folder it read and how many stock bars the plan
/// needed. The stock count is only known once nesting has run, so the entry is appended on
/// completion.
/// </summary>
/// <remarks>
/// The parts-folder half of this record used to name a part-table file as well. That file is no
/// longer an input, so the pair collapsed into the one path a job is actually defined by.
/// </remarks>
public sealed record RecentJob(
    DateTimeOffset Timestamp,
    string PartsDirectory,
    int StockCount,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    JobDocument? Job = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? SnapshotId = null);

/// <summary>
/// The last run's settings, as a host UI remembers them between sessions. Defaults match the CLI
/// defaults so a first launch with no settings file behaves like an unflagged run. The recent-job
/// history lives in the same record, so one file carries both.
///
/// <para><see cref="StockBatches"/> is the rack the run plans against, and <see cref="StockLengthMm"/>
/// stays the single-length shorthand for a machine that has not declared one: an empty
/// <see cref="StockBatches"/> means "unlimited supply of <see cref="StockLengthMm"/>", which is the
/// behaviour every settings file written before the rack existed already has. Both new members are
/// optional and last, so those files load unchanged and an older build reads back exactly what it
/// wrote (an empty rack is not serialised at all).</para>
/// </summary>
public sealed record AppSettings(
    string PartsDirectory = "",
    string OutputDirectory = "",
    double StockLengthMm = 6000,
    double StartGapMm = 0,
    double InterPartGapMm = 3,
    double RightClampDeadzoneMm = 0,
    double KerfMm = 0,
    string Strategy = "best-fit",
    bool CommonCuts = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    ImmutableArray<StockBatch> StockBatches = default,
    double RemnantThresholdMm = 300,
    bool PreviewMesh = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    ImmutableArray<SavedPartEntry> SavedParts = default,
    int AssemblyMultiplier = 1,
    NestObjective Objective = NestObjective.MinimizeStocks,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    ImmutableArray<ProfileStockRack> ProfileStockRacks = default,
    CutAngleDisplayMode CutAngleDisplay = CutAngleDisplayMode.NormalVsAxis,
    string MaterialKey = "s235",
    double MaterialDensityKgPerM3 = 7850,
    MaterialPricingMode PricingMode = MaterialPricingMode.PerKg,
    double MaterialUnitPrice = 0,
    string CurrencySymbol = "$",
    string Language = "en",
    bool AllowUnlistedProfileFallback = true,
    double HeadTrimMm = 0,
    bool ClampTailRecovery = false,
    string ExportFormat = LaserExportOptions.FormatStepKey,
    string LaserPostProcessor = LaserExportOptions.PostGenericIsoKey,
    string LaserKinematics = LaserExportOptions.Kinematics4AxisKey,
    string LaserRotaryAxis = LaserExportOptions.RotaryAxisCKey,
    double LaserFeedRateMmPerMin = 3000.0,
    double LaserLeadInLengthMm = 2.0,
    double LaserLeadOutLengthMm = 1.0,
    int LaserPierceDelayMs = 200,
    double LaserZSafeMm = 30.0,
    double LaserMaxBevelAngleDeg = 45.0,
    bool LaserEmitToolpathJson = true)
{
    /// <summary>How many runs the history keeps; the oldest entries are the ones dropped.</summary>
    public const int MaxRecentJobs = 5;

    /// <summary>The last runs, oldest first.</summary>
    public RecentJob[] RecentJobs { get; init; } = Array.Empty<RecentJob>();

    public static string DirectoryPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Argent");

    /// <summary>Legacy settings directory used by pre-Argent (TPNA_V2) releases.</summary>
    public static string LegacyDirectoryPath =>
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
        && OutputDirectory == other.OutputDirectory
        && StockLengthMm.Equals(other.StockLengthMm)
        && StartGapMm.Equals(other.StartGapMm)
        && InterPartGapMm.Equals(other.InterPartGapMm)
        && RightClampDeadzoneMm.Equals(other.RightClampDeadzoneMm)
        && KerfMm.Equals(other.KerfMm)
        && Strategy == other.Strategy
        && CommonCuts == other.CommonCuts
        && RemnantThresholdMm.Equals(other.RemnantThresholdMm)
        && PreviewMesh == other.PreviewMesh
        && AssemblyMultiplier == other.AssemblyMultiplier
        && Objective == other.Objective
        && CutAngleDisplay == other.CutAngleDisplay
        && MaterialKey == other.MaterialKey
        && MaterialDensityKgPerM3.Equals(other.MaterialDensityKgPerM3)
        && PricingMode == other.PricingMode
        && MaterialUnitPrice.Equals(other.MaterialUnitPrice)
        && CurrencySymbol == other.CurrencySymbol
        && Language == other.Language
        && AllowUnlistedProfileFallback == other.AllowUnlistedProfileFallback
        && HeadTrimMm.Equals(other.HeadTrimMm)
        && ClampTailRecovery == other.ClampTailRecovery
        && ExportFormat == other.ExportFormat
        && LaserPostProcessor == other.LaserPostProcessor
        && LaserKinematics == other.LaserKinematics
        && LaserRotaryAxis == other.LaserRotaryAxis
        && LaserFeedRateMmPerMin.Equals(other.LaserFeedRateMmPerMin)
        && LaserLeadInLengthMm.Equals(other.LaserLeadInLengthMm)
        && LaserLeadOutLengthMm.Equals(other.LaserLeadOutLengthMm)
        && LaserPierceDelayMs == other.LaserPierceDelayMs
        && LaserZSafeMm.Equals(other.LaserZSafeMm)
        && LaserMaxBevelAngleDeg.Equals(other.LaserMaxBevelAngleDeg)
        && LaserEmitToolpathJson == other.LaserEmitToolpathJson
        && StockBatches.AsSpan().SequenceEqual(other.StockBatches.AsSpan())
        && SavedParts.AsSpan().SequenceEqual(other.SavedParts.AsSpan())
        && ProfileStockRacks.AsSpan().SequenceEqual(other.ProfileStockRacks.AsSpan())
        && RecentJobs.AsSpan().SequenceEqual(other.RecentJobs);

    public override int GetHashCode()
    {
        int hash = HashCode.Combine(
            PartsDirectory, OutputDirectory, StockLengthMm, Strategy, CommonCuts, PreviewMesh, AssemblyMultiplier, Objective);
        hash = unchecked((hash * 31) + RemnantThresholdMm.GetHashCode());
        hash = unchecked((hash * 31) + HeadTrimMm.GetHashCode());
        hash = unchecked((hash * 31) + ClampTailRecovery.GetHashCode());
        hash = unchecked((hash * 31) + HashCode.Combine(
            CutAngleDisplay, MaterialKey, MaterialDensityKgPerM3, PricingMode, MaterialUnitPrice, CurrencySymbol, Language, AllowUnlistedProfileFallback));
        hash = unchecked((hash * 31) + HashCode.Combine(
            ExportFormat, LaserPostProcessor, LaserKinematics, LaserRotaryAxis,
            LaserFeedRateMmPerMin, LaserLeadInLengthMm, LaserLeadOutLengthMm, LaserPierceDelayMs));
        hash = unchecked((hash * 31) + HashCode.Combine(
            LaserZSafeMm, LaserMaxBevelAngleDeg, LaserEmitToolpathJson));
        foreach (StockBatch batch in StockBatches.IsDefaultOrEmpty ? ImmutableArray<StockBatch>.Empty : StockBatches)
        {
            hash = unchecked((hash * 31) + batch.GetHashCode());
        }

        foreach (SavedPartEntry part in SavedParts.IsDefaultOrEmpty ? ImmutableArray<SavedPartEntry>.Empty : SavedParts)
        {
            hash = unchecked((hash * 31) + part.GetHashCode());
        }

        foreach (ProfileStockRack rack in ProfileStockRacks.IsDefaultOrEmpty
                     ? ImmutableArray<ProfileStockRack>.Empty
                     : ProfileStockRacks)
        {
            hash = unchecked((hash * 31) + rack.GetHashCode());
        }

        return hash;
    }
}

/// <summary>
/// Reads and writes <see cref="AppSettings"/>. Settings are a convenience, never a precondition:
/// a missing, unreadable or corrupt file yields defaults and a failed save is swallowed, so a host
/// UI can always start.
/// </summary>
public static class AppSettingsStore
{
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Converters =
        {
            new StockBatchArrayConverter(),
            new SavedPartEntryArrayConverter(),
            new ProfileStockRackArrayConverter(),
            new NestObjectiveJsonConverter(),
            new CutAngleDisplayModeJsonConverter(),
            new MaterialPricingModeJsonConverter(),
        },
    };

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters =
        {
            new StockBatchArrayConverter(),
            new SavedPartEntryArrayConverter(),
            new ProfileStockRackArrayConverter(),
            new NestObjectiveJsonConverter(),
            new CutAngleDisplayModeJsonConverter(),
            new MaterialPricingModeJsonConverter(),
        },
    };

    public static AppSettings Load()
    {
        EnsureMigratedFromLegacy(AppSettings.DirectoryPath, AppSettings.LegacyDirectoryPath);
        return LoadFrom(AppSettings.FilePath);
    }

    public static void Save(AppSettings settings) => SaveTo(AppSettings.FilePath, settings);

    /// <summary>
    /// Non-destructive migration of legacy TPNA_V2 AppData files (<c>settings.json</c>,
    /// <c>remnants.json</c>, and <c>recent/*.json</c>) into the Argent AppData directory.
    /// Missing files are copied with <c>overwrite: false</c> even if <c>settings.json</c> already
    /// exists, so partial upgrades never leave legacy remnants or recent snapshots stranded.
    /// Any I/O error is swallowed so startup never fails.
    /// </summary>
    internal static void EnsureMigratedFromLegacy(string targetDirectory, string legacyDirectory)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(targetDirectory)
                || string.IsNullOrWhiteSpace(legacyDirectory)
                || string.Equals(targetDirectory, legacyDirectory, StringComparison.OrdinalIgnoreCase)
                || !Directory.Exists(legacyDirectory))
            {
                return;
            }

            string legacySettings = Path.Combine(legacyDirectory, "settings.json");
            string legacyRemnants = Path.Combine(legacyDirectory, "remnants.json");
            string legacyRecent = Path.Combine(legacyDirectory, "recent");

            if (!File.Exists(legacySettings) && !File.Exists(legacyRemnants) && !Directory.Exists(legacyRecent))
            {
                return;
            }

            Directory.CreateDirectory(targetDirectory);

            string targetSettings = Path.Combine(targetDirectory, "settings.json");
            if (File.Exists(legacySettings) && !File.Exists(targetSettings))
            {
                File.Copy(legacySettings, targetSettings, overwrite: false);
            }

            string targetRemnants = Path.Combine(targetDirectory, "remnants.json");
            if (File.Exists(legacyRemnants) && !File.Exists(targetRemnants))
            {
                File.Copy(legacyRemnants, targetRemnants, overwrite: false);
            }

            if (Directory.Exists(legacyRecent))
            {
                string targetRecent = Path.Combine(targetDirectory, "recent");
                Directory.CreateDirectory(targetRecent);
                foreach (string src in Directory.EnumerateFiles(legacyRecent, "*.json"))
                {
                    string dst = Path.Combine(targetRecent, Path.GetFileName(src));
                    if (!File.Exists(dst))
                    {
                        File.Copy(src, dst, overwrite: false);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            // Migration is a best-effort convenience; never block startup.
        }
    }

    internal static AppSettings LoadFrom(string path)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(path)
                && string.Equals(Path.GetFullPath(path), Path.GetFullPath(AppSettings.FilePath), StringComparison.OrdinalIgnoreCase))
            {
                EnsureMigratedFromLegacy(AppSettings.DirectoryPath, AppSettings.LegacyDirectoryPath);
            }

            if (!File.Exists(path))
                return new AppSettings();

            string json = File.ReadAllText(path);
            AppSettings settings =
                JsonSerializer.Deserialize<AppSettings>(json, ReadOptions) ?? new AppSettings();

            // A hand-edited or half-written file can name optional reference keys as null; normalize
            // them to safe defaults so callers can read without defensive null checks.
            if (settings.RecentJobs is null)
                settings = settings with { RecentJobs = Array.Empty<RecentJob>() };
            if (settings.MaterialKey is null)
                settings = settings with { MaterialKey = MaterialEstimator.DefaultMaterialKey };
            if (settings.CurrencySymbol is null)
                settings = settings with { CurrencySymbol = "$" };
            if (string.IsNullOrWhiteSpace(settings.Language))
                settings = settings with { Language = "en" };
            if (string.IsNullOrWhiteSpace(settings.ExportFormat))
                settings = settings with { ExportFormat = LaserExportOptions.FormatStepKey };
            if (string.IsNullOrWhiteSpace(settings.LaserPostProcessor))
                settings = settings with { LaserPostProcessor = LaserExportOptions.PostGenericIsoKey };
            if (string.IsNullOrWhiteSpace(settings.LaserKinematics))
                settings = settings with { LaserKinematics = LaserExportOptions.Kinematics4AxisKey };
            if (string.IsNullOrWhiteSpace(settings.LaserRotaryAxis))
                settings = settings with { LaserRotaryAxis = LaserExportOptions.RotaryAxisCKey };

            return settings;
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
            RecentJobSnapshotStore.Prune(path, settings.RecentJobs ?? Array.Empty<RecentJob>());
        }
        catch (Exception ex)
        {
            // Losing the remembered settings must never fail the run that produced them,
            // but emit a trace warning so diagnostics can see ACL/lock issues.
            System.Diagnostics.Trace.TraceWarning(
                "Argent: failed to save settings to '{0}': {1}: {2}",
                path, ex.GetType().Name, ex.Message);
        }
    }
}

/// <summary>
/// The settings file's view of the rack. Two jobs the built-in converter cannot do:
///
/// <para>Writing a <c>default</c> <see cref="ImmutableArray{T}"/> throws
/// (<c>IEnumerableDefaultConverter</c> enumerates the default array), and <see cref="AppSettingsStore"/>
/// swallows save failures — so without <see cref="Write"/> handling it, a settings file would silently
/// stop being written the moment the rack member existed.</para>
///
/// <para>Reading <c>"stockBatches": null</c> throws as well, which would reset the whole file to its
/// defaults over one hand-edited key; <see cref="Read"/> maps it to <c>default</c>, the legacy
/// single-length meaning, so the rest of the file survives.</para>
///
/// <para>This lives in Application on purpose: <see cref="StockBatch"/> is a domain type and must not
/// carry JSON attributes, and only the settings file needs this shape.</para>
/// </summary>
internal sealed class StockBatchArrayConverter : JsonConverter<ImmutableArray<StockBatch>>
{
    public override ImmutableArray<StockBatch> Read(
        ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
            return default;

        if (reader.TokenType != JsonTokenType.StartArray)
            throw new JsonException("stockBatches must be an array of { LengthMm, Count } objects");

        var batches = ImmutableArray.CreateBuilder<StockBatch>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (reader.TokenType == JsonTokenType.Null)
                continue;

            double lengthMm = 0;
            int count = int.MaxValue;
            bool countDeclared = false;

            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                string name = reader.GetString() ?? string.Empty;
                reader.Read();
                if (name.Equals("LengthMm", StringComparison.OrdinalIgnoreCase))
                {
                    lengthMm = reader.GetDouble();
                }
                else if (name.Equals("Count", StringComparison.OrdinalIgnoreCase))
                {
                    count = reader.GetInt32();
                    countDeclared = true;
                }
                else
                {
                    reader.Skip();
                }
            }

            // A row with no count is the unlimited shorthand, matching --stock-batch <length>.
            batches.Add(new StockBatch(lengthMm, countDeclared ? count : int.MaxValue));
        }

        return batches.ToImmutable();
    }

    public override void Write(
        Utf8JsonWriter writer, ImmutableArray<StockBatch> value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (StockBatch batch in value.IsDefault ? ImmutableArray<StockBatch>.Empty : value)
        {
            writer.WriteStartObject();
            writer.WriteNumber("LengthMm", batch.LengthMm);
            writer.WriteNumber("Count", batch.Count);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }
}

/// <summary>
/// Safe string/integer JSON converter for <see cref="NestObjective"/>. Writes the enum name and
/// reads either enum names, CLI kebab-case names (<c>minimize-stocks</c>, <c>max-remnant</c>),
/// integers (<c>0</c>, <c>1</c>), or <c>null</c> (defaulting to <see cref="NestObjective.MinimizeStocks"/>).
/// </summary>
internal sealed class NestObjectiveJsonConverter : JsonConverter<NestObjective>
{
    public static bool TryParse(string? raw, out NestObjective objective)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            objective = NestObjective.MinimizeStocks;
            return false;
        }

        switch (raw.Trim().ToLowerInvariant())
        {
            case "minimizestocks":
            case "minimize-stocks":
            case "min-stocks":
                objective = NestObjective.MinimizeStocks;
                return true;

            case "maximizelongestremnant":
            case "maximize-longest-remnant":
            case "max-remnant":
                objective = NestObjective.MaximizeLongestRemnant;
                return true;

            default:
                objective = NestObjective.MinimizeStocks;
                return false;
        }
    }

    public override NestObjective Read(
        ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
            return NestObjective.MinimizeStocks;

        if (reader.TokenType == JsonTokenType.String)
        {
            string? text = reader.GetString();
            if (TryParse(text, out NestObjective parsed))
                return parsed;

            throw new JsonException($"Unknown NestObjective value '{text}'.");
        }

        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int num))
        {
            if (num == (int)NestObjective.MinimizeStocks)
                return NestObjective.MinimizeStocks;
            if (num == (int)NestObjective.MaximizeLongestRemnant)
                return NestObjective.MaximizeLongestRemnant;

            throw new JsonException($"Unknown NestObjective numeric value {num}.");
        }

        throw new JsonException("NestObjective must be a string or integer.");
    }

    public override void Write(
        Utf8JsonWriter writer, NestObjective value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.ToString());
    }
}

/// <summary>
/// Safe string/integer/null JSON converter for <see cref="CutAngleDisplayMode"/>.
/// </summary>
internal sealed class CutAngleDisplayModeJsonConverter : JsonConverter<CutAngleDisplayMode>
{
    public static bool TryParse(string? raw, out CutAngleDisplayMode mode)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            mode = CutAngleDisplayMode.NormalVsAxis;
            return false;
        }

        switch (raw.Trim().ToLowerInvariant())
        {
            case "normalvsaxis":
            case "normal-vs-axis":
            case "normal":
                mode = CutAngleDisplayMode.NormalVsAxis;
                return true;

            case "sawsetting":
            case "saw-setting":
            case "saw":
                mode = CutAngleDisplayMode.SawSetting;
                return true;

            case "both":
                mode = CutAngleDisplayMode.Both;
                return true;

            default:
                mode = CutAngleDisplayMode.NormalVsAxis;
                return false;
        }
    }

    public override CutAngleDisplayMode Read(
        ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
            return CutAngleDisplayMode.NormalVsAxis;

        if (reader.TokenType == JsonTokenType.String)
        {
            string? text = reader.GetString();
            if (TryParse(text, out CutAngleDisplayMode parsed))
                return parsed;

            throw new JsonException($"Unknown CutAngleDisplayMode value '{text}'.");
        }

        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int num))
        {
            if (num is >= (int)CutAngleDisplayMode.NormalVsAxis and <= (int)CutAngleDisplayMode.Both)
                return (CutAngleDisplayMode)num;

            throw new JsonException($"Unknown CutAngleDisplayMode numeric value {num}.");
        }

        throw new JsonException("CutAngleDisplayMode must be a string or integer.");
    }

    public override void Write(
        Utf8JsonWriter writer, CutAngleDisplayMode value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.ToString());
    }
}

/// <summary>
/// Safe string/integer/null JSON converter for <see cref="MaterialPricingMode"/>.
/// </summary>
internal sealed class MaterialPricingModeJsonConverter : JsonConverter<MaterialPricingMode>
{
    public static bool TryParse(string? raw, out MaterialPricingMode mode)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            mode = MaterialPricingMode.PerKg;
            return false;
        }

        switch (raw.Trim().ToLowerInvariant())
        {
            case "perkg":
            case "per-kg":
            case "kg":
                mode = MaterialPricingMode.PerKg;
                return true;

            case "permeter":
            case "per-meter":
            case "per-m":
            case "meter":
            case "m":
                mode = MaterialPricingMode.PerMeter;
                return true;

            default:
                mode = MaterialPricingMode.PerKg;
                return false;
        }
    }

    public override MaterialPricingMode Read(
        ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
            return MaterialPricingMode.PerKg;

        if (reader.TokenType == JsonTokenType.String)
        {
            string? text = reader.GetString();
            if (TryParse(text, out MaterialPricingMode parsed))
                return parsed;

            throw new JsonException($"Unknown MaterialPricingMode value '{text}'.");
        }

        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int num))
        {
            if (num is >= (int)MaterialPricingMode.PerKg and <= (int)MaterialPricingMode.PerMeter)
                return (MaterialPricingMode)num;

            throw new JsonException($"Unknown MaterialPricingMode numeric value {num}.");
        }

        throw new JsonException("MaterialPricingMode must be a string or integer.");
    }

    public override void Write(
        Utf8JsonWriter writer, MaterialPricingMode value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.ToString());
    }
}
