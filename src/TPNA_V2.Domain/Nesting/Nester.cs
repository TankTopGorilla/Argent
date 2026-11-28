using System.Collections.Immutable;
using System.Globalization;

namespace TPNA_V2.Domain;

/// <summary>
/// The constructive nesting core extracted from TubesT (ALGORITHM.md §3.2b/§3.5), reduced
/// to what TPNA's product allows: parts are final cut lengths, the section is proven
/// identical, so the only remaining freedom is the axial station. Whole-fit only — a part
/// is never split, because the export contract is "transformed original part solids".
///
/// <para>Pipeline: reject unsupported preconditions → sort → per part, search every open
/// stock for a legal station (interval fit, eps 1e-6) → open a new stock when none fits →
/// build and validate the plan. The validator is the gate: an invalid plan throws rather
/// than being returned.</para>
/// </summary>
public static class Nester
{
    /// <summary>Nests one job. Deterministic for a given input and options.</summary>
    public static NestOutcome Nest(Job job, NestingOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(job);
        options ??= new NestingOptions();
        if (options.RandomAttempts < 1)
            throw new ArgumentOutOfRangeException(nameof(options), "RandomAttempts must be at least 1.");
        ValidateObjective(options.Objective);

        var definitions = job.Requests.ToDictionary(r => r.Definition.Id, r => r.Definition);
        IReadOnlyList<PartAxialOrientation> allowedOrientations = EndProfileMath.AllowedOrientations(job.CrossSection);
        var ends = job.Instances.ToDictionary(
            i => i.Id,
            i =>
            {
                ImportedPartDefinition def = definitions[i.DefinitionId];
                return (
                    Left: def.LeftEnd,
                    Right: def.RightEnd,
                    LeftProfile: def.LeftProfile,
                    RightProfile: def.RightProfile,
                    AllowedOrientations: allowedOrientations);
            });
        var lengths = new Dictionary<PartInstanceId, double>();
        var missing = new SortedSet<string>(StringComparer.Ordinal);

        foreach (PartInstance instance in job.Instances)
        {
            ImportedPartDefinition definition = definitions[instance.DefinitionId];
            double? measured = definition.LengthMm;
            if (measured is double length && length > 0 && double.IsFinite(length))
                lengths[instance.Id] = length;
            else
                missing.Add(definition.Id.Value);
        }

        if (missing.Count > 0)
            return NestOutcome.Unsupported("no measured length for: " + string.Join(", ", missing));

        List<(PartInstance Instance, double Length)> descending = job.Instances
            .Select(i => (Instance: i, Length: lengths[i.Id]))
            .OrderByDescending(x => x.Length)
            .ThenBy(x => x.Instance.Id.Value, StringComparer.Ordinal)
            .ToList();

        return options.Strategy switch
        {
            NestStrategy.FirstFitDecreasing => RunJob(job, descending, FitMode.FirstFit, ends),
            NestStrategy.BestFitDecreasing => RunJob(job, descending, FitMode.BestFit, ends),
            NestStrategy.RandomizedBestFit => RunRandomized(job, descending, options, lengths, ends),
            NestStrategy.AutoBest => RunAutoBest(job, descending, options, lengths, ends),
            _ => throw new ArgumentOutOfRangeException(nameof(options), options.Strategy, "Unknown strategy."),
        };
    }

    /// <summary>
    /// Evaluates First Fit Decreasing, Best Fit Decreasing, and Randomised Best Fit on the same job
    /// and options, returning one <see cref="StrategyBenchmark"/> per constructive strategy.
    /// </summary>
    public static ImmutableArray<StrategyBenchmark> CompareAll(Job job, NestingOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(job);
        options ??= new NestingOptions();
        if (options.RandomAttempts < 1)
            throw new ArgumentOutOfRangeException(nameof(options), "RandomAttempts must be at least 1.");
        ValidateObjective(options.Objective);

        var strategies = new[]
        {
            NestStrategy.FirstFitDecreasing,
            NestStrategy.BestFitDecreasing,
            NestStrategy.RandomizedBestFit,
        };

        var builder = ImmutableArray.CreateBuilder<StrategyBenchmark>(strategies.Length);
        foreach (NestStrategy strategy in strategies)
        {
            NestOutcome outcome = Nest(job, options with { Strategy = strategy });
            builder.Add(ToBenchmark(strategy, job, outcome));
        }

        return builder.ToImmutable();
    }

    private readonly record struct PlanSlot(
        int TubeIndex, PartInstanceId InstanceId, double StartMm, double LengthMm,
        CommonCutPair? CommonCut, bool IsReversed = false, double RollDegrees = 0);

