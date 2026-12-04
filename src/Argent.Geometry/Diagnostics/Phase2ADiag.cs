using System.Diagnostics;
using System.Reflection;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Argent.Geometry.Diagnostics;

/// <summary>Classifier-query categories (Phase 2A diagnosis): which part of the ray scan a
/// point-in-solid query belongs to.</summary>
public enum ClsKind
{
    /// <summary>Coarse 1.0 mm ray march step.</summary>
    March = 0,
    /// <summary>State probe at the ray origin (r = 0).</summary>
    OriginState = 1,
    /// <summary>Coarse-march crossing location: the 4 sub-steps.</summary>
    LocateSub = 2,
    /// <summary>Coarse-march crossing location: the 40 bisection iterations.</summary>
    LocateBisect = 3,
    /// <summary>Fallback (thin-sliver) re-scan: origin probe.</summary>
    FineOriginState = 4,
    /// <summary>Fallback re-scan: 0.2 mm march step.</summary>
    FineMarch = 5,
    /// <summary>Fallback re-scan crossing location: sub-steps.</summary>
    FineLocateSub = 6,
    /// <summary>Fallback re-scan crossing location: bisection.</summary>
    FineLocateBisect = 7,
}

/// <summary>
/// PHASE 2A DIAGNOSIS INSTRUMENTATION ONLY. Bounded, aggregate, env-gated timing and call-count
/// collection for the CAD recognition worker. It never changes a measurement, tolerance,
/// protocol payload, classification or any public behavior:
/// <list type="bullet">
/// <item>Disabled unless the process environment has <c>ARGENT_PHASE2A_DIAG=1</c>; when disabled
/// every hook is a no-op branch on a static readonly flag (nothing is recorded or allocated).</item>
/// <item>No per-point logging: stages/sub-stages/counters are aggregated in memory (bounded
/// dictionaries and fixed arrays) and written ONCE, as a JSON side file named by
/// <c>ARGENT_PHASE2A_DIAG_FILE</c>, after the response has been published. The worker protocol
/// payload and stdout/stderr behavior are unchanged.</item>
/// <item>Single-threaded by design (all Occt work runs on one thread behind the worker's gate).</item>
/// </list>
/// Stage semantics: <b>Leaf</b> spans are non-overlapping top-level stages (their sum is compared
/// with the measured worker execution time; the difference is the unattributed residual).
/// <b>Sub</b> spans are nested detail inside a leaf and are never summed with leaves.
/// Classifier queries are collected per classifier instance ("scope") in fixed arrays.
/// </summary>
public static class Phase2ADiag
{
    public const string EnvEnable = "ARGENT_PHASE2A_DIAG";
    public const string EnvFile = "ARGENT_PHASE2A_DIAG_FILE";

    public static readonly bool Enabled =
        string.Equals(Environment.GetEnvironmentVariable(EnvEnable), "1", StringComparison.Ordinal);

    private sealed class Acc
    {
        public long Calls;
        public long Ticks;
        public long MaxTicks;
    }

    private const int MaxNotes = 96;
    private const int MaxMarks = 96;
    private const int MaxScopes = 16;
    private const int Kinds = 8;
    private const int HistBuckets = 6; // <10us, <100us, <1ms, <10ms, <100ms, >=100ms

    private static readonly Dictionary<string, Acc> Leaves = new(StringComparer.Ordinal);
    private static readonly List<string> LeafOrder = new();
    private static readonly Dictionary<string, Acc> Subs = new(StringComparer.Ordinal);
    private static readonly List<string> SubOrder = new();
    private static readonly Dictionary<string, long> Counters = new(StringComparer.Ordinal);
    private static readonly List<string> Notes = new();
    private static readonly List<(string Name, long Ticks, DateTime Utc)> Marks = new();

