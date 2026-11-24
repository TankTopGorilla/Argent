using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using TPNA_V2.Domain;

namespace TPNA_V2.Application;

/// <summary>
/// A per-profile stock rack override mapping one cross-section label (e.g. <c>Square 50x50x3</c>)
/// to its own stock batches. Matched case-insensitively against each job's cross-section label;
/// profiles without an override fall back to the run's default rack.
/// </summary>
public sealed record ProfileStockRack(
    string ProfileLabel,
    ImmutableArray<StockBatch> StockBatches)
{
    public bool Equals(ProfileStockRack? other) =>
        other is not null
        && string.Equals(ProfileLabel, other.ProfileLabel, StringComparison.Ordinal)
        && StockBatches.AsSpan().SequenceEqual(other.StockBatches.AsSpan());

    public override int GetHashCode()
    {
        int hash = StringComparer.Ordinal.GetHashCode(ProfileLabel ?? string.Empty);
        foreach (StockBatch batch in StockBatches.IsDefaultOrEmpty ? ImmutableArray<StockBatch>.Empty : StockBatches)
        {
            hash = unchecked((hash * 31) + batch.GetHashCode());
        }

        return hash;
    }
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
                else
                {
                    reader.Skip();
                }
            }

            racks.Add(new ProfileStockRack(profileLabel, batches));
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
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }
}
