using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using TPNA_V2.Domain;

namespace TPNA_V2.Application;

/// <summary>
/// Persists and reloads full <see cref="PrototypeResult"/> snapshots for <see cref="RecentJob"/>
/// entries as sidecar JSON files under <c>&lt;settingsDir&gt;/recent/&lt;SnapshotId&gt;.json</c>,
/// keeping <c>settings.json</c> compact and preserving backward compatibility with legacy
/// <c>plan.json</c> outputs.
/// </summary>
public static class RecentJobSnapshotStore
{
    private const string SubdirectoryName = "recent";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>
    /// Saves <paramref name="result"/> to <c>&lt;settingsDir&gt;/recent/&lt;snapshotId&gt;.json</c>.
    /// Best-effort: IO failures are swallowed so saving history never fails a completed run.
    /// </summary>
    public static void Save(string settingsFilePath, string snapshotId, PrototypeResult result)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsFilePath);
        ArgumentNullException.ThrowIfNull(result);

        if (!IsValidSnapshotId(snapshotId))
        {
            throw new ArgumentException(
                "Snapshot id must be non-empty and contain only ASCII letters, digits, '-' or '_'.",
                nameof(snapshotId));
        }

        string? targetPath = ResolveSnapshotPath(settingsFilePath, snapshotId);
        if (targetPath is null)
        {
            return;
        }

        string? recentDir = Path.GetDirectoryName(targetPath);
        if (string.IsNullOrEmpty(recentDir))
        {
            return;
        }

        string json = JsonSerializer.Serialize(ToDto(result), JsonOptions);
        string tempPath = Path.Combine(
            recentDir,
            $".{snapshotId}.{Guid.NewGuid():N}.tmp");

        try
        {
            Directory.CreateDirectory(recentDir);
            File.WriteAllText(tempPath, json, Utf8NoBom);
            File.Move(tempPath, targetPath, overwrite: true);
        }
        catch (Exception)
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // Best-effort cleanup of temp artifact.
            }
        }
    }

    /// <summary>
    /// Loads a previously saved snapshot by <paramref name="snapshotId"/>, or returns <c>null</c>
    /// if the id is missing/invalid, the file does not exist, or its contents are unreadable.
    /// </summary>
    public static PrototypeResult? TryLoad(string settingsFilePath, string? snapshotId)
    {
        if (string.IsNullOrWhiteSpace(settingsFilePath) || !IsValidSnapshotId(snapshotId))
        {
            return null;
        }

        string? path = ResolveSnapshotPath(settingsFilePath, snapshotId);
        if (path is null || !File.Exists(path))
        {
            return null;
        }

        try
        {
            string json = File.ReadAllText(path);
            SnapshotDto? dto = JsonSerializer.Deserialize<SnapshotDto>(json, JsonOptions);
            return dto is null ? null : FromDto(dto);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Deletes sidecar snapshot files under <c>&lt;settingsDir&gt;/recent/</c> whose id is not
    /// present in <paramref name="keptJobs"/>. Does nothing if the directory does not exist.
    /// </summary>
    public static void Prune(string settingsFilePath, IEnumerable<RecentJob> keptJobs)
    {
        ArgumentNullException.ThrowIfNull(keptJobs);

        if (string.IsNullOrWhiteSpace(settingsFilePath))
        {
            return;
        }

        string? recentDir = ResolveRecentDirectory(settingsFilePath);
        if (recentDir is null || !Directory.Exists(recentDir))
        {
            return;
        }

        var validIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (RecentJob job in keptJobs)
        {
            if (IsValidSnapshotId(job.SnapshotId))
            {
                validIds.Add(job.SnapshotId!);
            }
        }

        try
        {
            foreach (string file in Directory.EnumerateFiles(recentDir, "*.json"))
            {
                string id = Path.GetFileNameWithoutExtension(file);
                if (!validIds.Contains(id))
                {
                    try
                    {
                        File.Delete(file);
                    }
                    catch (Exception)
                    {
                        // Best-effort prune.
                    }
                }
            }
        }
        catch (Exception)
        {
            // Best-effort prune.
        }
    }

    /// <summary>
    /// Reads a <c>plan.json</c> file written by <see cref="ReportWriter"/> back into a
    /// <see cref="PrototypeResult"/> for legacy recent-job fallback or disk synchronization checks.
    /// </summary>
    public static PrototypeResult? TryLoadFromPlanJson(string planPath)
    {
        if (string.IsNullOrWhiteSpace(planPath) || !File.Exists(planPath))
        {
            return null;
        }

        try
        {
            string text = File.ReadAllText(planPath);
            using JsonDocument doc = JsonDocument.Parse(text);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            PrototypeRunSettings settings = ReadPlanSettings(root);
            ImmutableArray<DefinitionReport> definitions = ReadPlanDefinitions(root);
            ImmutableArray<BlockedDefinition> blocked = ReadPlanBlocked(root);
            ImmutableArray<JobReport> jobs = ReadPlanJobs(root, settings.StockLengthMm);
            ImmutableArray<string> warnings = ReadStringArray(root, "warnings");

            return new PrototypeResult(settings, definitions, jobs, blocked, warnings);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Returns <c>true</c> when a <c>plan.json</c> result plausibly belongs to a legacy
    /// <see cref="RecentJob"/> entry: exact stock count and, when source paths are available,
    /// every definition's <see cref="DefinitionReport.SourcePath"/> falls inside
    /// <see cref="RecentJob.PartsDirectory"/>.
    /// </summary>
    public static bool MatchesRecentJob(PrototypeResult planResult, RecentJob job)
    {
        ArgumentNullException.ThrowIfNull(planResult);
        ArgumentNullException.ThrowIfNull(job);

        if (planResult.TotalStocks != job.StockCount)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(job.PartsDirectory))
        {
            string[] sourcePaths = planResult.Definitions
                .Select(d => d.SourcePath)
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Cast<string>()
                .ToArray();

            if (sourcePaths.Length > 0)
            {
                try
                {
                    string jobDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(job.PartsDirectory));
                    string jobDirPrefix = jobDir.EndsWith(Path.DirectorySeparatorChar) || jobDir.EndsWith(Path.AltDirectorySeparatorChar)
                        ? jobDir
                        : jobDir + Path.DirectorySeparatorChar;

                    foreach (string sourcePath in sourcePaths)
                    {
                        string fullSource = Path.GetFullPath(sourcePath);
                        string? parent = Path.GetDirectoryName(fullSource);
                        bool inside = fullSource.StartsWith(jobDirPrefix, StringComparison.OrdinalIgnoreCase)
                            || (parent is not null && string.Equals(
                                Path.TrimEndingDirectorySeparator(parent),
                                jobDir,
                                StringComparison.OrdinalIgnoreCase));
                        if (!inside)
                        {
                            return false;
                        }
                    }
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>
    /// Returns <c>true</c> when <paramref name="planPath"/> exists and describes the same jobs,
    /// stocks, and placements as <paramref name="expected"/>.
    /// </summary>
    public static bool MatchesResult(string planPath, PrototypeResult expected)
    {
        ArgumentNullException.ThrowIfNull(expected);

        PrototypeResult? disk = TryLoadFromPlanJson(planPath);
        if (disk is null
            || disk.TotalStocks != expected.TotalStocks
            || disk.Jobs.Length != expected.Jobs.Length)
        {
            return false;
        }

        for (int j = 0; j < disk.Jobs.Length; j++)
        {
            JobReport diskJob = disk.Jobs[j];
            JobReport expectedJob = expected.Jobs[j];
            if (!string.Equals(diskJob.JobId, expectedJob.JobId, StringComparison.Ordinal)
                || diskJob.Stocks.Length != expectedJob.Stocks.Length)
            {
                return false;
            }

            for (int s = 0; s < diskJob.Stocks.Length; s++)
            {
                StockRow diskStock = diskJob.Stocks[s];
                StockRow expectedStock = expectedJob.Stocks[s];
                if (diskStock.Index != expectedStock.Index
                    || diskStock.Placements.Length != expectedStock.Placements.Length)
                {
                    return false;
                }

                for (int p = 0; p < diskStock.Placements.Length; p++)
                {
                    PlacedRow dp = diskStock.Placements[p];
                    PlacedRow ep = expectedStock.Placements[p];
                    if (!string.Equals(dp.InstanceId, ep.InstanceId, StringComparison.Ordinal)
                        || !string.Equals(dp.DefinitionId, ep.DefinitionId, StringComparison.Ordinal)
                        || Math.Abs(dp.StartMm - ep.StartMm) > 1e-2
                        || Math.Abs(dp.LengthMm - ep.LengthMm) > 1e-2)
                    {
                        return false;
                    }
                }
            }
        }

        return true;
    }

    /// <summary>
    /// Reconstructs a best-effort <see cref="JobDocument"/> for a legacy <see cref="RecentJob"/>
    /// whose embedded <see cref="RecentJob.Job"/> is absent, combining <paramref name="planResult"/>
    /// with <paramref name="currentSettings"/> defaults.
    /// </summary>
    public static JobDocument BuildFallbackJobDocument(
        PrototypeResult planResult,
        string partsDirectory,
        string outputDirectory,
        AppSettings currentSettings)
    {
        ArgumentNullException.ThrowIfNull(planResult);
        ArgumentNullException.ThrowIfNull(currentSettings);

        ImmutableArray<SavedPartEntry> parts = planResult.Definitions
            .Where(d => !string.IsNullOrWhiteSpace(d.SourcePath))
            .Select(d => new SavedPartEntry(d.SourcePath!, Math.Max(0, d.Quantity)))
            .ToImmutableArray();

        ImmutableArray<StockBatch> stockBatches = planResult.Settings.Inventory is { } inv
            ? inv.ByLength.ToImmutableArray()
            : default;

        string strategy = string.IsNullOrWhiteSpace(planResult.Settings.Strategy)
            ? currentSettings.Strategy
            : planResult.Settings.Strategy;

        return new JobDocument(
            Version: JobDocument.CurrentVersion,
            PartsDirectory: partsDirectory ?? string.Empty,
            OutputDirectory: outputDirectory ?? string.Empty,
            Parts: parts,
            AssemblyMultiplier: 1,
            StockLengthMm: planResult.Settings.StockLengthMm,
            StockBatches: stockBatches,
            RemnantThresholdMm: planResult.Settings.RemnantThresholdMm,
            StartGapMm: planResult.Settings.StartGapMm,
            InterPartGapMm: planResult.Settings.InterPartGapMm,
            RightClampDeadzoneMm: planResult.Settings.RightClampDeadzoneMm,
            KerfMm: planResult.Settings.KerfMm,
            Strategy: strategy,
            CommonCuts: planResult.TotalCommonCuts > 0 || currentSettings.CommonCuts,
            PreviewMesh: currentSettings.PreviewMesh,
            Objective: planResult.Settings.Objective,
            ProfileStockRacks: currentSettings.ProfileStockRacks,
            MaterialKey: string.IsNullOrWhiteSpace(currentSettings.MaterialKey)
                ? MaterialEstimator.DefaultMaterialKey
                : currentSettings.MaterialKey,
            AllowUnlistedProfileFallback: currentSettings.AllowUnlistedProfileFallback,
            HeadTrimMm: planResult.Settings.HeadTrimMm,
            ClampTailRecovery: planResult.Settings.AllowClampTailRecovery || planResult.TotalTailPieces > 0 || currentSettings.ClampTailRecovery);
    }

    private static bool IsValidSnapshotId(string? snapshotId)
    {
        if (string.IsNullOrWhiteSpace(snapshotId))
        {
            return false;
        }

        foreach (char c in snapshotId)
        {
            bool valid = (c >= 'a' && c <= 'z')
                || (c >= 'A' && c <= 'Z')
                || (c >= '0' && c <= '9')
                || c == '-'
                || c == '_';
            if (!valid)
            {
                return false;
            }
        }

        return true;
    }

    private static string? ResolveRecentDirectory(string settingsFilePath)
    {
        try
        {
            string fullSettingsPath = Path.GetFullPath(settingsFilePath);
            string? directory = Path.GetDirectoryName(fullSettingsPath);
            return string.IsNullOrEmpty(directory) ? null : Path.Combine(directory, SubdirectoryName);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string? ResolveSnapshotPath(string settingsFilePath, string? snapshotId)
    {
        if (!IsValidSnapshotId(snapshotId))
        {
            return null;
        }

        string? recentDir = ResolveRecentDirectory(settingsFilePath);
        return recentDir is null ? null : Path.Combine(recentDir, snapshotId + ".json");
    }

    // ---- Sidecar DTO mapping (plain arrays only, never ImmutableArray<T>) -----------------------

    private static SnapshotDto ToDto(PrototypeResult result)
    {
        PrototypeRunSettings s = result.Settings;
        var settingsDto = new SettingsDto
        {
            Strategy = s.Strategy,
            StockLengthMm = s.StockLengthMm,
            StartGapMm = s.StartGapMm,
            InterPartGapMm = s.InterPartGapMm,
            RightClampDeadzoneMm = s.RightClampDeadzoneMm,
            Format = s.Format,
            KerfMm = s.KerfMm,
            Inventory = s.Inventory?.ByLength
                .Select(b => new StockBatchDto { LengthMm = b.LengthMm, Count = b.Count })
                .ToArray(),
            RemnantThresholdMm = s.RemnantThresholdMm,
            Objective = s.Objective.ToString(),
            HeadTrimMm = s.HeadTrimMm,
            AllowClampTailRecovery = s.AllowClampTailRecovery,
        };

        DefinitionDto[] definitionsDto = (result.Definitions.IsDefault
                ? ImmutableArray<DefinitionReport>.Empty
                : result.Definitions)
            .Select(d => new DefinitionDto
            {
                DefinitionId = d.DefinitionId,
                Name = d.Name,
                SourcePath = d.SourcePath,
                Quantity = d.Quantity,
                MeasuredLengthMm = d.MeasuredLengthMm,
                PlacementReady = d.PlacementReady,
                Failures = d.Failures.IsDefaultOrEmpty ? Array.Empty<string>() : d.Failures.ToArray(),
                Warnings = d.Warnings.IsDefaultOrEmpty ? Array.Empty<string>() : d.Warnings.ToArray(),
            })
            .ToArray();

        JobDto[] jobsDto = (result.Jobs.IsDefault
                ? ImmutableArray<JobReport>.Empty
                : result.Jobs)
            .Select(j => new JobDto
            {
                JobId = j.JobId,
                CrossSection = j.CrossSection,
                Utilization = j.Utilization,
                CrossSectionAreaMm2 = j.CrossSectionAreaMm2,
                MaterialKey = j.MaterialKey,
                Consumed = j.Consumed.IsDefault
                    ? null
                    : j.Consumed.Select(c => new StockBatchDto { LengthMm = c.LengthMm, Count = c.Count }).ToArray(),
                StrategyComparisons = j.StrategyComparisons.IsDefault
                    ? null
                    : j.StrategyComparisons.Select(sc => new StrategySummaryDto
                    {
                        StrategyKey = sc.StrategyKey,
                        DisplayName = sc.DisplayName,
                        Stocks = sc.Stocks,
                        Unplaced = sc.Unplaced,
                        Utilization = sc.Utilization,
                        LongestRemnantMm = sc.LongestRemnantMm,
                        IsSelected = sc.IsSelected,
                    }).ToArray(),
                Stocks = (j.Stocks.IsDefault ? ImmutableArray<StockRow>.Empty : j.Stocks)
                    .Select(st => new StockDto
                    {
                        Index = st.Index,
                        WasteMm = st.WasteMm,
                        CommonCutCount = st.CommonCutCount,
                        RemnantMm = st.RemnantMm,
                        StockLengthMm = st.StockLengthMm,
                        IntermediateGapStartMm = st.IntermediateGapStartMm,
                        IntermediateGapMm = st.IntermediateGapMm,
                        RecoveredClampMm = st.RecoveredClampMm,
                        Placements = (st.Placements.IsDefault ? ImmutableArray<PlacedRow>.Empty : st.Placements)
                            .Select(p => new PlacedDto
                            {
                                InstanceId = p.InstanceId,
                                DefinitionId = p.DefinitionId,
                                LengthMm = p.LengthMm,
                                StartMm = p.StartMm,
                                CommonCutPartnerId = p.CommonCutPartnerId,
                                LeftEnd = ToEndCutDto(p.LeftEnd),
                                RightEnd = ToEndCutDto(p.RightEnd),
                                IsReversed = p.IsReversed,
                                ProfileAdvanceMm = p.ProfileAdvanceMm,
                                RollDegrees = p.RollDegrees,
                                IsTailPiece = p.IsTailPiece,
                            }).ToArray(),
                    }).ToArray(),
                Unplaced = (j.Unplaced.IsDefault ? ImmutableArray<UnplacedPart>.Empty : j.Unplaced)
                    .Select(u => new UnplacedDto
                    {
                        InstanceId = u.InstanceId.Value,
                        LengthMm = u.LengthMm,
                        Reason = u.Reason,
                    }).ToArray(),
            })
            .ToArray();

        BlockedDto[] blockedDto = (result.Blocked.IsDefault
                ? ImmutableArray<BlockedDefinition>.Empty
                : result.Blocked)
            .Select(b => new BlockedDto
            {
                DefinitionId = b.DefinitionId,
                Name = b.Name,
                Quantity = b.Quantity,
                Reason = b.Reason,
            })
            .ToArray();

        string[] warningsDto = result.Warnings.IsDefaultOrEmpty
            ? Array.Empty<string>()
            : result.Warnings.ToArray();

        return new SnapshotDto
        {
            Settings = settingsDto,
            Definitions = definitionsDto,
            Jobs = jobsDto,
            Blocked = blockedDto,
            Warnings = warningsDto,
        };
    }

    private static EndCutSnapshotDto? ToEndCutDto(EndCutDto? end)
    {
        if (end is null)
        {
            return null;
        }

        return new EndCutSnapshotDto
        {
            Kind = end.Kind,
            NormalAngleDeg = end.NormalAngleDeg,
            Regions = end.Regions.IsDefaultOrEmpty
                ? Array.Empty<CutFaceSnapshotDto>()
                : end.Regions.Select(r => new CutFaceSnapshotDto
                {
                    NormalAngleDeg = r.NormalAngleDeg,
                    AreaMm2 = r.AreaMm2,
                }).ToArray(),
            Reason = end.Reason,
        };
    }

    private static PrototypeResult FromDto(SnapshotDto dto)
    {
        SettingsDto s = dto.Settings ?? new SettingsDto();
        StockInventory? inventory = s.Inventory is null
            ? null
            : new StockInventory(s.Inventory.Select(b => new StockBatch(b.LengthMm, b.Count)));

        NestObjectiveJsonConverter.TryParse(s.Objective, out NestObjective objective);

        var settings = new PrototypeRunSettings(
            Strategy: string.IsNullOrWhiteSpace(s.Strategy) ? "best-fit" : s.Strategy,
            StockLengthMm: s.StockLengthMm > 0 ? s.StockLengthMm : 6000,
            StartGapMm: s.StartGapMm,
            InterPartGapMm: s.InterPartGapMm,
            RightClampDeadzoneMm: s.RightClampDeadzoneMm,
            Format: string.IsNullOrWhiteSpace(s.Format) ? "STEP" : s.Format,
            KerfMm: s.KerfMm,
            Inventory: inventory,
            RemnantThresholdMm: s.RemnantThresholdMm,
            Objective: objective,
            HeadTrimMm: s.HeadTrimMm,
            AllowClampTailRecovery: s.AllowClampTailRecovery);

        ImmutableArray<DefinitionReport> definitions = (dto.Definitions ?? Array.Empty<DefinitionDto>())
            .Select(d => new DefinitionReport(
                d.DefinitionId ?? string.Empty,
                d.Name ?? string.Empty,
                d.SourcePath,
                d.Quantity,
                d.MeasuredLengthMm,
                d.PlacementReady,
                d.Failures is null ? ImmutableArray<string>.Empty : d.Failures.ToImmutableArray(),
                d.Warnings is null ? ImmutableArray<string>.Empty : d.Warnings.ToImmutableArray()))
            .ToImmutableArray();

        ImmutableArray<JobReport> jobs = (dto.Jobs ?? Array.Empty<JobDto>())
            .Select(j => new JobReport(
                j.JobId ?? string.Empty,
                j.CrossSection ?? string.Empty,
                (j.Stocks ?? Array.Empty<StockDto>()).Select(st => new StockRow(
                    st.Index,
                    (st.Placements ?? Array.Empty<PlacedDto>()).Select(p => new PlacedRow(
                        p.InstanceId ?? string.Empty,
                        p.DefinitionId ?? string.Empty,
                        p.LengthMm,
                        p.StartMm,
                        p.CommonCutPartnerId,
                        FromEndCutDto(p.LeftEnd),
                        FromEndCutDto(p.RightEnd),
                        p.IsReversed,
                        p.ProfileAdvanceMm,
                        p.RollDegrees,
                        p.IsTailPiece)).ToImmutableArray(),
                    st.WasteMm,
                    st.CommonCutCount,
                    st.RemnantMm,
                    st.StockLengthMm,
                    st.IntermediateGapStartMm,
                    st.IntermediateGapMm,
                    st.RecoveredClampMm)).ToImmutableArray(),
                (j.Unplaced ?? Array.Empty<UnplacedDto>()).Select(u => new UnplacedPart(
                    new PartInstanceId(u.InstanceId ?? string.Empty),
                    u.LengthMm,
                    u.Reason ?? string.Empty)).ToImmutableArray(),
                j.Utilization,
                j.Consumed is null
                    ? default
                    : j.Consumed.Select(c => new StockConsumption(c.LengthMm, c.Count)).ToImmutableArray(),
                j.StrategyComparisons is null
                    ? default
                    : j.StrategyComparisons.Select(sc => new StrategySummary(
                        sc.StrategyKey ?? string.Empty,
                        sc.DisplayName ?? string.Empty,
                        sc.Stocks,
                        sc.Unplaced,
                        sc.Utilization,
                        sc.LongestRemnantMm,
                        sc.IsSelected)).ToImmutableArray(),
                j.CrossSectionAreaMm2,
                j.MaterialKey))
            .ToImmutableArray();

        ImmutableArray<BlockedDefinition> blocked = (dto.Blocked ?? Array.Empty<BlockedDto>())
            .Select(b => new BlockedDefinition(
                b.DefinitionId ?? string.Empty,
                b.Name ?? string.Empty,
                b.Quantity,
                b.Reason ?? string.Empty))
            .ToImmutableArray();

        ImmutableArray<string> warnings = dto.Warnings is null
            ? ImmutableArray<string>.Empty
            : dto.Warnings.ToImmutableArray();

        return new PrototypeResult(settings, definitions, jobs, blocked, warnings);
    }

    private static EndCutDto? FromEndCutDto(EndCutSnapshotDto? end)
    {
        if (end is null)
        {
            return null;
        }

        return new EndCutDto(
            end.Kind ?? EndCutDto.ReviewRequiredKind,
            end.NormalAngleDeg,
            end.Regions is null
                ? ImmutableArray<CutFaceDto>.Empty
                : end.Regions.Select(r => new CutFaceDto(r.NormalAngleDeg, r.AreaMm2)).ToImmutableArray(),
            end.Reason);
    }

    // ---- Legacy plan.json parsing ----------------------------------------------------------------

    private static PrototypeRunSettings ReadPlanSettings(JsonElement root)
    {
        if (!TryGetProperty(root, "settings", out JsonElement s) || s.ValueKind != JsonValueKind.Object)
        {
            return new PrototypeRunSettings("best-fit", 6000, 0, 0, 0, "STEP", 0);
        }

        string strategy = ReadString(s, "strategy", "best-fit");
        if (string.IsNullOrWhiteSpace(strategy))
        {
            strategy = "best-fit";
        }

        double stockLengthMm = ReadDouble(s, "stockLengthMm", 6000);
        if (!double.IsFinite(stockLengthMm) || stockLengthMm <= 0)
        {
            stockLengthMm = 6000;
        }

        double startGapMm = ReadDouble(s, "startGapMm", 0);
        double interPartGapMm = ReadDouble(s, "interPartGapMm", 0);
        double rightClampMm = ReadDouble(s, "rightClampDeadzoneMm", 0);
        double kerfMm = ReadDouble(s, "kerfMm", 0);
        double headTrimMm = ReadDouble(s, "headTrimMm", 0);
        bool allowClampTailRecovery = ReadBool(s, "allowClampTailRecovery", defaultValue: false);
        string format = ReadString(s, "format", "STEP");
        if (string.IsNullOrWhiteSpace(format))
        {
            format = "STEP";
        }

        double remnantThresholdMm = ReadDouble(s, "remnantThresholdMm", 300);
        NestObjective objective = NestObjective.MinimizeStocks;
        if (TryGetProperty(s, "objective", out JsonElement objElem) && objElem.ValueKind == JsonValueKind.String)
        {
            NestObjectiveJsonConverter.TryParse(objElem.GetString(), out objective);
        }

        StockInventory? inventory = null;
        if (TryGetProperty(s, "stockInventory", out JsonElement invElem) && invElem.ValueKind == JsonValueKind.Array)
        {
            var batches = new List<StockBatch>();
            foreach (JsonElement item in invElem.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                double len = ReadDouble(item, "lengthMm", 0);
                if (!double.IsFinite(len) || len <= 0)
                {
                    continue;
                }

                int count = int.MaxValue;
                if (TryGetProperty(item, "count", out JsonElement cntElem) && cntElem.ValueKind != JsonValueKind.Null)
                {
                    if (cntElem.ValueKind == JsonValueKind.Number && cntElem.TryGetInt32(out int parsedCount) && parsedCount >= 1)
                    {
                        count = parsedCount;
                    }
                }

                batches.Add(new StockBatch(len, count));
            }

            if (batches.Count > 0 && !(batches.Count == 1 && batches[0].IsUnlimited && batches[0].LengthMm.Equals(stockLengthMm)))
            {
                inventory = new StockInventory(batches);
            }
        }

        return new PrototypeRunSettings(
            Strategy: strategy,
            StockLengthMm: stockLengthMm,
            StartGapMm: startGapMm,
            InterPartGapMm: interPartGapMm,
            RightClampDeadzoneMm: rightClampMm,
            Format: format,
            KerfMm: kerfMm,
            Inventory: inventory,
            RemnantThresholdMm: remnantThresholdMm,
            Objective: objective,
            HeadTrimMm: headTrimMm,
            AllowClampTailRecovery: allowClampTailRecovery);
    }

    private static ImmutableArray<DefinitionReport> ReadPlanDefinitions(JsonElement root)
    {
        if (!TryGetProperty(root, "definitions", out JsonElement defs) || defs.ValueKind != JsonValueKind.Array)
        {
            return ImmutableArray<DefinitionReport>.Empty;
        }

        var builder = ImmutableArray.CreateBuilder<DefinitionReport>();
        foreach (JsonElement item in defs.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            string id = ReadString(item, "id", string.Empty);
            string name = ReadString(item, "name", id);
            string? sourcePath = ReadNullableString(item, "sourcePath");
            int quantity = ReadInt(item, "quantity", 0);
            double? measuredLengthMm = ReadNullableDouble(item, "measuredLengthMm");
            bool placementReady = ReadBool(item, "placementReady", defaultValue: false);
            ImmutableArray<string> failures = ReadStringArray(item, "failures");
            ImmutableArray<string> warnings = ReadStringArray(item, "warnings");

            builder.Add(new DefinitionReport(
                id, name, sourcePath, quantity, measuredLengthMm, placementReady, failures, warnings));
        }

        return builder.ToImmutable();
    }

    private static ImmutableArray<BlockedDefinition> ReadPlanBlocked(JsonElement root)
    {
        if (!TryGetProperty(root, "blocked", out JsonElement blocked) || blocked.ValueKind != JsonValueKind.Array)
        {
            return ImmutableArray<BlockedDefinition>.Empty;
        }

        var builder = ImmutableArray.CreateBuilder<BlockedDefinition>();
        foreach (JsonElement item in blocked.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            string id = ReadString(item, "definitionId", string.Empty);
            string name = ReadString(item, "name", id);
            int quantity = ReadInt(item, "quantity", 0);
            string reason = ReadString(item, "reason", string.Empty);
            builder.Add(new BlockedDefinition(id, name, quantity, reason));
        }

        return builder.ToImmutable();
    }

    private static ImmutableArray<JobReport> ReadPlanJobs(JsonElement root, double defaultStockLengthMm)
    {
        if (!TryGetProperty(root, "jobs", out JsonElement jobs) || jobs.ValueKind != JsonValueKind.Array)
        {
            return ImmutableArray<JobReport>.Empty;
        }

        var builder = ImmutableArray.CreateBuilder<JobReport>();
        foreach (JsonElement item in jobs.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            string id = ReadString(item, "id", string.Empty);
            string crossSection = ReadString(item, "crossSection", string.Empty);
            double utilization = ReadDouble(item, "utilization", 0);

            ImmutableArray<StockConsumption> consumed = default;
            if (TryGetProperty(item, "consumed", out JsonElement consumedElem) && consumedElem.ValueKind == JsonValueKind.Array)
            {
                var consumedBuilder = ImmutableArray.CreateBuilder<StockConsumption>();
                foreach (JsonElement c in consumedElem.EnumerateArray())
                {
                    if (c.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    double lengthMm = ReadDouble(c, "lengthMm", 0);
                    int count = ReadInt(c, "count", 0);
                    if (lengthMm > 0 && count > 0)
                    {
                        consumedBuilder.Add(new StockConsumption(lengthMm, count));
                    }
                }

                consumed = consumedBuilder.ToImmutable();
            }

            var stocksBuilder = ImmutableArray.CreateBuilder<StockRow>();
            if (TryGetProperty(item, "stocks", out JsonElement stocksElem) && stocksElem.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement st in stocksElem.EnumerateArray())
                {
                    if (st.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    int index = ReadInt(st, "index", stocksBuilder.Count + 1);
                    double stockLengthMm = ReadNullableDouble(st, "stockLengthMm") ?? defaultStockLengthMm;
                    double leftoverMm = ReadDouble(st, "leftoverMm", 0);
                    double? remnantMm = ReadNullableDouble(st, "remnantMm");
                    double intermediateGapStartMm = ReadDouble(st, "intermediateGapStartMm", 0);
                    double intermediateGapMm = ReadDouble(st, "intermediateGapMm", 0);
                    double recoveredClampMm = ReadDouble(st, "recoveredClampMm", 0);

                    var placementsBuilder = ImmutableArray.CreateBuilder<PlacedRow>();
                    if (TryGetProperty(st, "placements", out JsonElement placementsElem) && placementsElem.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement p in placementsElem.EnumerateArray())
                        {
                            if (p.ValueKind != JsonValueKind.Object)
                            {
                                continue;
                            }

                            string instanceId = ReadString(p, "instanceId", string.Empty);
                            string definitionId = ReadString(p, "definitionId", string.Empty);
                            double lengthMm = ReadDouble(p, "lengthMm", 0);
                            double startMm = ReadDouble(p, "startMm", 0);
                            string? partnerId = ReadNullableString(p, "commonCutPartnerId");
                            bool isReversed = ReadBool(p, "reversed", defaultValue: false);
                            double rollDegrees = ReadDouble(p, "rollDegrees", 0);
                            double profileAdvanceMm = ReadDouble(p, "profileAdvanceMm", 0);
                            bool isTailPiece = ReadBool(p, "isTailPiece", defaultValue: false);
                            EndCutDto? leftEnd = ReadPlanEndCut(p, "leftEnd");
                            EndCutDto? rightEnd = ReadPlanEndCut(p, "rightEnd");

                            placementsBuilder.Add(new PlacedRow(
                                instanceId,
                                definitionId,
                                lengthMm,
                                startMm,
                                partnerId,
                                leftEnd,
                                rightEnd,
                                isReversed,
                                profileAdvanceMm,
                                rollDegrees,
                                isTailPiece));
                        }
                    }

                    ImmutableArray<PlacedRow> placements = placementsBuilder.ToImmutable();
                    int commonCutCount = placements.Count(pl => pl.CommonCutPartnerId is not null);
                    stocksBuilder.Add(new StockRow(
                        index,
                        placements,
                        leftoverMm,
                        commonCutCount,
                        remnantMm,
                        stockLengthMm,
                        intermediateGapStartMm,
                        intermediateGapMm,
                        recoveredClampMm));
                }
            }

            var unplacedBuilder = ImmutableArray.CreateBuilder<UnplacedPart>();
            if (TryGetProperty(item, "unplaced", out JsonElement unplacedElem) && unplacedElem.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement u in unplacedElem.EnumerateArray())
                {
                    if (u.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    string instanceId = ReadString(u, "instanceId", string.Empty);
                    if (string.IsNullOrWhiteSpace(instanceId))
                    {
                        continue;
                    }

                    double lengthMm = ReadDouble(u, "lengthMm", 0);
                    string reason = ReadString(u, "reason", string.Empty);
                    unplacedBuilder.Add(new UnplacedPart(new PartInstanceId(instanceId), lengthMm, reason));
                }
            }

            builder.Add(new JobReport(
                id,
                crossSection,
                stocksBuilder.ToImmutable(),
                unplacedBuilder.ToImmutable(),
                utilization,
                consumed));
        }

        return builder.ToImmutable();
    }

    private static EndCutDto? ReadPlanEndCut(JsonElement placement, string propertyName)
    {
        if (!TryGetProperty(placement, propertyName, out JsonElement endElem) || endElem.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        string kind = ReadString(endElem, "kind", EndCutDto.ReviewRequiredKind);
        double? normalAngleDeg = ReadNullableDouble(endElem, "normalAngleDeg");
        string? reason = ReadNullableString(endElem, "reason");

        var regions = ImmutableArray.CreateBuilder<CutFaceDto>();
        if (TryGetProperty(endElem, "regions", out JsonElement regElem) && regElem.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement r in regElem.EnumerateArray())
            {
                if (r.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                regions.Add(new CutFaceDto(
                    ReadDouble(r, "normalAngleDeg", 0),
                    ReadDouble(r, "areaMm2", 0)));
            }
        }

        return new EndCutDto(kind, normalAngleDeg, regions.ToImmutable(), reason);
    }

    private static bool TryGetProperty(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value))
        {
            return true;
        }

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

    private static string ReadString(JsonElement obj, string name, string defaultValue) =>
        TryGetProperty(obj, name, out JsonElement elem) && elem.ValueKind == JsonValueKind.String
            ? elem.GetString() ?? defaultValue
            : defaultValue;

    private static string? ReadNullableString(JsonElement obj, string name) =>
        TryGetProperty(obj, name, out JsonElement elem) && elem.ValueKind == JsonValueKind.String
            ? elem.GetString()
            : null;

    private static int ReadInt(JsonElement obj, string name, int defaultValue) =>
        TryGetProperty(obj, name, out JsonElement elem) && elem.ValueKind == JsonValueKind.Number && elem.TryGetInt32(out int val)
            ? val
            : defaultValue;

    private static double ReadDouble(JsonElement obj, string name, double defaultValue) =>
        TryGetProperty(obj, name, out JsonElement elem) && elem.ValueKind == JsonValueKind.Number && elem.TryGetDouble(out double val)
            ? val
            : defaultValue;

    private static double? ReadNullableDouble(JsonElement obj, string name) =>
        TryGetProperty(obj, name, out JsonElement elem) && elem.ValueKind == JsonValueKind.Number && elem.TryGetDouble(out double val)
            ? val
            : null;

    private static bool ReadBool(JsonElement obj, string name, bool defaultValue) =>
        TryGetProperty(obj, name, out JsonElement elem)
            ? elem.ValueKind == JsonValueKind.True || (elem.ValueKind != JsonValueKind.False && defaultValue)
            : defaultValue;

    private static ImmutableArray<string> ReadStringArray(JsonElement obj, string name)
    {
        if (!TryGetProperty(obj, name, out JsonElement elem) || elem.ValueKind != JsonValueKind.Array)
        {
            return ImmutableArray<string>.Empty;
        }

        var builder = ImmutableArray.CreateBuilder<string>();
        foreach (JsonElement item in elem.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                string? value = item.GetString();
                if (value is not null)
                {
                    builder.Add(value);
                }
            }
        }

        return builder.ToImmutable();
    }

    // ---- Private serialization DTOs (plain arrays only) ----------------------------------------

    private sealed class SnapshotDto
    {
        public SettingsDto? Settings { get; set; }
        public DefinitionDto[]? Definitions { get; set; }
        public JobDto[]? Jobs { get; set; }
        public BlockedDto[]? Blocked { get; set; }
        public string[]? Warnings { get; set; }
    }

    private sealed class SettingsDto
    {
        public string? Strategy { get; set; }
        public double StockLengthMm { get; set; }
        public double StartGapMm { get; set; }
        public double InterPartGapMm { get; set; }
        public double RightClampDeadzoneMm { get; set; }
        public string? Format { get; set; }
        public double KerfMm { get; set; }
        public StockBatchDto[]? Inventory { get; set; }
        public double RemnantThresholdMm { get; set; }
        public string? Objective { get; set; }
        public double HeadTrimMm { get; set; }
        public bool AllowClampTailRecovery { get; set; }
    }

    private sealed class StockBatchDto
    {
        public double LengthMm { get; set; }
        public int Count { get; set; }
    }

    private sealed class DefinitionDto
    {
        public string? DefinitionId { get; set; }
        public string? Name { get; set; }
        public string? SourcePath { get; set; }
        public int Quantity { get; set; }
        public double? MeasuredLengthMm { get; set; }
        public bool PlacementReady { get; set; }
        public string[]? Failures { get; set; }
        public string[]? Warnings { get; set; }
    }

    private sealed class JobDto
    {
        public string? JobId { get; set; }
        public string? CrossSection { get; set; }
        public double Utilization { get; set; }
        public double? CrossSectionAreaMm2 { get; set; }
        public string? MaterialKey { get; set; }
        public StockBatchDto[]? Consumed { get; set; }
        public StrategySummaryDto[]? StrategyComparisons { get; set; }
        public StockDto[]? Stocks { get; set; }
        public UnplacedDto[]? Unplaced { get; set; }
    }

    private sealed class StrategySummaryDto
    {
        public string? StrategyKey { get; set; }
        public string? DisplayName { get; set; }
        public int Stocks { get; set; }
        public int Unplaced { get; set; }
        public double Utilization { get; set; }
        public double LongestRemnantMm { get; set; }
        public bool IsSelected { get; set; }
    }

    private sealed class StockDto
    {
        public int Index { get; set; }
        public double WasteMm { get; set; }
        public int CommonCutCount { get; set; }
        public double? RemnantMm { get; set; }
        public double StockLengthMm { get; set; }
        public double IntermediateGapStartMm { get; set; }
        public double IntermediateGapMm { get; set; }
        public double RecoveredClampMm { get; set; }
        public PlacedDto[]? Placements { get; set; }
    }

    private sealed class PlacedDto
    {
        public string? InstanceId { get; set; }
        public string? DefinitionId { get; set; }
        public double LengthMm { get; set; }
        public double StartMm { get; set; }
        public string? CommonCutPartnerId { get; set; }
        public EndCutSnapshotDto? LeftEnd { get; set; }
        public EndCutSnapshotDto? RightEnd { get; set; }
        public bool IsReversed { get; set; }
        public double ProfileAdvanceMm { get; set; }
        public double RollDegrees { get; set; }
        public bool IsTailPiece { get; set; }
    }

    private sealed class EndCutSnapshotDto
    {
        public string? Kind { get; set; }
        public double? NormalAngleDeg { get; set; }
        public CutFaceSnapshotDto[]? Regions { get; set; }
        public string? Reason { get; set; }
    }

    private sealed class CutFaceSnapshotDto
    {
        public double NormalAngleDeg { get; set; }
        public double AreaMm2 { get; set; }
    }

    private sealed class UnplacedDto
    {
        public string? InstanceId { get; set; }
        public double LengthMm { get; set; }
        public string? Reason { get; set; }
    }

    private sealed class BlockedDto
    {
        public string? DefinitionId { get; set; }
        public string? Name { get; set; }
        public int Quantity { get; set; }
        public string? Reason { get; set; }
    }
}