    // ---- classifier scopes (hot path: fixed arrays, no allocation per call)
    private static readonly string[] ScopeNames = new string[MaxScopes];
    private static readonly long[] ScopeCtorTicks = new long[MaxScopes];
    private static readonly long[] ScopeFirstCallTicks = new long[MaxScopes];
    private static readonly long[] ScopeMaxCallTicks = new long[MaxScopes];
    private static readonly long[] ScopeStartTs = new long[MaxScopes];
    private static readonly long[] ScopeWallTicks = new long[MaxScopes];
    private static readonly long[,] KCalls = new long[MaxScopes, Kinds];
    private static readonly long[,] KTotal = new long[MaxScopes, Kinds];
    private static readonly long[,] KPnt = new long[MaxScopes, Kinds];
    private static readonly long[,] KPerform = new long[MaxScopes, Kinds];
    private static readonly long[,] KState = new long[MaxScopes, Kinds];
    private static readonly long[,] Hist = new long[MaxScopes, HistBuckets];
    private static readonly long[] HistLimitTicks =
    {
        Stopwatch.Frequency / 100_000,   // 10 us
        Stopwatch.Frequency / 10_000,    // 100 us
        Stopwatch.Frequency / 1_000,     // 1 ms
        Stopwatch.Frequency / 100,       // 10 ms
        Stopwatch.Frequency / 10,        // 100 ms
    };

    private static int scopeCount;
    private static int cur = -1;
    private static bool firstCallPending;

    private static long beginTs;
    private static DateTime beginUtc;
    private static int gc0Start, gc1Start, gc2Start;
    private static long allocStart;
    private static TimeSpan pauseStart;

    /// <summary>Stopwatch timestamp, or 0 when diagnostics are disabled (no clock read).</summary>
    public static long Ts() => Enabled ? Stopwatch.GetTimestamp() : 0L;

    private static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

    /// <summary>Call first thing in the worker's Main.</summary>
    public static void Begin()
    {
        if (!Enabled) return;
        // Keep Begin() trivially cheap: the clock origin is taken first, and process facts
        // (start time, CPU time) are read only when the report is written.
        beginTs = Stopwatch.GetTimestamp();
        beginUtc = DateTime.UtcNow;
        gc0Start = GC.CollectionCount(0);
        gc1Start = GC.CollectionCount(1);
        gc2Start = GC.CollectionCount(2);
        allocStart = GC.GetTotalAllocatedBytes(false);
        pauseStart = GC.GetTotalPauseDuration();
        Mark("main-entry");
    }

    /// <summary>Timeline marker (bounded).</summary>
    public static void Mark(string name)
    {
        if (!Enabled || Marks.Count >= MaxMarks) return;
        Marks.Add((name, Stopwatch.GetTimestamp() - beginTs, DateTime.UtcNow));
    }

    private static void Add(Dictionary<string, Acc> d, List<string> order, string name, long ticks)
    {
        if (!d.TryGetValue(name, out var a))
        {
            a = new Acc();
            d[name] = a;
            order.Add(name);
        }

        a.Calls++;
        a.Ticks += ticks;
        if (ticks > a.MaxTicks) a.MaxTicks = ticks;
    }

    /// <summary>Top-level, non-overlapping stage span.</summary>
    public static void Leaf(string name, long startTs)
    {
        if (!Enabled) return;
        Add(Leaves, LeafOrder, name, Stopwatch.GetTimestamp() - startTs);
    }

    /// <summary>Top-level stage span with a prefix (string built only when enabled).</summary>
    public static void Leaf(string prefix, string name, long startTs)
    {
        if (!Enabled) return;
        Add(Leaves, LeafOrder, prefix + name, Stopwatch.GetTimestamp() - startTs);
    }

    /// <summary>Nested detail span inside a leaf (never summed with leaves).</summary>
    public static void Sub(string name, long startTs)
    {
        if (!Enabled) return;
        Add(Subs, SubOrder, name, Stopwatch.GetTimestamp() - startTs);
    }

