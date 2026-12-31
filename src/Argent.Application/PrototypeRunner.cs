using System.Collections.Immutable;
using System.Globalization;
using Argent.Domain;
using Argent.Geometry.Mapping;
using Argent.Recognition.Isolation;

namespace Argent.Application;

/// <summary>
/// End-to-end prototype pipeline: parts directory discovery → isolated recognition (child process)
/// → binding gate → cross-section grouping → per-job nesting → report.
///
/// <para><b>The directory is the part list.</b> There is no CSV stage: <see cref="PartDirectory"/>
/// discovers every STEP/IGES file, each defaults to one piece, and
/// <see cref="PrototypeOptions.Quantities"/> is the only per-part input. Discovery happens BEFORE
/// recognition, so a bad parts folder fails in milliseconds rather than after a worker batch.</para>
/// </summary>
public static class PrototypeRunner
{
    public static async Task<PrototypeResult> RunAsync(
        PrototypeOptions options,
        CancellationToken cancellationToken,
        IProgress<RunProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(options);

        // Each phase is reported as its work starts, not after it: a host UI that only hears
        // "recognizing" once recognition has already finished cannot show anything meaningful.
        string resolvingTarget = !string.IsNullOrWhiteSpace(options.PartsDirectory)
            ? options.PartsDirectory
            : options.PartFiles.IsDefaultOrEmpty
                ? string.Empty
                : $"{options.PartFiles.Length} selected files";
        progress?.Report(new RunProgress("resolving", resolvingTarget));

        // Validate the run settings first: a bad --stock must fail in milliseconds, not after the
        // whole recognition batch has already run.
        StockInventory? inventory = options.StockBatches.IsDefaultOrEmpty
            ? null
            : new StockInventory(options.StockBatches);

        var settings = new JobSettings(
            stockLengthMm: options.StockLengthMm,
            startGapMm: options.StartGapMm,
            interPartGapMm: options.InterPartGapMm,
            rightClampDeadzoneMm: options.RightClampDeadzoneMm,
            allowCommonCuts: options.AllowCommonCuts,
            kerfMm: options.KerfMm,
            inventory: inventory,
            remnantThresholdMm: options.RemnantThresholdMm,
            headTrimMm: options.HeadTrimMm,
            allowClampTailRecovery: options.AllowClampTailRecovery);

        if (!options.ProfileStockRacks.IsDefaultOrEmpty)
        {
            foreach (ProfileStockRack rack in options.ProfileStockRacks)
            {
                if (!rack.StockBatches.IsDefaultOrEmpty)
                    _ = new StockInventory(rack.StockBatches);
            }
        }

        // When PartFiles is default (CLI --parts, --smoke, legacy folder setup), the directory IS
        // the part list. When PartFiles is supplied (the desktop Import Parts dialog), those exact
        // files are validated and handed to the same PartDirectory.Select quantity/skip gate.
        IReadOnlyList<string> discovered = options.PartFiles.IsDefault
            ? PartDirectory.Discover(options.PartsDirectory, options.Format)
            : PartDirectory.FromFiles(options.PartFiles);

        IReadOnlyList<SelectedPart> selected = PartDirectory.Select(discovered, options.Quantities);
        Dictionary<string, PartRepairSpec> repairsById = ValidateRepairs(options.Repairs, selected);

        var inputs = new List<(PartDefinitionId Id, string Name, string Path)>(selected.Count);
        var selectedById = new Dictionary<PartDefinitionId, SelectedPart>();

        foreach (SelectedPart part in selected)
        {
            var id = new PartDefinitionId(part.Id);
            selectedById[id] = part;
            inputs.Add((id, part.Name, part.Path));
        }

        progress?.Report(new RunProgress("recognizing", $"{inputs.Count} parts"));

        var outcomes = new RecognitionOutcome[inputs.Count];
        var misses = new List<(int Index, (PartDefinitionId Id, string Name, string Path) Input)>();

        for (int i = 0; i < inputs.Count; i++)
        {
            (PartDefinitionId id, string name, string path) = inputs[i];
            if (RecognitionCache.TryGet(options.WorkerPath, path, out RecognitionOutcome? cached))
            {
                outcomes[i] = RecognitionCache.Rebind(cached, id, name);
            }
            else
            {
                misses.Add((i, inputs[i]));
            }
        }

        if (misses.Count > 0)
        {
            var recognizer = new IsolatedPartRecognizer(new IsolatedRecognitionOptions
            {
                WorkerPath = options.WorkerPath,
                Timeout = options.Timeout,
            });

            var missInputs = misses.Select(m => m.Input).ToList();
            IReadOnlyList<RecognitionOutcome> missOutcomes =
                await recognizer.RecognizeBatchAsync(missInputs, cancellationToken).ConfigureAwait(false);

            if (missOutcomes.Count != missInputs.Count)
                throw new InvalidOperationException(
                    $"recognition returned {missOutcomes.Count} outcomes for {missInputs.Count} inputs");

            for (int m = 0; m < misses.Count; m++)
            {
                RecognitionOutcome outcome = missOutcomes[m];
                outcomes[misses[m].Index] = outcome;
                RecognitionCache.Set(options.WorkerPath, misses[m].Input.Path, outcome);
            }
        }

        NestStrategy strategy = ParseStrategy(options.Strategy);

        var runSettings = new PrototypeRunSettings(
            options.Strategy,
            options.StockLengthMm,
            options.StartGapMm,
            options.InterPartGapMm,
            options.RightClampDeadzoneMm,
            options.Format,
            options.KerfMm,
            Inventory: settings.Inventory,
            RemnantThresholdMm: settings.RemnantThresholdMm,
            Objective: options.Objective,
            HeadTrimMm: options.HeadTrimMm,
            AllowClampTailRecovery: options.AllowClampTailRecovery);

        var definitions = ImmutableArray.CreateBuilder<DefinitionReport>();
        var jobDefinitions = new List<(ImportedPartDefinition Definition, SelectedPart Part)>();
        var warnings = ImmutableArray.CreateBuilder<string>();
        // HD-1: a part whose two ends differ may be exported as the axial mirror of the cutting
        // list (StockFrameBuilder's axis sign is recognition's, not the part's). Collected here and
        // disclosed in result.Warnings once every definition has been through the binding gate.
        var mirrorCandidates = new List<MirrorCandidate>();
        var blocked = ImmutableArray.CreateBuilder<BlockedDefinition>();

        for (int i = 0; i < inputs.Count; i++)
        {
            (PartDefinitionId id, string name, string inputPath) = inputs[i];
            SelectedPart part = selectedById[id];
            RecognitionOutcome outcome = outcomes[i];

            if (outcome.Definition is null)
            {
                if (repairsById.TryGetValue(id.Value, out PartRepairSpec? unapplicableRepair))
                {
                    throw new InvalidOperationException(
                        $"--repair for '{unapplicableRepair.PartId}' could not be applied because recognition " +
                        $"did not produce a definition ({outcome.ReviewReason ?? "no definition"}).");
                }

                definitions.Add(new DefinitionReport(
                    id.Value, name, inputPath, part.Quantity, null, false,
                    ImmutableArray.Create(outcome.ReviewReason ?? "recognition did not produce a definition"),
                    ImmutableArray<string>.Empty));
                continue;
            }

            ImportedPartDefinition definition = outcome.Definition;
            if (repairsById.TryGetValue(id.Value, out PartRepairSpec? repair))
            {
                definition = ApplyRepair(definition, repair);
            }

            BindingFacts facts = FactsOf(definition);
            BindingDecision decision = BindingDecision.Evaluate(facts);

            definitions.Add(new DefinitionReport(
                definition.Id.Value,
                definition.Name,
                // DomainMapper stores the absolute source path it observed; the resolved input
                // path is the same file and only covers a definition that lost it.
                definition.SourceFileName ?? inputPath,
                part.Quantity,
                definition.LengthMm,
                decision.PlacementReady,
                decision.Failures.Select(f => f.Rule + ": " + f.Detail).ToImmutableArray(),
                decision.Warnings.Select(w => w.Message).ToImmutableArray()));

            if (decision.PlacementReady)
            {
                jobDefinitions.Add((definition, part));
                // Only a part that can actually be cut can be cut mirrored: a blocked or review
                // definition never reaches a stock, so warning about its orientation is noise.
                mirrorCandidates.Add(new MirrorCandidate(
                    definition.Id.Value,
                    part.Quantity,
                    definition.LeftEnd,
                    definition.RightEnd));
            }
        }

        // Disclosure, not refusal: these parts still nest correctly in length and station, so the
        // warning travels in the existing channel (report.md §5, report.html, plan.json.warnings)
        // and changes neither the exit code nor a single placement.
        //
        // Kept as a named call rather than an inline loop: the loop used to be inlined here, and a
        // mutation that emptied it left every suite green (Domain 188 + Cli 111) while the feature
        // was dead - the warnings simply vanished from report.md. AddMirrorWarnings is the seam a
        // test can reach without a recognition worker.
        AddMirrorWarnings(warnings, mirrorCandidates);
        AddDimensionSanityWarnings(warnings, jobDefinitions.Select(j => j.Definition));

        progress?.Report(new RunProgress("grouping", $"{jobDefinitions.Count} definitions"));

        GroupingOutcome grouping = CrossSectionGrouper.Group(jobDefinitions.Select(j => j.Definition));

        var partByDefinition = jobDefinitions.ToDictionary(
            j => j.Definition.Id, j => j.Part, EqualityComparer<PartDefinitionId>.Default);
        var groupedIds = grouping.Groups
            .SelectMany(g => g.Definitions)
            .Select(d => d.Id)
            .ToHashSet();
        var reviewedIds = grouping.Reviews.Select(r => r.Definition.Id).ToHashSet();

        foreach (GroupingReview review in grouping.Reviews)
        {
            warnings.Add($"grouping review: {review.Definition.Id.Value}: {review.Reason} — {review.Detail}");
            int quantity = partByDefinition.TryGetValue(review.Definition.Id, out SelectedPart? reviewPart)
                ? reviewPart.Quantity
                : 0;
            blocked.Add(new BlockedDefinition(
                review.Definition.Id.Value,
                review.Definition.Name,
                quantity,
                $"grouping: {review.Reason} — {review.Detail}"));
        }

        // Invariant 6: a placement-ready definition that reached neither a group nor a review
        // must be reported as blocked, never dropped.
        foreach ((ImportedPartDefinition definition, SelectedPart part) in jobDefinitions)
        {
            if (groupedIds.Contains(definition.Id) || reviewedIds.Contains(definition.Id))
                continue;

            blocked.Add(new BlockedDefinition(
                definition.Id.Value,
                definition.Name,
                part.Quantity,
                "grouping produced no group and no review"));
        }

        var jobs = ImmutableArray.CreateBuilder<JobReport>();
        int jobNumber = 0;
        foreach (CrossSectionGroup group in grouping.Groups)
        {
            jobNumber++;
            string label = CrossSectionLabel(group.Identity);
            var jobId = new JobId($"{label.Replace(' ', '-')}#{jobNumber}");

            List<PartRequest> requests = group.Definitions
                .Select(d =>
                {
                    SelectedPart part = jobDefinitions.Single(j => j.Definition.Id == d.Id).Part;
                    return new PartRequest(d, part.Quantity);
                })
                .ToList();

            (JobSettings? resolvedSettings, string? jobMaterialKey, string? missingRackReason) = ResolveJobSettings(
                settings, label, options.ProfileStockRacks, options.DefaultMaterialKey, options.AllowUnlistedProfileFallback);

            Job job = Job.Create(jobId, group.Identity, resolvedSettings ?? settings, requests);
            if (missingRackReason is not null || resolvedSettings is null)
            {
                string reason = missingRackReason ?? $"no stock in rack for profile '{label}'";
                warnings.Add($"job {jobId}: {reason}");
                var lenByDef = group.Definitions.ToDictionary(d => d.Id, d => d.LengthMm ?? 0);
                ImmutableArray<UnplacedPart> rackUnplaced = job.Instances
                    .Select(inst => new UnplacedPart(inst.Id, lenByDef[inst.DefinitionId], reason))
                    .ToImmutableArray();
                jobs.Add(new JobReport(
                    job.Id.Value,
                    label,
                    ImmutableArray<StockRow>.Empty,
                    rackUnplaced,
                    0,
                    ImmutableArray<StockConsumption>.Empty,
                    ImmutableArray<StrategySummary>.Empty,
                    CrossSectionAreaMm2: MaterialEstimator.ComputeCrossSectionAreaMm2(group.Identity.Dimensions),
                    MaterialKey: jobMaterialKey));
                continue;
            }

            progress?.Report(new RunProgress("nesting", job.Id.Value));
            var nestingOptions = new NestingOptions { Strategy = strategy, Objective = options.Objective };
            NestOutcome outcome = Nester.Nest(job, nestingOptions);
            if (!outcome.IsSuccess)
            {
                string reason = outcome.UnsupportedReason ?? "unspecified";
                warnings.Add($"job {jobId}: nesting unsupported — {reason}");
                foreach (PartRequest request in job.Requests)
                {
                    blocked.Add(new BlockedDefinition(
                        request.Definition.Id.Value,
                        request.Definition.Name,
                        request.Quantity,
                        "nesting unsupported: " + reason));
                }

                continue;
            }

            foreach (string warning in outcome.Warnings)
                warnings.Add(warning);

            ImmutableArray<StrategySummary> comparisons = BuildStrategyComparisons(job, nestingOptions);
            jobs.Add(ToReport(job, label, outcome, comparisons, jobMaterialKey));
        }

        progress?.Report(new RunProgress("writing", options.OutputDirectory));

        return new PrototypeResult(
            runSettings, definitions.ToImmutable(), jobs.ToImmutable(), blocked.ToImmutable(), warnings.ToImmutable());
    }