    /// <summary>One open bar: its fit state plus the length of the bar it was cut from.</summary>
    private readonly record struct AllocatedTube(TubePlan Plan, double StockLengthMm);

    private static NestOutcome RunJob(
        Job job,
        List<(PartInstance Instance, double Length)> order,
        FitMode mode,
        IReadOnlyDictionary<PartInstanceId, (EndCut Left, EndCut Right, EndProfile LeftProfile, EndProfile RightProfile, IReadOnlyList<PartAxialOrientation> AllowedOrientations)> ends)
    {
        var tubes = new List<AllocatedTube>();
        var placements = new List<PlanSlot>();
        var unplaced = ImmutableArray.CreateBuilder<UnplacedPart>();

        // What the rack still has, per declared batch. int.MaxValue stays MaxValue: an unlimited
        // batch is never counted down to a shortage.
        int[] remaining = job.Settings.Inventory.Batches.Select(b => b.Count).ToArray();

        foreach ((PartInstance instance, double length) in order)
        {
            int chosen = -1;
            double chosenStart = 0;
            double chosenResidual = double.PositiveInfinity;

            for (int t = 0; t < tubes.Count; t++)
            {
                if (!tubes[t].Plan.TryFindStart(length, mode, out double start, out double residual))
                    continue;

                if (chosen < 0 || residual < chosenResidual - LengthMath.EpsilonMm)
                {
                    chosen = t;
                    chosenStart = start;
                    chosenResidual = residual;
                }

                if (mode == FitMode.FirstFit)
                    break;
            }

            if (chosen < 0)
            {
                if (!TryOpenStock(job, remaining, length, out int batch, out AllocatedTube tube, out double start, out string reason))
                {
                    unplaced.Add(new UnplacedPart(instance.Id, length, reason));
                    continue;
                }

                if (remaining[batch] != int.MaxValue)
                    remaining[batch]--;

                tubes.Add(tube);
                chosen = tubes.Count - 1;
                chosenStart = start;
            }

            tubes[chosen].Plan.Add(chosenStart, length);
            placements.Add(new PlanSlot(chosen, instance.Id, chosenStart, length, null));
        }

        if (placements.Count > 0)
        {
            var indexById = placements
                .Select((p, i) => (p.InstanceId, Index: i))
                .ToDictionary(x => x.InstanceId, x => x.Index);
            var sequencerEnds = ends.ToDictionary(
                kvp => kvp.Key,
                kvp => (kvp.Value.Left, kvp.Value.Right, kvp.Value.LeftProfile, kvp.Value.RightProfile));

            for (int t = 0; t < tubes.Count; t++)
            {
                List<PlanSlot> stockSlots = placements
                    .Where(p => p.TubeIndex == t)
                    .OrderBy(p => p.StartMm)
                    .ToList();
                if (stockSlots.Count == 0) continue;

                MergeSlot[] arrival = stockSlots
                    .Select(p => new MergeSlot(p.InstanceId, p.StartMm, p.LengthMm, null, p.IsReversed, 0, p.RollDegrees))
                    .ToArray();

                ImmutableArray<BarSequencer.SequencedBarSlot> sequenced = BarSequencer.Sequence(
                    arrival, tubes[t].StockLengthMm, job.Settings, job.CrossSection, sequencerEnds);

                MergeSlot[] mergeInput = sequenced
                    .Select(s => new MergeSlot(s.InstanceId, s.StartMm, s.LengthMm, null, s.IsReversed, 0, s.RollDegrees))
                    .ToArray();

                ImmutableArray<MergeSlot> finalSlots = job.Settings.AllowCommonCuts && mergeInput.Length >= 2
                    ? CommonCutMerger.Merge(mergeInput, ends, job.Settings.KerfMm, job.Settings.EffectiveStartMm)
                    : mergeInput.ToImmutableArray();

                for (int i = 0; i < finalSlots.Length; i++)
                {
                    MergeSlot updated = finalSlots[i];
                    int index = indexById[updated.InstanceId];
                    placements[index] = new PlanSlot(
                        t,
                        updated.InstanceId,
                        updated.StartMm,
                        updated.LengthMm,
                        updated.CommonCut,
                        updated.IsReversed,
                        updated.RollDegrees);
                }
            }
        }

        return Build(job, tubes, placements, unplaced.ToImmutable());
    }

