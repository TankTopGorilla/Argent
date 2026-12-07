using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Argent.Domain;
using Argent.Geometry.Mapping;

namespace Argent.Application;

/// <summary>
/// Bounded, thread-safe in-process cache of isolated recognition outcomes keyed by worker identity
/// and CAD file metadata. Prevents double-recognizing the same unchanged CAD files between the
/// desktop Import Parts dialog (<see cref="PartInspectionService"/>) and a subsequent job run
/// (<see cref="PrototypeRunner"/>).
///
/// <para><b>Staleness defense.</b> Every key carries the normalized worker path, the worker file's
/// UTC last-write timestamp (0 when absent), the normalized part path (case-insensitive), the part
/// file's byte length, and the part file's UTC last-write timestamp. Editing a CAD file, rebuilding
/// the worker binary, or switching to a synthetic test worker immediately misses the cache.</para>
///
/// <para><b>No caching of transient failures.</b> Outcomes caused by crashes, timeouts,
/// cancellations, start/protocol/environment errors, or unreadable files are never stored, so a
/// transient worker fault can always be retried cleanly.</para>
/// </summary>
public static class RecognitionCache
{
    internal const int MaxEntries = 256;
    internal const int CacheSchemaVersion = 2;

    private static readonly ConcurrentDictionary<CacheKey, CacheEntry> Entries = new();
    private static long _sequence;

    internal static int Count => Entries.Count;

    /// <summary>
    /// Looks up a previously cached recognition outcome for <paramref name="partPath"/> under
    /// <paramref name="workerPath"/>. Returns <c>false</c> when the file is missing, unreadable,
    /// or has changed since caching.
    /// </summary>
    public static bool TryGet(
        string workerPath,
        string partPath,
        [NotNullWhen(true)] out RecognitionOutcome? outcome)
    {
        outcome = null;
        if (!TryBuildKey(workerPath, partPath, out CacheKey key))
            return false;

        if (!Entries.TryGetValue(key, out CacheEntry entry))
            return false;

        outcome = entry.Outcome;
        return true;
    }

    /// <summary>
    /// Stores <paramref name="outcome"/> in the cache when it is eligible (a produced definition or
    /// a deterministic domain/geometry verdict) and the part file exists on disk.
    /// </summary>
    public static void Set(string workerPath, string partPath, RecognitionOutcome outcome)
    {
        if (!IsCacheable(outcome))
            return;

        if (!TryBuildKey(workerPath, partPath, out CacheKey key))
            return;

        Entries[key] = new CacheEntry(outcome, Interlocked.Increment(ref _sequence));
        TrimIfNeeded();
    }

    /// <summary>Removes all cached entries.</summary>
    public static void Clear() => Entries.Clear();

    /// <summary>
    /// Returns true only for outcomes that reflect deterministic recognition results for the file
    /// contents (never transient worker/process/environment/I/O failures).
    /// </summary>
    internal static bool IsCacheable(RecognitionOutcome? outcome)
    {
        if (outcome is null)
            return false;

        if (outcome.Definition is not null)
            return true;

        return outcome.Observation.Status is
            RecognitionStatus.Observed or
            RecognitionStatus.NotSingleSolid or
            RecognitionStatus.MeasurementFailed;
    }

    /// <summary>
    /// Re-attaches the caller's <paramref name="id"/> and <paramref name="name"/> to a cached
    /// outcome's definition so a part inspected under a synthetic import id (e.g.
    /// <c>import-0-A</c>) carries its real definition id (<c>A</c>) when reused by a job run.
    /// </summary>
    internal static RecognitionOutcome Rebind(
        RecognitionOutcome cached, PartDefinitionId id, string name)
    {
        ArgumentNullException.ThrowIfNull(cached);
        ArgumentNullException.ThrowIfNull(id);

        if (cached.Definition is null)
            return cached;

        ImportedPartDefinition d = cached.Definition;
        if (d.Id == id && string.Equals(d.Name, name, StringComparison.Ordinal))
            return cached;

        var rebound = new ImportedPartDefinition(
            id,
            name,
            d.SourceFileName,
            d.Profile,
            d.LeftEnd,
            d.RightEnd,
            d.Contour,
            d.LengthMm,
            d.LeftProfile,
            d.RightProfile,
            d.LeftEndCleanSpanMm,
            d.RightEndCleanSpanMm);

        return cached with { Definition = rebound };
    }

    private static void TrimIfNeeded()
    {
        int excess = Entries.Count - MaxEntries;
        if (excess <= 0)
            return;

        CacheKey[] oldestKeys = Entries
            .OrderBy(kvp => kvp.Value.Sequence)
            .Take(excess)
            .Select(kvp => kvp.Key)
            .ToArray();

        foreach (CacheKey key in oldestKeys)
            Entries.TryRemove(key, out _);
    }