    /// <summary>
    /// Validates every requested profile repair against the selected part list BEFORE recognition
    /// runs so an unknown or duplicated part id fails fast instead of silently doing nothing.
    /// </summary>
    internal static Dictionary<string, PartRepairSpec> ValidateRepairs(
        IReadOnlyList<PartRepairSpec>? repairs,
        IReadOnlyList<SelectedPart> selected)
    {
        ArgumentNullException.ThrowIfNull(selected);

        var byId = new Dictionary<string, PartRepairSpec>(StringComparer.OrdinalIgnoreCase);
        if (repairs is null || repairs.Count == 0)
            return byId;

        foreach (PartRepairSpec spec in repairs)
        {
            if (spec is null)
                throw new ArgumentException("--repair entry must not be null.", nameof(repairs));

            if (!byId.TryAdd(spec.PartId, spec))
            {
                throw new ArgumentException(
                    $"--repair '{spec.PartId}' is declared more than once; give one repair per part.",
                    nameof(repairs));
            }
        }

        HashSet<string> selectedIds = selected
            .Select(p => p.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        List<string> unknown = byId.Keys
            .Where(id => !selectedIds.Contains(id))
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();

        if (unknown.Count > 0)
        {
            throw new ArgumentException(
                $"--repair targets unknown part(s) {string.Join(", ", unknown.Select(u => $"'{u}'"))} " +
                $"not found in selected parts (available: {string.Join(", ", selectedIds.OrderBy(s => s, StringComparer.Ordinal))})",
                nameof(repairs));
        }

        return byId;
    }

    /// <summary>
    /// Applies one targeted repair through <see cref="ProfileRepair.TryApply"/>, throwing an
    /// explicit failure when the domain refuses the correction (PRD §3: manual correction never
    /// bypasses geometric validation and is never silently ignored).
    /// </summary>
    internal static ImportedPartDefinition ApplyRepair(
        ImportedPartDefinition definition,
        PartRepairSpec repair)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(repair);

        if (!ProfileRepair.TryApply(definition, repair.Correction, out ImportedPartDefinition repaired, out string reason))
        {
            throw new InvalidOperationException(
                $"--repair for '{repair.PartId}' was refused: {reason}");
        }

        return repaired;
    }