    /// <summary>Nested detail span with a context prefix (string built only when enabled).</summary>
    public static void Sub(string prefix, string name, long startTs)
    {
        if (!Enabled) return;
        Add(Subs, SubOrder, prefix + name, Stopwatch.GetTimestamp() - startTs);
    }

    public static void Count(string name, long n = 1)
    {
        if (!Enabled) return;
        Counters[name] = Counters.TryGetValue(name, out long v) ? v + n : n;
    }

    public static void Note(string text)
    {
        if (!Enabled || Notes.Count >= MaxNotes) return;
        Notes.Add(text);
    }

    // ------------------------------------------------------------------ classifier scopes

    /// <summary>Call right after a point classifier (OcctSharp <c>VolumeConstructionPlan</c>) is constructed.
    /// <paramref name="ctorStartTs"/> is the timestamp taken just before the constructor.</summary>
    public static void BeginClassifier(string baseName, long ctorStartTs)
    {
        if (!Enabled) return;
        long now = Stopwatch.GetTimestamp();
        if (scopeCount >= MaxScopes)
        {
            cur = -1; // bounded: further classifiers are not tracked
            return;
        }

        int ordinal = 1;
        for (int i = 0; i < scopeCount; i++)
            if (ScopeNames[i].StartsWith(baseName + "#", StringComparison.Ordinal)) ordinal++;
        ScopeNames[scopeCount] = baseName + "#" + ordinal;
        ScopeCtorTicks[scopeCount] = now - ctorStartTs;
        ScopeStartTs[scopeCount] = now;
        cur = scopeCount++;
        firstCallPending = true;
    }

    /// <summary>Call when the classifier's scan loop is finished (records scope wall time).</summary>
    public static void EndClassifier()
    {
        if (!Enabled || cur < 0) return;
        ScopeWallTicks[cur] = Stopwatch.GetTimestamp() - ScopeStartTs[cur];
    }

    /// <summary>One point-in-solid query: t0 start, t1 after managed GpPoint construction,
    /// t2 after <c>ClassifyPoint</c>, t3 after reading the hit states.</summary>
    public static void ClsCall(ClsKind kind, long t0, long t1, long t2, long t3)
    {
        int s = cur;
        if (s < 0) return;
        int k = (int)kind;
        long dt = t3 - t0;
        KCalls[s, k]++;
        KTotal[s, k] += dt;
        KPnt[s, k] += t1 - t0;
        KPerform[s, k] += t2 - t1;
        KState[s, k] += t3 - t2;
        if (dt > ScopeMaxCallTicks[s]) ScopeMaxCallTicks[s] = dt;
        if (firstCallPending)
        {
            ScopeFirstCallTicks[s] = dt;
            firstCallPending = false;
        }

        int b = 0;
        while (b < HistLimitTicks.Length && dt >= HistLimitTicks[b]) b++;
        Hist[s, b]++;
    }

    // ------------------------------------------------------------------ report