    private static bool TryBuildKey(string workerPath, string partPath, out CacheKey key)
    {
        key = default;
        if (!TryNormalizePath(workerPath, out string fullWorker) ||
            !TryNormalizePath(partPath, out string fullPart))
        {
            return false;
        }

        try
        {
            var partInfo = new FileInfo(fullPart);
            if (!partInfo.Exists)
                return false;

            var workerInfo = new FileInfo(fullWorker);
            long workerTicks = workerInfo.Exists ? workerInfo.LastWriteTimeUtc.Ticks : 0L;
            long workerLength = workerInfo.Exists ? workerInfo.Length : 0L;

            string? workerDir = workerInfo.DirectoryName;
            (long geomTicks, long geomLength) = ReadSiblingStamp(workerDir, "Argent.Geometry.dll");
            (long workerDllTicks, long workerDllLength) = ReadSiblingStamp(workerDir, "Argent.Recognition.Worker.dll");

            key = new CacheKey(
                CacheSchemaVersion,
                fullWorker,
                workerTicks,
                workerLength,
                geomTicks,
                geomLength,
                workerDllTicks,
                workerDllLength,
                fullPart,
                partInfo.Length,
                partInfo.LastWriteTimeUtc.Ticks);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static (long LastWriteUtcTicks, long LengthBytes) ReadSiblingStamp(string? directory, string fileName)
    {
        if (string.IsNullOrWhiteSpace(directory))
            return (0L, 0L);

        try
        {
            var info = new FileInfo(Path.Combine(directory, fileName));
            return info.Exists ? (info.LastWriteTimeUtc.Ticks, info.Length) : (0L, 0L);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (0L, 0L);
        }
    }

    private static bool TryNormalizePath(string? path, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(path))
            return false;

        try
        {
            normalized = Path.GetFullPath(path);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private readonly record struct CacheEntry(RecognitionOutcome Outcome, long Sequence);

    private readonly struct CacheKey : IEquatable<CacheKey>
    {
        public int SchemaVersion { get; }
        public string WorkerPath { get; }
        public long WorkerLastWriteUtcTicks { get; }
        public long WorkerLengthBytes { get; }
        public long GeometryDllTicks { get; }
        public long GeometryDllLengthBytes { get; }
        public long WorkerDllTicks { get; }
        public long WorkerDllLengthBytes { get; }
        public string PartPath { get; }
        public long PartLengthBytes { get; }
        public long PartLastWriteUtcTicks { get; }

        public CacheKey(
            int schemaVersion,
            string workerPath,
            long workerLastWriteUtcTicks,
            long workerLengthBytes,
            long geometryDllTicks,
            long geometryDllLengthBytes,
            long workerDllTicks,
            long workerDllLengthBytes,
            string partPath,
            long partLengthBytes,
            long partLastWriteUtcTicks)
        {
            SchemaVersion = schemaVersion;
            WorkerPath = workerPath;
            WorkerLastWriteUtcTicks = workerLastWriteUtcTicks;
            WorkerLengthBytes = workerLengthBytes;
            GeometryDllTicks = geometryDllTicks;
            GeometryDllLengthBytes = geometryDllLengthBytes;
            WorkerDllTicks = workerDllTicks;
            WorkerDllLengthBytes = workerDllLengthBytes;
            PartPath = partPath;
            PartLengthBytes = partLengthBytes;
            PartLastWriteUtcTicks = partLastWriteUtcTicks;
        }

        public bool Equals(CacheKey other) =>
            SchemaVersion == other.SchemaVersion &&
            WorkerLastWriteUtcTicks == other.WorkerLastWriteUtcTicks &&
            WorkerLengthBytes == other.WorkerLengthBytes &&
            GeometryDllTicks == other.GeometryDllTicks &&
            GeometryDllLengthBytes == other.GeometryDllLengthBytes &&
            WorkerDllTicks == other.WorkerDllTicks &&
            WorkerDllLengthBytes == other.WorkerDllLengthBytes &&
            PartLengthBytes == other.PartLengthBytes &&
            PartLastWriteUtcTicks == other.PartLastWriteUtcTicks &&
            StringComparer.OrdinalIgnoreCase.Equals(WorkerPath, other.WorkerPath) &&
            StringComparer.OrdinalIgnoreCase.Equals(PartPath, other.PartPath);

        public override bool Equals(object? obj) => obj is CacheKey other && Equals(other);

        public override int GetHashCode()
        {
            var hash = new HashCode();
            hash.Add(SchemaVersion);
            hash.Add(WorkerPath, StringComparer.OrdinalIgnoreCase);
            hash.Add(WorkerLastWriteUtcTicks);
            hash.Add(WorkerLengthBytes);
            hash.Add(GeometryDllTicks);
            hash.Add(GeometryDllLengthBytes);
            hash.Add(WorkerDllTicks);
            hash.Add(WorkerDllLengthBytes);
            hash.Add(PartPath, StringComparer.OrdinalIgnoreCase);
            hash.Add(PartLengthBytes);
            hash.Add(PartLastWriteUtcTicks);
            return hash.ToHashCode();
        }
    }
}
