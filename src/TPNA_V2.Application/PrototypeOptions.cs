using System.Collections.Immutable;
using TPNA_V2.Domain;

namespace TPNA_V2.Application;

/// <summary>One prototype run's resolved configuration.</summary>
public sealed record PrototypeOptions(
    string PartsDirectory,
    string CuttingListPath,
    double StockLengthMm,
    double StartGapMm,
    double InterPartGapMm,
    double RightClampDeadzoneMm,
    string Strategy,
    string Format,
    string WorkerPath,
    TimeSpan Timeout,
    string OutputDirectory,
    bool AllowCommonCuts = false,
    double KerfMm = 0,
    ImmutableArray<StockBatch> StockBatches = default,
    double RemnantThresholdMm = 300);