    /// <summary>
    /// HD-1 seam: appends the mirror-risk disclosure for every placement-ready candidate.
    /// <para>Extracted from an inline loop so a test can reach it without a recognition worker.
    /// Its absence was invisible: emptying that loop left Domain 188 + Cli 111 green while
    /// <c>report.md</c> silently lost both warnings on the SQ fixture.</para>
    /// </summary>
    internal static void AddMirrorWarnings(
        ImmutableArray<string>.Builder warnings, IEnumerable<MirrorCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(warnings);
        ArgumentNullException.ThrowIfNull(candidates);

        foreach (string warning in EndCutMirrorWarnings.For(candidates))
            warnings.Add(warning);
    }

    /// <summary>
    /// Appends non-blocking dimensional sanity warnings (suspiciously short/long lengths or tiny
    /// cross-sections) for placement-ready definitions so they surface in <c>report.md</c>,
    /// <c>report.html</c>, and the desktop Results attention list.
    /// </summary>
    internal static void AddDimensionSanityWarnings(
        ImmutableArray<string>.Builder warnings, IEnumerable<ImportedPartDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(warnings);
        ArgumentNullException.ThrowIfNull(definitions);

        foreach (ImportedPartDefinition definition in definitions)
        {
            double? minSectionExtentMm = DimensionSanityGuard.MinSectionExtentOf(
                definition.Profile.Effective.Dimensions);
            SanityCheckResult sanity = DimensionSanityGuard.Check(definition.LengthMm, minSectionExtentMm);
            foreach (string warning in sanity.Warnings)
            {
                warnings.Add($"dimension sanity ({definition.Id.Value}): {warning}");
            }
        }
    }

