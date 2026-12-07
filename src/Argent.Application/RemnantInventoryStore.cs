using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Argent.Domain;

namespace Argent.Application;

/// <summary>
/// One reusable offcut returned to the shop rack after a nesting run.
/// </summary>
public sealed record RemnantStockItem(
    string Id,
    string ProfileLabel,
    double LengthMm,
    DateTimeOffset CreatedAt,
    string? SourceJob = null);

/// <summary>
/// Persistent store of reusable shop offcuts (<c>remnants.json</c>). Writes are atomic (same-directory
/// temp file + replace move, UTF-8 without BOM) so an interrupted save never leaves a half-written rack.
/// </summary>
public static class RemnantInventoryStore
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
    };

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>Default store path beside <see cref="AppSettings.FilePath"/>.</summary>
    public static string DefaultPath => Path.Combine(AppSettings.DirectoryPath, "remnants.json");

    public static ImmutableArray<RemnantStockItem> Load() => LoadFrom(DefaultPath);

    public static void Save(IReadOnlyList<RemnantStockItem> items) => SaveTo(DefaultPath, items);

    public static ImmutableArray<RemnantStockItem> AddFromResult(PrototypeResult result) =>
        AddFromResult(DefaultPath, result);

    public static bool RemoveById(string id) => RemoveById(DefaultPath, id);

    public static void Clear() => Clear(DefaultPath);

    /// <summary>
    /// Loads all stored remnants from <paramref name="path"/>. A missing or unreadable file yields an
    /// empty list rather than crashing startup.
    /// </summary>
    public static ImmutableArray<RemnantStockItem> LoadFrom(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        try
        {
            if (!File.Exists(path))
                return ImmutableArray<RemnantStockItem>.Empty;

            string json = File.ReadAllText(path);
            List<RemnantStockItem>? parsed = JsonSerializer.Deserialize<List<RemnantStockItem>>(json, ReadOptions);
            if (parsed is null || parsed.Count == 0)
                return ImmutableArray<RemnantStockItem>.Empty;

            return parsed
                .Where(item =>
                    item is not null
                    && !string.IsNullOrWhiteSpace(item.Id)
                    && !string.IsNullOrWhiteSpace(item.ProfileLabel)
                    && double.IsFinite(item.LengthMm)
                    && item.LengthMm > 0)
                .ToImmutableArray();
        }
        catch (Exception)
        {
            return ImmutableArray<RemnantStockItem>.Empty;
        }
    }

    /// <summary>
    /// Atomically writes <paramref name="items"/> to <paramref name="path"/> as indented UTF-8 JSON
    /// without BOM.
    /// </summary>
    public static void SaveTo(string path, IReadOnlyList<RemnantStockItem> items)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(items);

        string fullPath = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        string json = JsonSerializer.Serialize(items, WriteOptions);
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
    /// Extracts every reusable remnant (<see cref="StockRow.RemnantMm"/> &gt; 0) from
    /// <paramref name="result"/>, assigns unique sequential IDs per profile, appends them atomically
    /// to <paramref name="path"/>, and returns only the newly added items.
    /// </summary>
    public static ImmutableArray<RemnantStockItem> AddFromResult(string path, PrototypeResult result)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(result);

        ImmutableArray<RemnantStockItem> existing = LoadFrom(path);
        var nextSequenceByPrefix = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (RemnantStockItem item in existing)
        {
            string prefix = "REM-" + SanitizeProfile(item.ProfileLabel) + "-";
            if (item.Id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                string suffix = item.Id[prefix.Length..];
                if (int.TryParse(suffix, NumberStyles.Integer, CultureInfo.InvariantCulture, out int seq) && seq > 0)
                {
                    if (!nextSequenceByPrefix.TryGetValue(prefix, out int current) || seq >= current)
                        nextSequenceByPrefix[prefix] = seq;
                }
            }
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        var added = ImmutableArray.CreateBuilder<RemnantStockItem>();
        var combined = new List<RemnantStockItem>(existing);

        foreach (JobReport job in result.Jobs)
        {
            string sanitized = SanitizeProfile(job.CrossSection);
            string prefix = "REM-" + sanitized + "-";

            foreach (StockRow stock in job.Stocks)
            {
                if (stock.RemnantMm is not double rem || !double.IsFinite(rem) || rem <= 0)
                    continue;

                int next = nextSequenceByPrefix.TryGetValue(prefix, out int current) ? current + 1 : 1;
                nextSequenceByPrefix[prefix] = next;

                string id = FormattableString.Invariant($"{prefix}{next:000}");
                var item = new RemnantStockItem(
                    Id: id,
                    ProfileLabel: job.CrossSection,
                    LengthMm: Math.Round(rem, 3),
                    CreatedAt: now,
                    SourceJob: job.JobId);

                added.Add(item);
                combined.Add(item);
            }
        }

        if (added.Count > 0)
            SaveTo(path, combined);

        return added.ToImmutable();
    }

    /// <summary>Removes every remnant whose <see cref="RemnantStockItem.Id"/> matches <paramref name="id"/>.</summary>
    public static bool RemoveById(string path, string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (string.IsNullOrWhiteSpace(id))
            return false;

        ImmutableArray<RemnantStockItem> existing = LoadFrom(path);
        var remaining = existing
            .Where(item => !string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (remaining.Count == existing.Length)
            return false;

        SaveTo(path, remaining);
        return true;
    }

    /// <summary>Removes all remnants from <paramref name="path"/>.</summary>
    public static void Clear(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        SaveTo(path, Array.Empty<RemnantStockItem>());
    }

    /// <summary>
    /// Projects stored remnants into <see cref="StockBatch"/> entries ready to merge into a rack,
    /// optionally filtered by <paramref name="profileLabel"/> (case-insensitive), rounded to 0.1 mm,
    /// grouped by equal length, and sorted ascending by length.
    /// </summary>
    public static ImmutableArray<StockBatch> ToStockBatches(
        IEnumerable<RemnantStockItem> items,
        string? profileLabel = null)
    {
        ArgumentNullException.ThrowIfNull(items);

        IEnumerable<RemnantStockItem> filtered = items.Where(i =>
            i is not null && double.IsFinite(i.LengthMm) && i.LengthMm > 0);

        if (!string.IsNullOrWhiteSpace(profileLabel))
        {
            filtered = filtered.Where(i =>
                string.Equals(i.ProfileLabel, profileLabel, StringComparison.OrdinalIgnoreCase));
        }

        return filtered
            // Floor conservatively to 0.1 mm (with tiny fp-representation tolerance) so a stored
            // offcut never rounds up longer than the physical piece of steel.
            .Select(i => Math.Floor((i.LengthMm * 10.0) + 1e-9) / 10.0)
            .Where(length => length > 0)
            .GroupBy(length => length)
            .OrderBy(group => group.Key)
            .Select(group => new StockBatch(group.Key, group.Count()))
            .ToImmutableArray();
    }

    private static string SanitizeProfile(string? profileLabel)
    {
        if (string.IsNullOrWhiteSpace(profileLabel))
            return "PROFILE";

        var sb = new StringBuilder(profileLabel.Length);
        bool lastWasDash = false;
        foreach (char ch in profileLabel.Trim())
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToUpperInvariant(ch));
                lastWasDash = false;
            }
            else if (!lastWasDash && sb.Length > 0)
            {
                sb.Append('-');
                lastWasDash = true;
            }
        }

        while (sb.Length > 0 && sb[^1] == '-')
            sb.Length--;

        return sb.Length > 0 ? sb.ToString() : "PROFILE";
    }
}
