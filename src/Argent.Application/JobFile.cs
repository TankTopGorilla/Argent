using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Argent.Domain;

namespace Argent.Application;

/// <summary>
/// One persisted part selection: the CAD file path and its base quantity (before any assembly
/// multiplier is applied).
/// </summary>
public sealed record SavedPartEntry(string FilePath, int Quantity);

/// <summary>
/// A self-contained, portable Argent job definition (<c>*.argent</c>, also compatible with legacy <c>*.tpna</c> files) capturing the selected
/// parts, quantities, assembly multiplier, stock rack, kerf/gap geometry, and nesting options.
/// </summary>
public sealed record JobDocument(
    int Version = JobDocument.CurrentVersion,
    string PartsDirectory = "",
    string OutputDirectory = "",
    ImmutableArray<SavedPartEntry> Parts = default,
    int AssemblyMultiplier = 1,
    double StockLengthMm = 6000,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    ImmutableArray<StockBatch> StockBatches = default,
    double RemnantThresholdMm = 300,
    double StartGapMm = 0,
    double InterPartGapMm = 3,
    double RightClampDeadzoneMm = 0,
    double KerfMm = 0,
    string Strategy = "best-fit",
    bool CommonCuts = false,
    bool PreviewMesh = false,
    NestObjective Objective = NestObjective.MinimizeStocks,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    ImmutableArray<ProfileStockRack> ProfileStockRacks = default,
    string MaterialKey = MaterialEstimator.DefaultMaterialKey,
    bool AllowUnlistedProfileFallback = true,
    double HeadTrimMm = 0,
    bool ClampTailRecovery = false)
{
    /// <summary>The only schema version this build reads and writes.</summary>
    public const int CurrentVersion = 1;

    /// <summary>
    /// Value equality including <see cref="Parts"/> and <see cref="StockBatches"/> sequence
    /// contents (records compare <see cref="ImmutableArray{T}"/> by reference by default).
    /// </summary>
    public bool Equals(JobDocument? other) =>
        other is not null
        && Version == other.Version
        && PartsDirectory == other.PartsDirectory
        && OutputDirectory == other.OutputDirectory
        && Parts.AsSpan().SequenceEqual(other.Parts.AsSpan())
        && AssemblyMultiplier == other.AssemblyMultiplier
        && StockLengthMm.Equals(other.StockLengthMm)
        && StockBatches.AsSpan().SequenceEqual(other.StockBatches.AsSpan())
        && RemnantThresholdMm.Equals(other.RemnantThresholdMm)
        && StartGapMm.Equals(other.StartGapMm)
        && InterPartGapMm.Equals(other.InterPartGapMm)
        && RightClampDeadzoneMm.Equals(other.RightClampDeadzoneMm)
        && KerfMm.Equals(other.KerfMm)
        && Strategy == other.Strategy
        && CommonCuts == other.CommonCuts
        && PreviewMesh == other.PreviewMesh
        && Objective == other.Objective
        && ProfileStockRacks.AsSpan().SequenceEqual(other.ProfileStockRacks.AsSpan())
        && string.Equals(MaterialKey, other.MaterialKey, StringComparison.Ordinal)
        && AllowUnlistedProfileFallback == other.AllowUnlistedProfileFallback
        && HeadTrimMm.Equals(other.HeadTrimMm)
        && ClampTailRecovery == other.ClampTailRecovery;

    public override int GetHashCode()
    {
        int hash = HashCode.Combine(
            Version, PartsDirectory, OutputDirectory, AssemblyMultiplier,
            StockLengthMm, Strategy, CommonCuts, PreviewMesh);
        hash = unchecked((hash * 31) + Objective.GetHashCode());
        hash = unchecked((hash * 31) + StringComparer.Ordinal.GetHashCode(MaterialKey ?? string.Empty));
        hash = unchecked((hash * 31) + AllowUnlistedProfileFallback.GetHashCode());
        hash = unchecked((hash * 31) + RemnantThresholdMm.GetHashCode());
        hash = unchecked((hash * 31) + StartGapMm.GetHashCode());
        hash = unchecked((hash * 31) + InterPartGapMm.GetHashCode());
        hash = unchecked((hash * 31) + RightClampDeadzoneMm.GetHashCode());
        hash = unchecked((hash * 31) + KerfMm.GetHashCode());
        hash = unchecked((hash * 31) + HeadTrimMm.GetHashCode());
        hash = unchecked((hash * 31) + ClampTailRecovery.GetHashCode());

        foreach (SavedPartEntry part in Parts.IsDefaultOrEmpty ? ImmutableArray<SavedPartEntry>.Empty : Parts)
        {
            hash = unchecked((hash * 31) + part.GetHashCode());
        }

        foreach (StockBatch batch in StockBatches.IsDefaultOrEmpty ? ImmutableArray<StockBatch>.Empty : StockBatches)
        {
            hash = unchecked((hash * 31) + batch.GetHashCode());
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
/// Persists and reloads <see cref="JobDocument"/> files. Writes are atomic (temp file in the same
/// directory + replace move, UTF-8 without BOM, indented JSON). Loads fail closed with
/// <see cref="FileNotFoundException"/> or <see cref="InvalidDataException"/>.
/// </summary>
public static class JobFileStore
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Converters =
        {
            new StockBatchArrayConverter(),
            new SavedPartEntryArrayConverter(),
            new ProfileStockRackArrayConverter(),
            new NestObjectiveJsonConverter(),
        },
    };

    /// <summary>
    /// Atomically writes <paramref name="document"/> to <paramref name="path"/> as indented UTF-8
    /// JSON without BOM.
    /// </summary>
    public static void Save(string path, JobDocument document)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(document);

        string fullPath = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        string json = JsonSerializer.Serialize(document, WriteOptions);
        string tempPath = Path.Combine(
            string.IsNullOrEmpty(directory) ? "." : directory,
            $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            File.WriteAllText(tempPath, json, Utf8NoBom);
            File.Move(tempPath, fullPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch
            {
                // Best-effort cleanup of temp artifact.
            }

            throw;
        }
    }

    /// <summary>
    /// Reads and validates a job file from <paramref name="path"/>.
    /// </summary>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="InvalidDataException">
    /// The file is not valid JSON, declares an unsupported version, or contains invalid quantities
    /// or numeric settings.
    /// </exception>
    public static JobDocument Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        string fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"Job file not found: {fullPath}", fullPath);

        string text = File.ReadAllText(fullPath);
        JsonDocument jsonDoc;
        try
        {
            jsonDoc = JsonDocument.Parse(text);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(
                $"Job file '{fullPath}' is not valid JSON: {ex.Message}", ex);
        }

        using (jsonDoc)
        {
            JsonElement root = jsonDoc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException(
                    $"Job file '{fullPath}' must contain a JSON object (found {root.ValueKind}).");
            }

            int version = ReadRequiredInt(root, "version", fullPath);
            if (version != JobDocument.CurrentVersion)
            {
                throw new InvalidDataException(FormattableString.Invariant(
                    $"Unsupported job file version {version} in '{fullPath}'; expected version {JobDocument.CurrentVersion}."));
            }

            string partsDirectory = ReadOptionalString(root, "partsDirectory", defaultValue: "");
            string outputDirectory = ReadOptionalString(root, "outputDirectory", defaultValue: "");
            ImmutableArray<SavedPartEntry> parts = ReadParts(root);

            int assemblyMultiplier = ReadOptionalInt(root, "assemblyMultiplier", defaultValue: 1);
            if (assemblyMultiplier < 1)
            {
                throw new InvalidDataException(FormattableString.Invariant(
                    $"'assemblyMultiplier' must be at least 1 (got {assemblyMultiplier})."));
            }

            double stockLengthMm = ReadOptionalDouble(root, "stockLengthMm", defaultValue: 6000);
            if (!double.IsFinite(stockLengthMm) || stockLengthMm <= 0)
            {
                throw new InvalidDataException(FormattableString.Invariant(
                    $"'stockLengthMm' must be finite and positive (got {stockLengthMm})."));
            }

            ImmutableArray<StockBatch> stockBatches = ReadStockBatches(root);
            double remnantThresholdMm = ReadNonNegativeDouble(root, "remnantThresholdMm", defaultValue: 300);
            double startGapMm = ReadNonNegativeDouble(root, "startGapMm", defaultValue: 0);
            double interPartGapMm = ReadNonNegativeDouble(root, "interPartGapMm", defaultValue: 3);
            double rightClampDeadzoneMm = ReadNonNegativeDouble(root, "rightClampDeadzoneMm", defaultValue: 0);
            double kerfMm = ReadNonNegativeDouble(root, "kerfMm", defaultValue: 0);
            double headTrimMm = ReadNonNegativeDouble(root, "headTrimMm", defaultValue: 0);

            string strategy = ReadOptionalString(root, "strategy", defaultValue: "best-fit");
            if (string.IsNullOrWhiteSpace(strategy))
                throw new InvalidDataException("'strategy' must not be empty.");

            bool commonCuts = ReadOptionalBool(root, "commonCuts", defaultValue: false);
            bool previewMesh = ReadOptionalBool(root, "previewMesh", defaultValue: false);
            NestObjective objective = ReadOptionalObjective(root, "objective", NestObjective.MinimizeStocks);
            ImmutableArray<ProfileStockRack> profileStockRacks = ReadProfileStockRacks(root);
            string materialKey = ReadOptionalString(root, "materialKey", defaultValue: MaterialEstimator.DefaultMaterialKey);
            if (string.IsNullOrWhiteSpace(materialKey))
                materialKey = MaterialEstimator.DefaultMaterialKey;
            bool allowUnlistedProfileFallback = ReadOptionalBool(root, "allowUnlistedProfileFallback", defaultValue: true);
            bool clampTailRecovery = ReadOptionalBool(root, "clampTailRecovery", defaultValue: false);

            return new JobDocument(
                Version: version,
                PartsDirectory: partsDirectory,
                OutputDirectory: outputDirectory,
                Parts: parts,
                AssemblyMultiplier: assemblyMultiplier,
                StockLengthMm: stockLengthMm,
                StockBatches: stockBatches,
                RemnantThresholdMm: remnantThresholdMm,
                StartGapMm: startGapMm,
                InterPartGapMm: interPartGapMm,
                RightClampDeadzoneMm: rightClampDeadzoneMm,
                KerfMm: kerfMm,
                Strategy: strategy,
                CommonCuts: commonCuts,
                PreviewMesh: previewMesh,
                Objective: objective,
                ProfileStockRacks: profileStockRacks,
                MaterialKey: materialKey,
                AllowUnlistedProfileFallback: allowUnlistedProfileFallback,
                HeadTrimMm: headTrimMm,
                ClampTailRecovery: clampTailRecovery);
        }
    }

    private static bool TryGetPropertyIgnoreCase(
        JsonElement obj, string name, out JsonElement value)
    {
        foreach (JsonProperty prop in obj.EnumerateObject())
        {
            if (prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static int ReadRequiredInt(JsonElement obj, string name, string path)
    {
        if (!TryGetPropertyIgnoreCase(obj, name, out JsonElement value))
            throw new InvalidDataException($"Job file '{path}' is missing required '{name}' field.");

        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int parsed))
            throw new InvalidDataException($"'{name}' must be an integer.");

        return parsed;
    }

    private static int ReadOptionalInt(JsonElement obj, string name, int defaultValue)
    {
        if (!TryGetPropertyIgnoreCase(obj, name, out JsonElement value))
            return defaultValue;

        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int parsed))
            throw new InvalidDataException($"'{name}' must be an integer.");

        return parsed;
    }

    private static double ReadOptionalDouble(JsonElement obj, string name, double defaultValue)
    {
        if (!TryGetPropertyIgnoreCase(obj, name, out JsonElement value))
            return defaultValue;

        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out double parsed))
            throw new InvalidDataException($"'{name}' must be a valid number.");

        return parsed;
    }

    private static double ReadNonNegativeDouble(JsonElement obj, string name, double defaultValue)
    {
        double value = ReadOptionalDouble(obj, name, defaultValue);
        if (!double.IsFinite(value) || value < 0)
        {
            throw new InvalidDataException(FormattableString.Invariant(
                $"'{name}' must be finite and non-negative (got {value})."));
        }

        return value;
    }

    private static string ReadOptionalString(JsonElement obj, string name, string defaultValue)
    {
        if (!TryGetPropertyIgnoreCase(obj, name, out JsonElement value))
            return defaultValue;

        if (value.ValueKind == JsonValueKind.Null)
            return defaultValue;

        if (value.ValueKind != JsonValueKind.String)
            throw new InvalidDataException($"'{name}' must be a string.");

        return value.GetString() ?? defaultValue;
    }

    private static bool ReadOptionalBool(JsonElement obj, string name, bool defaultValue)
    {
        if (!TryGetPropertyIgnoreCase(obj, name, out JsonElement value))
            return defaultValue;

        if (value.ValueKind == JsonValueKind.True)
            return true;
        if (value.ValueKind == JsonValueKind.False)
            return false;

        throw new InvalidDataException($"'{name}' must be a boolean.");
    }

    private static ImmutableArray<SavedPartEntry> ReadParts(JsonElement root)
    {
        if (!TryGetPropertyIgnoreCase(root, "parts", out JsonElement partsElement)
            || partsElement.ValueKind == JsonValueKind.Null)
        {
            return default;
        }

        if (partsElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("'parts' must be an array of { filePath, quantity } objects.");

        var builder = ImmutableArray.CreateBuilder<SavedPartEntry>();
        int index = 0;
        foreach (JsonElement item in partsElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException(FormattableString.Invariant(
                    $"'parts[{index}]' must be a JSON object."));
            }

            if (!TryGetPropertyIgnoreCase(item, "filePath", out JsonElement pathElem)
                || pathElem.ValueKind != JsonValueKind.String)
            {
                throw new InvalidDataException(FormattableString.Invariant(
                    $"'parts[{index}].filePath' must be a non-empty string."));
            }

            string filePath = pathElem.GetString() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(filePath))
            {
                throw new InvalidDataException(FormattableString.Invariant(
                    $"'parts[{index}].filePath' must not be empty."));
            }

            if (!TryGetPropertyIgnoreCase(item, "quantity", out JsonElement qtyElem)
                || qtyElem.ValueKind != JsonValueKind.Number
                || !qtyElem.TryGetInt32(out int quantity))
            {
                throw new InvalidDataException(FormattableString.Invariant(
                    $"'parts[{index}].quantity' must be an integer."));
            }

            if (quantity < 0)
            {
                throw new InvalidDataException(FormattableString.Invariant(
                    $"Part '{filePath}' has negative quantity {quantity}; quantities must be >= 0."));
            }

            builder.Add(new SavedPartEntry(filePath, quantity));
            index++;
        }

        return builder.ToImmutable();
    }

    private static ImmutableArray<StockBatch> ReadStockBatches(JsonElement root)
    {
        if (!TryGetPropertyIgnoreCase(root, "stockBatches", out JsonElement batchesElement)
            || batchesElement.ValueKind == JsonValueKind.Null)
        {
            return default;
        }

        return ParseStockBatchArray(batchesElement, "stockBatches");
    }

    private static NestObjective ReadOptionalObjective(
        JsonElement obj, string name, NestObjective defaultValue)
    {
        if (!TryGetPropertyIgnoreCase(obj, name, out JsonElement value)
            || value.ValueKind == JsonValueKind.Null)
        {
            return defaultValue;
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            string? text = value.GetString();
            if (NestObjectiveJsonConverter.TryParse(text, out NestObjective parsed))
                return parsed;

            throw new InvalidDataException($"'{name}' has unsupported objective value '{text}'.");
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int num))
        {
            if (num == (int)NestObjective.MinimizeStocks)
                return NestObjective.MinimizeStocks;
            if (num == (int)NestObjective.MaximizeLongestRemnant)
                return NestObjective.MaximizeLongestRemnant;

            throw new InvalidDataException(FormattableString.Invariant(
                $"'{name}' has unsupported objective value {num}."));
        }

        throw new InvalidDataException($"'{name}' must be a valid objective string or integer.");
    }

    private static ImmutableArray<ProfileStockRack> ReadProfileStockRacks(JsonElement root)
    {
        if (!TryGetPropertyIgnoreCase(root, "profileStockRacks", out JsonElement racksElement)
            || racksElement.ValueKind == JsonValueKind.Null)
        {
            return default;
        }

        if (racksElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("'profileStockRacks' must be an array of { profileLabel, stockBatches } objects.");

        var builder = ImmutableArray.CreateBuilder<ProfileStockRack>();
        var seenProfiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int index = 0;
        foreach (JsonElement item in racksElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException(FormattableString.Invariant(
                    $"'profileStockRacks[{index}]' must be a JSON object."));
            }

            if (!TryGetPropertyIgnoreCase(item, "profileLabel", out JsonElement labelElem)
                || labelElem.ValueKind != JsonValueKind.String)
            {
                throw new InvalidDataException(FormattableString.Invariant(
                    $"'profileStockRacks[{index}].profileLabel' must be a non-empty string."));
            }

            string profileLabel = labelElem.GetString() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(profileLabel))
            {
                throw new InvalidDataException(FormattableString.Invariant(
                    $"'profileStockRacks[{index}].profileLabel' must not be empty."));
            }

            if (!seenProfiles.Add(profileLabel))
            {
                throw new InvalidDataException(
                    $"'profileStockRacks' declares duplicate profile label '{profileLabel}'.");
            }

            ImmutableArray<StockBatch> batches = default;
            if (TryGetPropertyIgnoreCase(item, "stockBatches", out JsonElement batchesElem)
                && batchesElem.ValueKind != JsonValueKind.Null)
            {
                batches = ParseStockBatchArray(
                    batchesElem,
                    FormattableString.Invariant($"profileStockRacks[{index}].stockBatches"));
            }

            string? materialKey = null;
            if (TryGetPropertyIgnoreCase(item, "materialKey", out JsonElement matElem)
                && matElem.ValueKind != JsonValueKind.Null)
            {
                if (matElem.ValueKind != JsonValueKind.String)
                {
                    throw new InvalidDataException(FormattableString.Invariant(
                        $"'profileStockRacks[{index}].materialKey' must be a string."));
                }

                string? rawMat = matElem.GetString();
                materialKey = string.IsNullOrWhiteSpace(rawMat) ? null : rawMat.Trim();
            }

            StockProfileCategory? category = null;
            if (TryGetPropertyIgnoreCase(item, "category", out JsonElement catElem)
                && catElem.ValueKind != JsonValueKind.Null)
            {
                if (catElem.ValueKind == JsonValueKind.String)
                {
                    string? rawCat = catElem.GetString();
                    if (!ProfileStockRack.TryParseCategory(rawCat, out StockProfileCategory parsedCat))
                    {
                        throw new InvalidDataException(FormattableString.Invariant(
                            $"'profileStockRacks[{index}].category' has unsupported value '{rawCat}'."));
                    }

                    category = parsedCat;
                }
                else if (catElem.ValueKind == JsonValueKind.Number && catElem.TryGetInt32(out int catNum))
                {
                    if (!Enum.IsDefined((StockProfileCategory)catNum))
                    {
                        throw new InvalidDataException(FormattableString.Invariant(
                            $"'profileStockRacks[{index}].category' has unsupported numeric value {catNum}."));
                    }

                    category = (StockProfileCategory)catNum;
                }
                else
                {
                    throw new InvalidDataException(FormattableString.Invariant(
                        $"'profileStockRacks[{index}].category' must be a valid category string or integer."));
                }
            }

            builder.Add(new ProfileStockRack(profileLabel, batches, materialKey, category));
            index++;
        }

        return builder.ToImmutable();
    }

    private static ImmutableArray<StockBatch> ParseStockBatchArray(
        JsonElement batchesElement, string fieldName)
    {
        if (batchesElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException($"'{fieldName}' must be an array of {{ lengthMm, count }} objects.");

        var builder = ImmutableArray.CreateBuilder<StockBatch>();
        var seenLengths = new HashSet<double>();
        int index = 0;
        foreach (JsonElement item in batchesElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException(FormattableString.Invariant(
                    $"'{fieldName}[{index}]' must be a JSON object."));
            }

            if (!TryGetPropertyIgnoreCase(item, "lengthMm", out JsonElement lengthElem)
                || lengthElem.ValueKind != JsonValueKind.Number
                || !lengthElem.TryGetDouble(out double lengthMm)
                || !double.IsFinite(lengthMm)
                || lengthMm <= 0)
            {
                throw new InvalidDataException(FormattableString.Invariant(
                    $"'{fieldName}[{index}].lengthMm' must be finite and positive."));
            }

            int count = int.MaxValue;
            if (TryGetPropertyIgnoreCase(item, "count", out JsonElement countElem))
            {
                if (countElem.ValueKind != JsonValueKind.Number
                    || !countElem.TryGetInt32(out count)
                    || count < 1)
                {
                    throw new InvalidDataException(FormattableString.Invariant(
                        $"'{fieldName}[{index}].count' must be an integer >= 1."));
                }
            }

            if (!seenLengths.Add(lengthMm))
            {
                throw new InvalidDataException(FormattableString.Invariant(
                    $"'{fieldName}' declares duplicate stock length {lengthMm:0.###} mm."));
            }

            builder.Add(new StockBatch(lengthMm, count));
            index++;
        }

        return builder.ToImmutable();
    }
}