    /// <summary>
    /// The binding facts for one definition. <b>Internal, not private:</b> this is the seam a test can
    /// reach without a recognition worker (same reasoning as <see cref="AddMirrorWarnings"/>). Its
    /// absence for open profiles was invisible — <c>OpenProfileDimensions</c> matched neither
    /// <c>case</c>, so <c>min</c> and <c>wall</c> stayed null and <see cref="BindingRule.WallPlausible"/>
    /// failed every channel and angle regardless of how well they measured.
    ///
    /// <para>The listed length went with the CSV it came from: the measured length is the only
    /// length fact this gate can be handed.</para>
    /// </summary>
    internal static BindingFacts FactsOf(ImportedPartDefinition definition)
    {
        MeasuredProfile effective = definition.Profile.Effective;
        double? min = null;
        double? wall = null;
        switch (effective.Dimensions)
        {
            case TubeProfileDimensions tube:
                min = (double)Math.Min(tube.WidthMm, tube.HeightMm);
                wall = (double)tube.WallThicknessMm;
                break;
            case PipeProfileDimensions pipe:
                min = (double)pipe.OutsideDiameterMm;
                wall = (double)pipe.WallThicknessMm;
                break;

            // An OPEN section has no wall and no bore: OpenProfileDimensions deliberately carries
            // neither. The binding rule wants to know "is the material thin enough for this section",
            // and for an open profile the measurable analogue is the THINNEST measured member (its
            // flange/leg, or its web when that is thinner) against the SMALLEST overall extent. That is
            // a real measurement, not a fabricated wall — the domain type stays wall-free and the
            // number used here is min(flange, web), both measured at mid-depth.
            case OpenProfileDimensions open:
                min = (double)Math.Min(open.HeightMm, open.WidthMm);
                wall = (double)(open.WebThicknessMm is { } web
                    ? Math.Min(open.FlangeThicknessMm, web)
                    : open.FlangeThicknessMm);
                break;
        }

        return new BindingFacts(
            definition.Id.Value,
            min,
            wall,
            definition.Profile.Status == ProfileValidationStatus.Verified,
            definition.Contour is not null,
            definition.LengthMm,
            definition.LeftEnd is not ReviewRequiredEndCut,
            definition.RightEnd is not ReviewRequiredEndCut);
    }