    /// <summary>
    /// Opens a bar from the rack. The shortest bar that can physically take the part and still has
    /// stock wins: a workshop uses the offcut before cutting a new full bar, so the preference is
    /// by bar length and never by the inventory's declaration order.
    ///
    /// <para>When nothing can be opened the reason names the shortage — every bar that could have
    /// taken the part is used up, or the part is longer than the longest bar. A part is never
    /// placed on a bar the rack does not have.</para>
    /// </summary>
    private static bool TryOpenStock(
        Job job,
        int[] remaining,
        double partLengthMm,
        out int openedBatch,
        out AllocatedTube tube,
        out double startMm,
        out string reason)
    {
        openedBatch = -1;
        tube = default;
        startMm = 0;
        reason = string.Empty;

        StockInventory inventory = job.Settings.Inventory;

        // Ascending by bar length; a stable tie-break keeps the plan deterministic when two
        // batches are (illegally) the same length.
        var feasible = new List<(int Batch, TubePlan Plan, double Start)>(inventory.Batches.Length);
        foreach (int batch in Enumerable.Range(0, inventory.Batches.Length)
                     .OrderBy(i => inventory.Batches[i].LengthMm)
                     .ThenBy(i => i))
        {
            if (!TryNewTube(job.Settings, inventory.Batches[batch].LengthMm, out TubePlan plan))
                continue;
            if (plan.TryFindStart(partLengthMm, FitMode.FirstFit, out double start, out _))
                feasible.Add((batch, plan, start));
        }

        foreach ((int batch, TubePlan plan, double start) in feasible)
        {
            if (remaining[batch] <= 0)
                continue;

            openedBatch = batch;
            tube = new AllocatedTube(plan, inventory.Batches[batch].LengthMm);
            startMm = start;
            return true;
        }

        reason = feasible.Count == 0
            ? TooLongReason(job.Settings, inventory, partLengthMm)
            : "no stock available: " + inventory.DescribeExhausted();
        return false;
    }

    /// <summary>A fresh bar of the given length, or false when the settings leave it no usable span.</summary>
    private static bool TryNewTube(JobSettings settings, double stockLengthMm, out TubePlan plan)
    {
        plan = null!;

        double usableEnd = settings.RightClampStartFor(stockLengthMm);
        if (!double.IsFinite(usableEnd) || usableEnd <= settings.EffectiveStartMm)
            return false;

        plan = new TubePlan(settings.EffectiveStartMm, usableEnd, settings.InterPartGapMm, settings.KerfMm);
        return true;
    }

    /// <summary>"This part fits no bar we have, and the longest one is N mm."</summary>
    private static string TooLongReason(JobSettings settings, StockInventory inventory, double partLengthMm)
    {
        if (inventory.IsEmpty)
            return "no stock available: " + inventory.DescribeExhausted();

        double longest = inventory.LongestMm;
        return
            $"part length {partLengthMm.ToString("F3", CultureInfo.InvariantCulture)} mm does not fit any stock: " +
            $"the longest bar is {longest.ToString("0.###", CultureInfo.InvariantCulture)} mm " +
            $"(usable span {settings.UsableLengthFor(longest).ToString("F3", CultureInfo.InvariantCulture)} mm)";
    }

    private static NestOutcome RunAutoBest(
        Job job,
        List<(PartInstance Instance, double Length)> descending,
        NestingOptions options,
        IReadOnlyDictionary<PartInstanceId, double> lengths,
        IReadOnlyDictionary<PartInstanceId, (EndCut Left, EndCut Right, EndProfile LeftProfile, EndProfile RightProfile, IReadOnlyList<PartAxialOrientation> AllowedOrientations)> ends)
    {
        NestOutcome best = RunJob(job, descending, FitMode.FirstFit, ends);
        (int Unplaced, int Stocks, double Primary, double Secondary) bestScore =
            Score(best, job, lengths, options.Objective);

        NestOutcome bestFit = RunJob(job, descending, FitMode.BestFit, ends);
        (int Unplaced, int Stocks, double Primary, double Secondary) bestFitScore =
            Score(bestFit, job, lengths, options.Objective);
        if (bestFitScore.CompareTo(bestScore) < 0)
        {
            best = bestFit;
            bestScore = bestFitScore;
        }

        NestOutcome randomized = RunRandomized(job, descending, options, lengths, ends);
        (int Unplaced, int Stocks, double Primary, double Secondary) randomizedScore =
            Score(randomized, job, lengths, options.Objective);
        if (randomizedScore.CompareTo(bestScore) < 0)
        {
            best = randomized;
        }

        return best;
    }