/// <summary>
/// JSON converter for <see cref="ImmutableArray{SavedPartEntry}"/> that handles <c>default</c>
/// arrays without throwing on write and maps JSON <c>null</c> to <c>default</c> on read, matching
/// <see cref="StockBatchArrayConverter"/>.
/// </summary>
internal sealed class SavedPartEntryArrayConverter : JsonConverter<ImmutableArray<SavedPartEntry>>
{
    public override ImmutableArray<SavedPartEntry> Read(
        ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
            return default;

        if (reader.TokenType != JsonTokenType.StartArray)
            throw new JsonException("savedParts must be an array of { FilePath, Quantity } objects.");

        var entries = ImmutableArray.CreateBuilder<SavedPartEntry>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (reader.TokenType == JsonTokenType.Null)
                continue;

            if (reader.TokenType != JsonTokenType.StartObject)
                throw new JsonException("Each savedParts entry must be a JSON object.");

            string filePath = string.Empty;
            int quantity = 1;

            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                string name = reader.GetString() ?? string.Empty;
                reader.Read();
                if (name.Equals("FilePath", StringComparison.OrdinalIgnoreCase))
                {
                    filePath = reader.TokenType == JsonTokenType.Null
                        ? string.Empty
                        : reader.GetString() ?? string.Empty;
                }
                else if (name.Equals("Quantity", StringComparison.OrdinalIgnoreCase))
                {
                    quantity = reader.GetInt32();
                }
                else
                {
                    reader.Skip();
                }
            }

            entries.Add(new SavedPartEntry(filePath, quantity));
        }

        return entries.ToImmutable();
    }

    public override void Write(
        Utf8JsonWriter writer, ImmutableArray<SavedPartEntry> value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (SavedPartEntry entry in value.IsDefault ? ImmutableArray<SavedPartEntry>.Empty : value)
        {
            writer.WriteStartObject();
            writer.WriteString("FilePath", entry.FilePath);
            writer.WriteNumber("Quantity", entry.Quantity);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }
}
