using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using TPNA_V2.Domain;

namespace TPNA_V2.Application;

/// <summary>
/// Structural profile family for categorized stock inventory rows and smart cross-section matching.
/// </summary>
public enum StockProfileCategory
{
    RectangularTube = 0,
    RoundPipe = 1,
    Channel = 2,
    Angle = 3,
    IBeam = 4,
}

/// <summary>
/// A per-profile stock rack override mapping one cross-section label (e.g. <c>RectangularTube 60x40x2</c>)
/// to its own stock batches, optional material preset, and optional structural category.
/// Matched against each job's cross-section label via <see cref="Matches"/>; profiles without an
/// override fall back to the run's default rack.
/// </summary>
public sealed partial record ProfileStockRack(
    string ProfileLabel,
    ImmutableArray<StockBatch> StockBatches,
    string? MaterialKey = null,
    StockProfileCategory? Category = null)
{
    private const double TubePipeToleranceMm = 0.15;
    private const double OpenProfileToleranceMm = 0.5;

    public bool Equals(ProfileStockRack? other) =>
        other is not null
        && string.Equals(ProfileLabel, other.ProfileLabel, StringComparison.Ordinal)
        && StockBatches.AsSpan().SequenceEqual(other.StockBatches.AsSpan())
        && string.Equals(MaterialKey, other.MaterialKey, StringComparison.Ordinal)
        && Category == other.Category;

    public override int GetHashCode()
    {
        int hash = StringComparer.Ordinal.GetHashCode(ProfileLabel ?? string.Empty);
        foreach (StockBatch batch in StockBatches.IsDefaultOrEmpty ? ImmutableArray<StockBatch>.Empty : StockBatches)
        {
            hash = unchecked((hash * 31) + batch.GetHashCode());
        }

        hash = unchecked((hash * 31) + StringComparer.Ordinal.GetHashCode(MaterialKey ?? string.Empty));
        hash = unchecked((hash * 31) + (Category.HasValue ? ((int)Category.Value + 1) : 0));
        return hash;
    }

    /// <summary>
    /// Builds a canonical cross-section profile label from <paramref name="category"/> and a human-typed
    /// dimension specification such as <c>"40x60x2"</c>, <c>"40 x 60 x 2 mm"</c>, <c>"Ø32x2"</c>,
    /// <c>"80x45x8"</c>, or <c>"110x110x9"</c>.
    /// </summary>
    public static string BuildProfileLabel(StockProfileCategory category, string? dimensionsSpec)
    {
        if (string.IsNullOrWhiteSpace(dimensionsSpec))
            return string.Empty;

        if (TryParseStructured(dimensionsSpec, explicitCategory: category, out ParsedProfile parsed))
            return FormatCanonical(parsed);

        string cleaned = StripTrailingUnits(dimensionsSpec.Trim());
        return string.IsNullOrWhiteSpace(cleaned)
            ? string.Empty
            : $"{category} {cleaned}";
    }

    /// <summary>
    /// Parses a profile label (e.g. <c>"RectangularTube 60x40x2"</c>, <c>"Square 50x50x3"</c>,
    /// <c>"RoundPipe 32x2"</c>, <c>"Ø32x2"</c>, <c>"Channel 80x45x7.789w5.5"</c>, <c>"Angle 110x110x9"</c>)
    /// back into its <see cref="StockProfileCategory"/> and clean dimension specification.
    /// </summary>
    public static bool TryParseProfileLabel(
        string? label,
        out StockProfileCategory category,
        out string dimensionsSpec)
    {
        category = StockProfileCategory.RectangularTube;
        dimensionsSpec = string.Empty;

        if (string.IsNullOrWhiteSpace(label))
            return false;

        if (TryParseStructured(label, explicitCategory: null, out ParsedProfile parsed))
        {
            category = parsed.Category;
            dimensionsSpec = FormatDimensions(parsed);
            return true;
        }

        if (TryExtractPrefix(label.Trim(), out StockProfileCategory prefixedCategory, out string remainder)
            && !string.IsNullOrWhiteSpace(remainder))
        {
            category = prefixedCategory;
            dimensionsSpec = StripTrailingUnits(remainder).Trim();
            return !string.IsNullOrWhiteSpace(dimensionsSpec);
        }

        return false;
    }

    /// <summary>
    /// Returns a canonical grouping key for deduplicating rows that denote the same physical section
    /// (for example <c>"40x60x2"</c> and <c>"60x40x2"</c> both normalize to <c>"RectangularTube 60x40x2"</c>).
    /// </summary>
    public static string CanonicalGroupKey(StockProfileCategory? category, string? profileLabel)
    {
        if (string.IsNullOrWhiteSpace(profileLabel))
            return string.Empty;

        if (TryParseStructured(profileLabel, explicitCategory: category, out ParsedProfile parsed))
            return FormatCanonical(parsed);

        return profileLabel.Trim();
    }

    /// <summary>
    /// Returns true when this stock rack entry applies to <paramref name="jobCrossSectionLabel"/>.
    /// Exact case-insensitive matches succeed immediately (unless an explicit <see cref="Category"/>
    /// contradicts the job's shape); otherwise both sides are parsed and compared within dimensional
    /// tolerances (0.15 mm for tubes/pipes, 0.5 mm for open channels/angles).
    /// </summary>
    public bool Matches(string? jobCrossSectionLabel)
    {
        if (string.IsNullOrWhiteSpace(ProfileLabel) || string.IsNullOrWhiteSpace(jobCrossSectionLabel))
            return false;

        string rackTrimmed = ProfileLabel.Trim();
        string jobTrimmed = jobCrossSectionLabel.Trim();

        bool jobParsed = TryParseStructured(jobTrimmed, explicitCategory: null, out ParsedProfile job);

        if (string.Equals(rackTrimmed, jobTrimmed, StringComparison.OrdinalIgnoreCase))
        {
            if (Category is null || !jobParsed || job.Category == Category.Value)
                return true;

            return false;
        }

        if (!jobParsed)
            return false;

        if (!TryParseStructured(rackTrimmed, explicitCategory: Category, out ParsedProfile rack))
            return false;

        if (rack.Category != job.Category)
            return false;

        return rack.Category switch
        {
            StockProfileCategory.RectangularTube =>
                Math.Abs(rack.D1 - job.D1) <= TubePipeToleranceMm
                && Math.Abs(rack.D2 - job.D2) <= TubePipeToleranceMm
                && Math.Abs(rack.D3 - job.D3) <= TubePipeToleranceMm,

            StockProfileCategory.RoundPipe =>
                Math.Abs(rack.D1 - job.D1) <= TubePipeToleranceMm
                && Math.Abs(rack.D2 - job.D2) <= TubePipeToleranceMm,

            StockProfileCategory.Channel =>
                Math.Abs(rack.D1 - job.D1) <= OpenProfileToleranceMm
                && Math.Abs(rack.D2 - job.D2) <= OpenProfileToleranceMm
                && Math.Abs(rack.D3 - job.D3) <= OpenProfileToleranceMm
                && (!rack.D4.HasValue || !job.D4.HasValue || Math.Abs(rack.D4.Value - job.D4.Value) <= OpenProfileToleranceMm),

            StockProfileCategory.IBeam =>
                Math.Abs(rack.D1 - job.D1) <= OpenProfileToleranceMm
                && Math.Abs(rack.D2 - job.D2) <= OpenProfileToleranceMm
                && Math.Abs(rack.D3 - job.D3) <= OpenProfileToleranceMm
                && (!rack.D4.HasValue || !job.D4.HasValue || Math.Abs(rack.D4.Value - job.D4.Value) <= OpenProfileToleranceMm),

            StockProfileCategory.Angle =>
                Math.Abs(rack.D1 - job.D1) <= OpenProfileToleranceMm
                && Math.Abs(rack.D2 - job.D2) <= OpenProfileToleranceMm
                && Math.Abs(rack.D3 - job.D3) <= OpenProfileToleranceMm,

            _ => false,
        };
    }

    internal static bool TryParseCategory(string? raw, out StockProfileCategory category)
    {
        category = StockProfileCategory.RectangularTube;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        switch (raw.Trim().ToLowerInvariant())
        {
            case "rectangulartube":
            case "rectangular-tube":
            case "squaretube":
            case "square":
            case "tube":
            case "rhs":
            case "shs":
            case "sigmaprofile":
                category = StockProfileCategory.RectangularTube;
                return true;

            case "roundpipe":
            case "round-pipe":
            case "pipe":
            case "round":
            case "chs":
                category = StockProfileCategory.RoundPipe;
                return true;

            case "channel":
            case "c-channel":
            case "unp":
            case "u":
            case "c":
                category = StockProfileCategory.Channel;
                return true;

            case "angle":
            case "l-angle":
            case "l":
                category = StockProfileCategory.Angle;
                return true;

            case "ibeam":
            case "i-beam":
            case "hbeam":
            case "h-beam":
            case "ipe":
            case "hea":
            case "heb":
            case "hem":
            case "inp":
            case "i":
            case "h":
                category = StockProfileCategory.IBeam;
                return true;

            default:
                return false;
        }
    }

    private readonly record struct ParsedProfile(
        StockProfileCategory Category,
        double D1,
        double D2,
        double D3,
        double? D4);

    private static bool TryParseStructured(
        string raw,
        StockProfileCategory? explicitCategory,
        out ParsedProfile parsed)
    {
        parsed = default;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        string trimmed = raw.Trim();
        bool hasPrefix = TryExtractPrefix(trimmed, out StockProfileCategory prefixCategory, out string body);
        if (hasPrefix && explicitCategory.HasValue && prefixCategory != explicitCategory.Value)
            return false;

        string dimsPart = StripTrailingUnits(hasPrefix ? body : trimmed).Trim();
        if (string.IsNullOrWhiteSpace(dimsPart))
            return false;

        if (explicitCategory.HasValue)
            return TryParseDimensionsForCategory(explicitCategory.Value, dimsPart, out parsed);

        if (hasPrefix)
            return TryParseDimensionsForCategory(prefixCategory, dimsPart, out parsed);

        // Unprefixed bare dimensions:
        //   "80x45x7.789w5.5" -> Channel
        //   "Ø32x2" or "32x2" -> RoundPipe
        //   "40x60x2"         -> RectangularTube
        if (TryParseDimensionsForCategory(StockProfileCategory.Channel, dimsPart, out ParsedProfile ch) && ch.D4.HasValue)
        {
            parsed = ch;
            return true;
        }

        if (TryParseDimensionsForCategory(StockProfileCategory.RectangularTube, dimsPart, out ParsedProfile tube))
        {
            parsed = tube;
            return true;
        }

        if (TryParseDimensionsForCategory(StockProfileCategory.RoundPipe, dimsPart, out ParsedProfile pipe))
        {
            parsed = pipe;
            return true;
        }

        return false;
    }

    private static bool TryParseDimensionsForCategory(
        StockProfileCategory category,
        string dimsPart,
        out ParsedProfile parsed)
    {
        parsed = default;

        switch (category)
        {
            case StockProfileCategory.RectangularTube:
            {
                Match m = ThreeDimPattern().Match(dimsPart);
                if (!m.Success
                    || !TryParsePositive(m.Groups["a"].Value, out double a)
                    || !TryParsePositive(m.Groups["b"].Value, out double b)
                    || !TryParsePositive(m.Groups["c"].Value, out double wall))
                {
                    return false;
                }

                parsed = new ParsedProfile(
                    StockProfileCategory.RectangularTube,
                    Math.Max(a, b),
                    Math.Min(a, b),
                    wall,
                    null);
                return true;
            }

            case StockProfileCategory.RoundPipe:
            {
                Match m = TwoDimPipePattern().Match(dimsPart);
                if (!m.Success
                    || !TryParsePositive(m.Groups["od"].Value, out double od)
                    || !TryParsePositive(m.Groups["wall"].Value, out double wall))
                {
                    return false;
                }

                parsed = new ParsedProfile(StockProfileCategory.RoundPipe, od, wall, 0, null);
                return true;
            }

            case StockProfileCategory.Channel:
            case StockProfileCategory.IBeam:
            {
                Match m = ChannelDimPattern().Match(dimsPart);
                if (!m.Success
                    || !TryParsePositive(m.Groups["a"].Value, out double a)
                    || !TryParsePositive(m.Groups["b"].Value, out double b)
                    || !TryParsePositive(m.Groups["f"].Value, out double flange))
                {
                    return false;
                }

                double? web = null;
                if (m.Groups["web"].Success)
                {
                    if (!TryParsePositive(m.Groups["web"].Value, out double parsedWeb))
                        return false;
                    web = parsedWeb;
                }

                parsed = new ParsedProfile(
                    category,
                    Math.Max(a, b),
                    Math.Min(a, b),
                    flange,
                    web);
                return true;
            }

            case StockProfileCategory.Angle:
            {
                Match m = ThreeDimPattern().Match(dimsPart);
                if (!m.Success
                    || !TryParsePositive(m.Groups["a"].Value, out double a)
                    || !TryParsePositive(m.Groups["b"].Value, out double b)
                    || !TryParsePositive(m.Groups["c"].Value, out double thickness))
                {
                    return false;
                }

                parsed = new ParsedProfile(
                    StockProfileCategory.Angle,
                    Math.Max(a, b),
                    Math.Min(a, b),
                    thickness,
                    null);
                return true;
            }

            default:
                return false;
        }
    }

    private static bool TryExtractPrefix(
        string trimmed,
        out StockProfileCategory category,
        out string remainder)
    {
        category = StockProfileCategory.RectangularTube;
        remainder = trimmed;

        Match m = PrefixPattern().Match(trimmed);
        if (!m.Success)
            return false;

        string prefix = m.Groups["prefix"].Value;
        if (!TryParseCategory(prefix, out category))
            return false;

        remainder = m.Groups["rest"].Value.Trim();
        return true;
    }

    private static string StripTrailingUnits(string text)
    {
        string cleaned = TrailingMmPattern().Replace(text, string.Empty);
        return cleaned.Trim();
    }

    private static string FormatCanonical(ParsedProfile parsed) =>
        $"{parsed.Category} {FormatDimensions(parsed)}";

    private static string FormatDimensions(ParsedProfile parsed) => parsed.Category switch
    {
        StockProfileCategory.RectangularTube =>
            $"{Fmt(parsed.D1)}x{Fmt(parsed.D2)}x{Fmt(parsed.D3)}",
        StockProfileCategory.RoundPipe =>
            $"{Fmt(parsed.D1)}x{Fmt(parsed.D2)}",
        StockProfileCategory.Channel or StockProfileCategory.IBeam =>
            $"{Fmt(parsed.D1)}x{Fmt(parsed.D2)}x{Fmt(parsed.D3)}" +
            (parsed.D4 is { } web ? "w" + Fmt(web) : string.Empty),
        StockProfileCategory.Angle =>
            $"{Fmt(parsed.D1)}x{Fmt(parsed.D2)}x{Fmt(parsed.D3)}",
        _ => string.Empty,
    };

    private static string Fmt(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);

    private static bool TryParsePositive(string raw, out double value) =>
        double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
        && double.IsFinite(value)
        && value > 0;

    [GeneratedRegex(
        @"^(?<prefix>rectangulartube|rectangular-tube|squaretube|sigmaprofile|roundpipe|round-pipe|c-channel|l-angle|i-beam|h-beam|channel|square|round|angle|ibeam|hbeam|tube|pipe|unp|rhs|shs|chs|ipe|hea|heb|hem|inp|u|c|l|i|h)\s+(?<rest>.+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PrefixPattern();

    [GeneratedRegex(
        @"\s*mm\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TrailingMmPattern();

    [GeneratedRegex(
        @"^(?<a>\d+(?:\.\d+)?)\s*[x×*]\s*(?<b>\d+(?:\.\d+)?)\s*[x×*]\s*(?<c>\d+(?:\.\d+)?)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ThreeDimPattern();

    [GeneratedRegex(
        @"^(?:[øØφΦ]|od\s*)?\s*(?<od>\d+(?:\.\d+)?)\s*[x×*]\s*(?<wall>\d+(?:\.\d+)?)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TwoDimPipePattern();

    [GeneratedRegex(
        @"^(?<a>\d+(?:\.\d+)?)\s*[x×*]\s*(?<b>\d+(?:\.\d+)?)\s*[x×*]\s*(?<f>\d+(?:\.\d+)?)(?:\s*w\s*(?<web>\d+(?:\.\d+)?))?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ChannelDimPattern();
}

/// <summary>
/// JSON converter for <see cref="ImmutableArray{ProfileStockRack}"/> that writes <c>default</c>
/// arrays without throwing and maps JSON <c>null</c> to <c>default</c> on read, matching
/// <see cref="StockBatchArrayConverter"/>.
/// </summary>
internal sealed class ProfileStockRackArrayConverter : JsonConverter<ImmutableArray<ProfileStockRack>>
{
    private static readonly StockBatchArrayConverter BatchConverter = new();

    public override ImmutableArray<ProfileStockRack> Read(
        ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
            return default;

        if (reader.TokenType != JsonTokenType.StartArray)
            throw new JsonException("profileStockRacks must be an array of { ProfileLabel, StockBatches } objects.");

        var racks = ImmutableArray.CreateBuilder<ProfileStockRack>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (reader.TokenType == JsonTokenType.Null)
                continue;

            if (reader.TokenType != JsonTokenType.StartObject)
                throw new JsonException("Each profileStockRacks entry must be a JSON object.");

            string profileLabel = string.Empty;
            ImmutableArray<StockBatch> batches = default;
            string? materialKey = null;
            StockProfileCategory? category = null;

            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                string name = reader.GetString() ?? string.Empty;
                reader.Read();
                if (name.Equals("ProfileLabel", StringComparison.OrdinalIgnoreCase))
                {
                    profileLabel = reader.TokenType == JsonTokenType.Null
                        ? string.Empty
                        : reader.GetString() ?? string.Empty;
                }
                else if (name.Equals("StockBatches", StringComparison.OrdinalIgnoreCase))
                {
                    batches = BatchConverter.Read(ref reader, typeof(ImmutableArray<StockBatch>), options);
                }
                else if (name.Equals("MaterialKey", StringComparison.OrdinalIgnoreCase))
                {
                    if (reader.TokenType == JsonTokenType.Null)
                    {
                        materialKey = null;
                    }
                    else if (reader.TokenType == JsonTokenType.String)
                    {
                        string? raw = reader.GetString();
                        materialKey = string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
                    }
                    else
                    {
                        reader.Skip();
                    }
                }
                else if (name.Equals("Category", StringComparison.OrdinalIgnoreCase))
                {
                    if (reader.TokenType == JsonTokenType.Null)
                    {
                        category = null;
                    }
                    else if (reader.TokenType == JsonTokenType.String)
                    {
                        string? raw = reader.GetString();
                        category = ProfileStockRack.TryParseCategory(raw, out StockProfileCategory parsed)
                            ? parsed
                            : null;
                    }
                    else if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int num))
                    {
                        category = Enum.IsDefined((StockProfileCategory)num)
                            ? (StockProfileCategory)num
                            : null;
                    }
                    else
                    {
                        reader.Skip();
                    }
                }
                else
                {
                    reader.Skip();
                }
            }

            racks.Add(new ProfileStockRack(profileLabel, batches, materialKey, category));
        }

        return racks.ToImmutable();
    }

    public override void Write(
        Utf8JsonWriter writer, ImmutableArray<ProfileStockRack> value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (ProfileStockRack rack in value.IsDefault ? ImmutableArray<ProfileStockRack>.Empty : value)
        {
            writer.WriteStartObject();
            writer.WriteString("ProfileLabel", rack.ProfileLabel);
            writer.WritePropertyName("StockBatches");
            BatchConverter.Write(writer, rack.StockBatches, options);
            if (!string.IsNullOrWhiteSpace(rack.MaterialKey))
                writer.WriteString("MaterialKey", rack.MaterialKey);
            if (rack.Category is { } category)
                writer.WriteString("Category", category.ToString());
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }
}