    internal static JobSettings ResolveJobSettings(
        JobSettings baseSettings,
        string profileLabel,
        ImmutableArray<ProfileStockRack> profileStockRacks) =>
        ResolveJobSettings(baseSettings, profileLabel, profileStockRacks, defaultMaterialKey: null).Settings;

    internal static (JobSettings Settings, string? MaterialKey) ResolveJobSettings(
        JobSettings baseSettings,
        string profileLabel,
        ImmutableArray<ProfileStockRack> profileStockRacks,
        string? defaultMaterialKey)
    {
        (JobSettings? resolved, string? mat, _) = ResolveJobSettings(
            baseSettings, profileLabel, profileStockRacks, defaultMaterialKey, allowUnlistedProfileFallback: true);
        return (resolved ?? baseSettings, mat);
    }

    internal static (JobSettings? Settings, string? MaterialKey, string? MissingRackReason) ResolveJobSettings(
        JobSettings baseSettings,
        string profileLabel,
        ImmutableArray<ProfileStockRack> profileStockRacks,
        string? defaultMaterialKey,
        bool allowUnlistedProfileFallback)
    {
        ArgumentNullException.ThrowIfNull(baseSettings);

        string? fallbackMaterial = string.IsNullOrWhiteSpace(defaultMaterialKey)
            ? null
            : defaultMaterialKey.Trim();

        if (profileStockRacks.IsDefaultOrEmpty || string.IsNullOrWhiteSpace(profileLabel))
        {
            if (!allowUnlistedProfileFallback)
            {
                return (null, fallbackMaterial,
                    $"no stock in rack for profile '{profileLabel}' — add this profile to your stock rack or enable fallback bars");
            }

            return (baseSettings, fallbackMaterial, null);
        }

        var mergedBatches = new List<StockBatch>();
        string? matchedMaterial = null;
        bool anyMatched = false;

        foreach (ProfileStockRack rack in profileStockRacks)
        {
            if (rack is null || !rack.Matches(profileLabel))
                continue;

            anyMatched = true;
            if (matchedMaterial is null && !string.IsNullOrWhiteSpace(rack.MaterialKey))
                matchedMaterial = rack.MaterialKey.Trim();

            if (!rack.StockBatches.IsDefaultOrEmpty)
                mergedBatches.AddRange(rack.StockBatches);
        }

        if (!anyMatched)
        {
            if (!allowUnlistedProfileFallback)
            {
                return (null, fallbackMaterial,
                    $"no stock in rack for profile '{profileLabel}' — add this profile to your stock rack or enable fallback bars");
            }

            return (baseSettings, fallbackMaterial, null);
        }

        string? resolvedMaterial = matchedMaterial ?? fallbackMaterial;
        if (mergedBatches.Count == 0)
        {
            if (!allowUnlistedProfileFallback)
            {
                return (null, resolvedMaterial,
                    $"no stock in rack for profile '{profileLabel}' — add this profile to your stock rack or enable fallback bars");
            }

            return (baseSettings, resolvedMaterial, null);
        }

        var profileInventory = new StockInventory(mergedBatches);
        var resolvedSettings = new JobSettings(
            stockLengthMm: profileInventory.LongestMm,
            startGapMm: baseSettings.StartGapMm,
            interPartGapMm: baseSettings.InterPartGapMm,
            rightClampDeadzoneMm: baseSettings.RightClampDeadzoneMm,
            allowCommonCuts: baseSettings.AllowCommonCuts,
            kerfMm: baseSettings.KerfMm,
            inventory: profileInventory,
            remnantThresholdMm: baseSettings.RemnantThresholdMm,
            headTrimMm: baseSettings.HeadTrimMm,
            allowClampTailRecovery: baseSettings.AllowClampTailRecovery);

        return (resolvedSettings, resolvedMaterial, null);
    }