    private static NestOutcome RunRandomized(
        Job job,
        List<(PartInstance Instance, double Length)> descending,
        NestingOptions options,
        IReadOnlyDictionary<PartInstanceId, double> lengths,
        IReadOnlyDictionary<PartInstanceId, (EndCut Left, EndCut Right, EndProfile LeftProfile, EndProfile RightProfile, IReadOnlyList<PartAxialOrientation> AllowedOrientations)> ends)
    {
        // Attempt 0 is the deterministic best-fit plan, so the randomized variant can
        // never be worse than the strategy it extends.
        NestOutcome best = RunJob(job, descending, FitMode.BestFit, ends);
        (int Unplaced, int Stocks, double Primary, double Secondary) bestScore =
            Score(best, job, lengths, options.Objective);

        var attemptOrder = descending.ToList();
        for (int attempt = 1; attempt < options.RandomAttempts; attempt++)
        {
            var random = new Random(unchecked(options.Seed * 31 + attempt));
            for (int i = attemptOrder.Count - 1; i > 0; i--)
            {
                int j = random.Next(i + 1);
                (attemptOrder[i], attemptOrder[j]) = (attemptOrder[j], attemptOrder[i]);
            }

            NestOutcome candidate = RunJob(job, attemptOrder, FitMode.BestFit, ends);
            (int Unplaced, int Stocks, double Primary, double Secondary) score =
                Score(candidate, job, lengths, options.Objective);
            if (score.CompareTo(bestScore) < 0)
            {
                best = candidate;
                bestScore = score;
            }
        }

        return best;
    }

    private static (int Unplaced, int Stocks, double Primary, double Secondary) Score(
        NestOutcome outcome,
        Job job,
        IReadOnlyDictionary<PartInstanceId, double> lengths,
        NestObjective objective)
    {
        if (outcome.Result is null)
            return (int.MaxValue, int.MaxValue, double.PositiveInfinity, double.PositiveInfinity);

        double waste = 0;
        double maxLeftover = 0;
        foreach (StockResult stock in outcome.Result.Stocks)
        {
            double used = stock.Placements.Max(p => p.StartXMm + lengths[p.InstanceId])
                          - stock.Placements.Min(p => p.StartXMm);

            // A mixed rack wastes against each bar's own span, not the run's reference length.
            double usable = stock.StockLengthMm > 0
                ? job.Settings.UsableLengthFor(stock.StockLengthMm)
                : job.Settings.UsableLengthMm;
            double leftover = Math.Max(0, usable - used);
            waste += leftover;
            if (leftover > maxLeftover)
                maxLeftover = leftover;
        }

        double roundedWaste = Math.Round(waste, 6);
        double roundedMaxLeftover = Math.Round(maxLeftover, 6);

        return objective switch
        {
            NestObjective.MinimizeStocks =>
                (outcome.Result.UnplacedInstanceIds.Length, outcome.Result.Stocks.Length, roundedWaste, 0.0),
            NestObjective.MaximizeLongestRemnant =>
                (outcome.Result.UnplacedInstanceIds.Length, outcome.Result.Stocks.Length, -roundedMaxLeftover, roundedWaste),
            _ => throw new ArgumentOutOfRangeException(nameof(objective), objective, "Unknown objective."),
        };
    }

    private static StrategyBenchmark ToBenchmark(NestStrategy strategy, Job job, NestOutcome outcome)
    {
        if (outcome.Result is null)
        {
            return new StrategyBenchmark(
                strategy,
                Stocks: 0,
                Unplaced: job.Instances.Length,
                Utilization: 0,
                LongestRemnantMm: 0,
                TotalWasteMm: 0);
        }

        ImmutableArray<StockResult> stocks = outcome.Result.Stocks;
        double totalWaste = 0;
        double longestRemnant = 0;
        double used = 0;
        double capacity = 0;

        foreach (StockResult stock in stocks)
        {
            double usable = stock.StockLengthMm > 0
                ? job.Settings.UsableLengthFor(stock.StockLengthMm)
                : job.Settings.UsableLengthMm;
            capacity += usable;
            totalWaste += stock.LeftoverMm;
            used += Math.Max(0, usable - stock.LeftoverMm);
            if (stock.LeftoverMm > longestRemnant)
                longestRemnant = stock.LeftoverMm;
        }

        double utilization = capacity <= 0 ? 0 : used / capacity;

        return new StrategyBenchmark(
            strategy,
            Stocks: stocks.Length,
            Unplaced: outcome.Result.UnplacedInstanceIds.Length,
            Utilization: utilization,
            LongestRemnantMm: longestRemnant,
            TotalWasteMm: totalWaste);
    }