    /// <summary>Writes the JSON side report (after the response was published).</summary>
    public static void WriteReport(string path)
    {
        if (!Enabled || string.IsNullOrEmpty(path)) return;
        try
        {
            DateTime reportUtc = DateTime.UtcNow;
            DateTime processStartUtc = DateTime.MinValue;
            try
            {
                using var self = Process.GetCurrentProcess();
                processStartUtc = self.StartTime.ToUniversalTime();
            }
            catch (Exception)
            {
                // process start time unavailable - leaves MinValue in the report
            }

            long endTicks = Stopwatch.GetTimestamp() - beginTs;
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                w.WriteString("schema", "phase2a-diag-1");

                // ---- meta
                w.WriteStartObject("meta");
                w.WriteString("processStartUtc", processStartUtc.ToString("O"));
                w.WriteString("mainEntryUtc", beginUtc.ToString("O"));
                w.WriteString("reportUtc", reportUtc.ToString("O"));
                w.WriteNumber("stopwatchFrequency", Stopwatch.Frequency);
                w.WriteNumber("reportAtMs", Ms(endTicks));
                w.WriteNumber("pid", Environment.ProcessId);
                w.WriteString("framework", RuntimeInformation.FrameworkDescription);
                w.WriteString("os", RuntimeInformation.OSDescription);
                w.WriteString("processArchitecture", RuntimeInformation.ProcessArchitecture.ToString());
                w.WriteNumber("processorCount", Environment.ProcessorCount);
                w.WriteBoolean("serverGc", GCSettings.IsServerGC);
                w.WriteString("gcLatencyMode", GCSettings.LatencyMode.ToString());
                w.WriteString("tieredPgoEnv", Environment.GetEnvironmentVariable("DOTNET_TieredPGO") ?? "(unset)");
                w.WriteString("tieredCompilationEnv", Environment.GetEnvironmentVariable("DOTNET_TieredCompilation") ?? "(unset)");
                w.WriteString("readyToRunEnv", Environment.GetEnvironmentVariable("DOTNET_ReadyToRun") ?? "(unset)");
                WriteAssemblyInfo(w, "geometryAssembly", typeof(Phase2ADiag).Assembly);
                WriteOcctInfo(w);
                try
                {
                    using var p = Process.GetCurrentProcess();
                    w.WriteNumber("cpuUserMsTotal", p.UserProcessorTime.TotalMilliseconds);
                    w.WriteNumber("cpuTotalMsTotal", p.TotalProcessorTime.TotalMilliseconds);
                    w.WriteNumber("peakWorkingSetMb", p.PeakWorkingSet64 / 1048576.0);
                    w.WriteNumber("peakPagedMb", p.PeakPagedMemorySize64 / 1048576.0);
                    w.WriteNumber("threadCount", p.Threads.Count);
                }
                catch (Exception ex)
                {
                    w.WriteString("processInfoError", ex.GetType().Name + ": " + ex.Message);
                }

                w.WriteEndObject();

                // ---- gc
                w.WriteStartObject("gc");
                w.WriteNumber("gen0", GC.CollectionCount(0) - gc0Start);
                w.WriteNumber("gen1", GC.CollectionCount(1) - gc1Start);
                w.WriteNumber("gen2", GC.CollectionCount(2) - gc2Start);
                w.WriteNumber("allocatedMb", (GC.GetTotalAllocatedBytes(false) - allocStart) / 1048576.0);
                w.WriteNumber("pauseMs", (GC.GetTotalPauseDuration() - pauseStart).TotalMilliseconds);
                w.WriteEndObject();

                // ---- marks
                w.WriteStartArray("marks");
                foreach (var m in Marks)
                {
                    w.WriteStartObject();
                    w.WriteString("name", m.Name);
                    w.WriteNumber("ms", Ms(m.Ticks));
                    w.WriteString("utc", m.Utc.ToString("O"));
                    w.WriteEndObject();
                }

                w.WriteEndArray();

                WriteAccs(w, "leaves", Leaves, LeafOrder);
                WriteAccs(w, "subs", Subs, SubOrder);

                w.WriteStartObject("counters");
                foreach (var kv in Counters)
                    w.WriteNumber(kv.Key, kv.Value);
                w.WriteEndObject();

                w.WriteStartArray("notes");
                foreach (string n in Notes)
                    w.WriteStringValue(n);
                w.WriteEndArray();

                // ---- classifier scopes
                w.WriteStartArray("classifiers");
                for (int s = 0; s < scopeCount; s++)
                {
                    w.WriteStartObject();
                    w.WriteString("scope", ScopeNames[s]);
                    w.WriteNumber("ctorMs", Ms(ScopeCtorTicks[s]));
                    w.WriteNumber("firstCallMs", Ms(ScopeFirstCallTicks[s]));
                    w.WriteNumber("maxCallMs", Ms(ScopeMaxCallTicks[s]));
                    w.WriteNumber("scopeWallMs", Ms(ScopeWallTicks[s]));
                    long calls = 0, total = 0, pnt = 0, perf = 0, state = 0;
                    for (int k = 0; k < Kinds; k++)
                    {
                        calls += KCalls[s, k];
                        total += KTotal[s, k];
                        pnt += KPnt[s, k];
                        perf += KPerform[s, k];
                        state += KState[s, k];
                    }

                    w.WriteNumber("calls", calls);
                    w.WriteNumber("callsTotalMs", Ms(total));
                    w.WriteNumber("gpPntMs", Ms(pnt));
                    w.WriteNumber("performMs", Ms(perf));
                    w.WriteNumber("stateMs", Ms(state));
                    w.WriteStartArray("kinds");
                    for (int k = 0; k < Kinds; k++)
                    {
                        if (KCalls[s, k] == 0) continue;
                        w.WriteStartObject();
                        w.WriteString("kind", ((ClsKind)k).ToString());
                        w.WriteNumber("calls", KCalls[s, k]);
                        w.WriteNumber("totalMs", Ms(KTotal[s, k]));
                        w.WriteNumber("gpPntMs", Ms(KPnt[s, k]));
                        w.WriteNumber("performMs", Ms(KPerform[s, k]));
                        w.WriteNumber("stateMs", Ms(KState[s, k]));
                        w.WriteEndObject();
                    }

                    w.WriteEndArray();
                    w.WriteStartObject("hist");
                    string[] names = { "lt10us", "lt100us", "lt1ms", "lt10ms", "lt100ms", "ge100ms" };
                    for (int b = 0; b < HistBuckets; b++)
                        w.WriteNumber(names[b], Hist[s, b]);
                    w.WriteEndObject();
                    w.WriteEndObject();
                }

                w.WriteEndArray();
                w.WriteEndObject();
            }

            File.WriteAllBytes(path, ms.ToArray());
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[phase2a] diagnostic report failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static void WriteAccs(Utf8JsonWriter w, string name, Dictionary<string, Acc> d, List<string> order)
    {
        w.WriteStartArray(name);
        foreach (string key in order)
        {
            Acc a = d[key];
            w.WriteStartObject();
            w.WriteString("name", key);
            w.WriteNumber("calls", a.Calls);
            w.WriteNumber("ms", Ms(a.Ticks));
            w.WriteNumber("maxMs", Ms(a.MaxTicks));
            w.WriteEndObject();
        }

        w.WriteEndArray();
    }

    private static void WriteAssemblyInfo(Utf8JsonWriter w, string key, Assembly asm)
    {
        w.WriteStartObject(key);
        w.WriteString("name", asm.GetName().Name);
        w.WriteString("version", asm.GetName().Version?.ToString());
        var dbg = asm.GetCustomAttribute<DebuggableAttribute>();
        w.WriteBoolean("jitOptimizerDisabled", dbg?.IsJITOptimizerDisabled ?? false);
        w.WriteBoolean("hasDebuggableAttribute", dbg is not null);
        w.WriteEndObject();
    }

    private static void WriteOcctInfo(Utf8JsonWriter w)
    {
        try
        {
            Assembly? occt = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => string.Equals(a.GetName().Name, "OcctSharp", StringComparison.OrdinalIgnoreCase));
            if (occt is null)
            {
                w.WriteString("occt", "(not loaded)");
                return;
            }

            w.WriteStartObject("occt");
            w.WriteString("wrapper", occt.GetName().Name);
            w.WriteString("version", occt.GetName().Version?.ToString());
            w.WriteString("location", occt.Location);
            w.WriteEndObject();
        }
        catch (Exception ex)
        {
            w.WriteString("occt", "error: " + ex.GetType().Name);
        }
    }
}