    internal static ImmutableArray<StrategySummary> BuildStrategyComparisons(
        Job job,
        NestingOptions nestingOptions)
    {
        bool includeRandomized = nestingOptions.Strategy is NestStrategy.AutoBest or NestStrategy.RandomizedBestFit;
        ImmutableArray<StrategyBenchmark> benchmarks = Nester.CompareAll(job, nestingOptions, includeRandomized);
        NestStrategy selectedStrategy = nestingOptions.Strategy == NestStrategy.AutoBest
            ? PickWinningStrategy(benchmarks, nestingOptions.Objective)
            : nestingOptions.Strategy;

        var summaries = ImmutableArray.CreateBuilder<StrategySummary>(benchmarks.Length);
        foreach (StrategyBenchmark benchmark in benchmarks)
        {
            StrategyOption option = StrategyCatalog.For(benchmark.Strategy);
            summaries.Add(new StrategySummary(
                StrategyKey: option.Key,
                DisplayName: option.DisplayName,
                Stocks: benchmark.Stocks,
                Unplaced: benchmark.Unplaced,
                Utilization: benchmark.Utilization,
                LongestRemnantMm: benchmark.LongestRemnantMm,
                IsSelected: benchmark.Strategy == selectedStrategy));
        }

        return summaries.ToImmutable();
    }

    private static NestStrategy PickWinningStrategy(
        ImmutableArray<StrategyBenchmark> benchmarks,
        NestObjective objective)
    {
        if (benchmarks.IsDefaultOrEmpty)
            return NestStrategy.BestFitDecreasing;

        StrategyBenchmark best = benchmarks[0];
        (int Unplaced, int Stocks, double Primary, double Secondary) bestScore = ScoreBenchmark(best, objective);

        for (int i = 1; i < benchmarks.Length; i++)
        {
            StrategyBenchmark candidate = benchmarks[i];
            (int Unplaced, int Stocks, double Primary, double Secondary) score = ScoreBenchmark(candidate, objective);
            if (score.CompareTo(bestScore) < 0)
            {
                best = candidate;
                bestScore = score;
            }
        }

        return best.Strategy;
    }

    private static (int Unplaced, int Stocks, double Primary, double Secondary) ScoreBenchmark(
        StrategyBenchmark benchmark,
        NestObjective objective)
    {
        double roundedWaste = Math.Round(benchmark.TotalWasteMm, 6);
        double roundedMaxRemnant = Math.Round(benchmark.LongestRemnantMm, 6);

        return objective switch
        {
            NestObjective.MinimizeStocks =>
                (benchmark.Unplaced, benchmark.Stocks, roundedWaste, 0.0),
            NestObjective.MaximizeLongestRemnant =>
                (benchmark.Unplaced, benchmark.Stocks, -roundedMaxRemnant, roundedWaste),
            _ => throw new ArgumentOutOfRangeException(nameof(objective), objective, "Unknown objective."),
        };
    }

    /// <summary>Below this magnitude a non-shared profile advance is numerical noise, not a tuck.</summary>
    internal const double TuckAdvanceEpsilonMm = 1e-6;

    /// <summary>
    /// The plan's <c>ProfileAdvanceMm</c> for a placement after the first. A shared cut records the
    /// measured required advance unchanged. A separately cut boundary records only a real
    /// interlock ("tuck": the left end nests into the previous part's right end, so the advance
    /// is negative); a positive or negligible non-shared advance stays 0, because the plain
    /// inter-part gap + kerf it is cut with already clears it.
    /// </summary>
    internal static double PlanProfileAdvance(bool sharedCut, double requiredAdvanceMm)
    {
        if (sharedCut)
            return requiredAdvanceMm;

        return double.IsFinite(requiredAdvanceMm) && requiredAdvanceMm < -TuckAdvanceEpsilonMm
            ? requiredAdvanceMm
            : 0;
    }

    /// <summary>
    /// Computes the realized <c>ProfileAdvanceMm</c> for a placement after the first, accounting for
    /// the actual gap between neighbours on the bar. Shared cuts keep their required advance
    /// unchanged. Separately cut boundaries only record a tuck when the actual gap is strictly
    /// tighter than <paramref name="separationMm"/> (not when a wide scrap gap separates them, such
    /// as ahead of a clamp-tail piece), clamped to the overlap actually realized.
    /// </summary>
    internal static double PlanProfileAdvance(
        bool sharedCut,
        double requiredAdvanceMm,
        double actualGapMm,
        double separationMm)
    {
        if (sharedCut)
            return requiredAdvanceMm;

        if (!double.IsFinite(requiredAdvanceMm)
            || !double.IsFinite(actualGapMm)
            || !double.IsFinite(separationMm))
        {
            return 0;
        }

        if (actualGapMm >= separationMm - TuckAdvanceEpsilonMm)
            return 0;

        double realized = Math.Max(requiredAdvanceMm, actualGapMm - separationMm);
        return realized < -TuckAdvanceEpsilonMm ? realized : 0;
    }