    private static void ValidateObjective(NestObjective objective)
    {
        if (objective is not (NestObjective.MinimizeStocks or NestObjective.MaximizeLongestRemnant))
            throw new ArgumentOutOfRangeException(nameof(objective), objective, "Unknown objective.");
    }

    private static NestOutcome Build(
        Job job,
        List<AllocatedTube> tubes,
        List<PlanSlot> placements,
        ImmutableArray<UnplacedPart> unplaced)
    {
        JobSettings settings = job.Settings;
        var stocks = new List<StockResult>(tubes.Count);
        for (int t = 0; t < tubes.Count; t++)
        {
            List<PlanSlot> slots = placements
                .Where(p => p.TubeIndex == t)
                .OrderBy(p => p.StartMm)
                .ToList();

            List<Placement> stockPlacements = slots
                .Select(p => new Placement(
                    p.InstanceId,
                    PlacementTransform.StockFrame(p.StartMm, p.LengthMm, p.IsReversed, p.RollDegrees),
                    p.CommonCut,
                    p.StartMm,
                    p.IsReversed,
                    p.RollDegrees))
                .ToList();

            // What the bar actually gives up: the part solids plus the real separation between
            // neighbouring stations. A merged boundary is one kerf, a separate cut is gap + kerf,
            // so the span is read from the placements, never from a stored total.
            double used = slots.Sum(s => s.LengthMm);
            for (int i = 1; i < slots.Count; i++)
                used += slots[i].StartMm - (slots[i - 1].StartMm + slots[i - 1].LengthMm);

            double stockLengthMm = tubes[t].StockLengthMm;
            double leftover = Math.Max(0, settings.UsableLengthFor(stockLengthMm) - used);
            double remnant = leftover >= settings.RemnantThresholdMm ? leftover : 0;

            stocks.Add(new StockResult(
                stocks.Count + 1,
                stockPlacements,
                stockLengthMm,
                leftover,
                remnant,
                leftover - remnant));
        }

        // The plan may never claim more bars than the rack declared: consumption is derived from
        // the stocks, so this is the one place a mis-accounted batch could hide.
        foreach (IGrouping<double, StockResult> byLength in stocks.GroupBy(s => s.StockLengthMm))
        {
            StockBatch? batch = settings.Inventory.Batches.FirstOrDefault(b => b.LengthMm == byLength.Key);
            if (batch is null)
            {
                throw new InvalidOperationException(
                    $"nesting opened a {byLength.Key} mm bar that the inventory does not declare");
            }

            if (!batch.IsUnlimited && byLength.Count() > batch.Count)
            {
                throw new InvalidOperationException(
                    $"nesting consumed {byLength.Count()} bars of {byLength.Key} mm from a batch of {batch.Count}");
            }
        }

        var placed = placements.Select(p => p.InstanceId).ToHashSet();
        var unplacedIds = job.Instances
            .Select(i => i.Id)
            .Where(id => !placed.Contains(id))
            .OrderBy(id => id.Value, StringComparer.Ordinal);

        var unplacedFromPlans = unplaced.Select(u => u.InstanceId).ToHashSet();
        if (!unplacedFromPlans.SetEquals(unplacedIds.ToHashSet()))
        {
            throw new InvalidOperationException(
                "unplaced accounting diverged: reasons and result ids disagree");
        }

        var result = new NestResult(job.Id, stocks, unplacedIds);

        ImmutableArray<string> violations = NestPlanValidator.Validate(job, result);
        if (violations.Length > 0)
        {
            throw new InvalidOperationException(
                "nesting produced an invalid plan: " + string.Join(" | ", violations));
        }

        string kerfAndTrimWarning = settings.HeadTrimMm > 0
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"kerf is modelled as separation gap + kerf; stock head trim consumes {settings.HeadTrimMm:0.###} mm + {settings.KerfMm:0.###} mm kerf = {settings.HeadTrimConsumedMm:0.###} mm at stock start")
            : "kerf is modelled as separation gap + kerf; stock ends are assumed square (no end trim)";

        ImmutableArray<string> warnings = ImmutableArray.Create(
            kerfAndTrimWarning,
            "shared cuts support square/square, parallel miter/miter, and complementary measured cope/saddle facing ends; unmeasured or non-complementary copes remain separate",
            "stock-frame transforms are nominal: the part-local CAD frame is not established");

        return NestOutcome.Success(result, unplaced, warnings);
    }
}