    internal static JobReport ToReport(
        Job job,
        string label,
        NestOutcome outcome,
        ImmutableArray<StrategySummary> strategyComparisons = default,
        string? materialKey = null)
    {
        // One lookup for every fact a placement row needs: the definition the instance belongs
        // to (provenance for export), the planned length the nester used, and the two ends +
        // end profiles that definition already measured. The ends are carried, never re-measured.
        var byInstance = job.Instances.ToDictionary(
            i => i.Id,
            i =>
            {
                ImportedPartDefinition definition =
                    job.Requests.Single(r => r.Definition.Id == i.DefinitionId).Definition;
                return (
                    DefinitionId: definition.Id.Value,
                    LengthMm: definition.LengthMm ?? 0,
                    DomainLeftEnd: definition.LeftEnd,
                    DomainRightEnd: definition.RightEnd,
                    LeftEnd: EndCutDto.From(definition.LeftEnd),
                    RightEnd: EndCutDto.From(definition.RightEnd),
                    LeftProfile: definition.LeftProfile,
                    RightProfile: definition.RightProfile);
            });

        var rows = new List<StockRow>(outcome.Result!.Stocks.Length);
        double used = 0;

        foreach (StockResult stock in outcome.Result.Stocks)
        {
            Placement[] orderedPlacements = stock.Placements.OrderBy(p => p.StartXMm).ToArray();
            var placedBuilder = ImmutableArray.CreateBuilder<PlacedRow>(orderedPlacements.Length);
            EndProfile previousRightProfile = EndProfile.Constant;
            double previousEndMm = 0;

            for (int i = 0; i < orderedPlacements.Length; i++)
            {
                Placement p = orderedPlacements[i];
                var info = byInstance[p.InstanceId];

                // When flipped 180° about +Z, the physical left-to-right cut order swaps ends.
                EndCutDto leftEnd = p.IsReversed ? info.RightEnd : info.LeftEnd;
                EndCutDto rightEnd = p.IsReversed ? info.LeftEnd : info.RightEnd;
                (_, _, EndProfile effectiveLeftProfile, EndProfile effectiveRightProfile) =
                    EndProfileMath.TransformEnds(
                        info.DomainLeftEnd,
                        info.DomainRightEnd,
                        info.LeftProfile,
                        info.RightProfile,
                        p.IsReversed,
                        p.RollDegrees);

                double profileAdvanceMm = i > 0
                    ? PlanProfileAdvance(
                        p.CommonCut is not null,
                        EndProfileMath.RequiredProfileAdvance(previousRightProfile, effectiveLeftProfile),
                        p.StartXMm - previousEndMm,
                        job.Settings.SeparationMm)
                    : 0;

                placedBuilder.Add(new PlacedRow(
                    p.InstanceId.Value,
                    info.DefinitionId,
                    info.LengthMm,
                    p.StartXMm,
                    p.CommonCut?.PartnerId.Value,
                    LeftEnd: leftEnd,
                    RightEnd: rightEnd,
                    IsReversed: p.IsReversed,
                    ProfileAdvanceMm: profileAdvanceMm,
                    RollDegrees: p.RollDegrees,
                    IsTailPiece: p.IsTailPiece));

                previousRightProfile = effectiveRightProfile;
                previousEndMm = p.StartXMm + info.LengthMm;
            }

            ImmutableArray<PlacedRow> placed = placedBuilder.MoveToImmutable();

            double barUsable = job.Settings.UsableLengthFor(stock.StockLengthMm);
            double barCapacity = barUsable + stock.RecoveredClampMm;
            double stockUsed;
            if (stock.HasTailPiece)
            {
                stockUsed = Math.Max(0, barCapacity - stock.LeftoverMm);
            }
            else
            {
                // What the stock actually gives up: the part solids plus the real separation between
                // neighbouring stations. A merged boundary is one kerf, a separate cut is gap + kerf,
                // so the span must be read from the placements, never from a stored total.
                stockUsed = placed.Sum(p => p.LengthMm);
                for (int i = 1; i < placed.Length; i++)
                {
                    stockUsed += placed[i].StartMm - (placed[i - 1].StartMm + placed[i - 1].LengthMm);
                }
            }

            int sharedCuts = stock.Placements.Count(p => p.CommonCut is not null);
            used += stockUsed;

            // The leftover, the reusable remnant and the waste are the nester's verdict on this
            // bar: recomputing them here would let the report disagree with the plan.
            rows.Add(new StockRow(
                stock.Index,
                placed,
                stock.LeftoverMm,
                sharedCuts,
                RemnantMm: stock.RemnantMm,
                StockLengthMm: stock.StockLengthMm,
                IntermediateGapStartMm: stock.IntermediateGapStartMm,
                IntermediateGapMm: stock.IntermediateGapMm,
                RecoveredClampMm: stock.RecoveredClampMm));
        }

        double capacity = outcome.Result.Stocks.Sum(s => job.Settings.UsableLengthFor(s.StockLengthMm) + s.RecoveredClampMm);
        double utilization = capacity <= 0 ? 0 : used / capacity;
        double crossSectionAreaMm2 = MaterialEstimator.ComputeCrossSectionAreaMm2(job.CrossSection.Dimensions);

        return new JobReport(
            job.Id.Value,
            label,
            rows.ToImmutableArray(),
            outcome.Unplaced,
            utilization,
            outcome.Result.ConsumedByLength,
            strategyComparisons,
            CrossSectionAreaMm2: crossSectionAreaMm2,
            MaterialKey: materialKey);
    }

    /// <summary>
    /// The job/report label for a cross-section identity, e.g. "Channel 80x45x7.789w5.5".
    ///
    /// <para><b>Every family names itself; nothing falls through to "?".</b> A catch-all here is how
    /// unlike shapes start sharing a label (and, read by a human, start looking like the same job). The
    /// three dimension kinds are exhaustive by type, so the final arm is a throw: reaching it is a real
    /// defect, not a formatting preference.</para>
    ///
    /// <para><b>Internal, not private:</b> a test seam, like <see cref="FactsOf"/>, so the open arm can be
    /// asserted without a recognition worker.</para>
    /// </summary>
    internal static string CrossSectionLabel(CrossSectionIdentity identity) =>
        CrossSectionLabel(identity.Shape, identity.Dimensions);

    internal static string CrossSectionLabel(SectionShape shape, ProfileDimensions dimensions)
    {
        string formatted = dimensions switch
        {
            TubeProfileDimensions tube =>
                $"{Math.Max(tube.WidthMm, tube.HeightMm).ToString("0.####", CultureInfo.InvariantCulture)}x" +
                $"{Math.Min(tube.WidthMm, tube.HeightMm).ToString("0.####", CultureInfo.InvariantCulture)}x" +
                $"{tube.WallThicknessMm.ToString("0.####", CultureInfo.InvariantCulture)}",
            PipeProfileDimensions pipe =>
                $"{pipe.OutsideDiameterMm.ToString("0.####", CultureInfo.InvariantCulture)}x" +
                $"{pipe.WallThicknessMm.ToString("0.####", CultureInfo.InvariantCulture)}",

            // An I-beam carries HeightMm = depth H and WidthMm = flange width B (which may exceed H
            // on wide-flange profiles like HE100A: 96x100x8w5), so preserve H x B order explicitly.
            OpenProfileDimensions open when shape == SectionShape.IBeam =>
                $"{open.HeightMm.ToString("0.####", CultureInfo.InvariantCulture)}x" +
                $"{open.WidthMm.ToString("0.####", CultureInfo.InvariantCulture)}x" +
                $"{open.FlangeThicknessMm.ToString("0.####", CultureInfo.InvariantCulture)}" +
                (open.WebThicknessMm is { } web
                    ? "w" + web.ToString("0.####", CultureInfo.InvariantCulture)
                    : string.Empty),

            // An open profile has no wall, so its label states the extent pair plus the flange — the two
            // numbers a machinist works from. A web is appended only when there IS one, so a channel is
            // never labelled as though it were an angle of the same size.
            OpenProfileDimensions open =>
                $"{Math.Max(open.WidthMm, open.HeightMm).ToString("0.####", CultureInfo.InvariantCulture)}x" +
                $"{Math.Min(open.WidthMm, open.HeightMm).ToString("0.####", CultureInfo.InvariantCulture)}x" +
                $"{open.FlangeThicknessMm.ToString("0.####", CultureInfo.InvariantCulture)}" +
                (open.WebThicknessMm is { } web
                    ? "w" + web.ToString("0.####", CultureInfo.InvariantCulture)
                    : string.Empty),
        };

        return $"{shape} {formatted}";
    }

    internal static NestStrategy ParseStrategy(string value) =>
        value.ToLowerInvariant() switch
        {
            "ffd" or "first-fit" or "firstfitdecreasing" => NestStrategy.FirstFitDecreasing,
            "best-fit" or "bestfitdecreasing" => NestStrategy.BestFitDecreasing,
            "random" or "randomizedbestfit" or "grasp" => NestStrategy.RandomizedBestFit,
            "auto" or "autobest" or "auto-best" => NestStrategy.AutoBest,
            _ => throw new ArgumentException(
                $"unknown strategy '{value}'; expected ffd | best-fit | random | auto"),
        };
}
