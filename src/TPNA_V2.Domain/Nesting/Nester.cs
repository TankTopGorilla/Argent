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

        // PRD/governing plan: shared cuts are not in the first milestone. The flag must
        // produce a visible Unsupported result, never be ignored.
        if (job.Settings.AllowCommonCuts)
        {
            return NestOutcome.Unsupported(
                "common cuts are not implemented: a single angle is not sufficient mating proof (PRD §4)");
        }

        var definitions = job.Requests.ToDictionary(r => r.Definition.Id, r => r.Definition);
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
            NestStrategy.FirstFitDecreasing => RunJob(job, descending, FitMode.FirstFit),
            NestStrategy.BestFitDecreasing => RunJob(job, descending, FitMode.BestFit),
            NestStrategy.RandomizedBestFit => RunRandomized(job, descending, options, lengths),
            _ => throw new ArgumentOutOfRangeException(nameof(options), options.Strategy, "Unknown strategy."),
        };
    }

    private readonly record struct PlanSlot(int TubeIndex, PartInstanceId InstanceId, double StartMm, double LengthMm);

    private static NestOutcome RunJob(
        Job job,
        List<(PartInstance Instance, double Length)> order,
        FitMode mode)
    {
        var tubes = new List<TubePlan>();
        var placements = new List<PlanSlot>();
        var unplaced = ImmutableArray.CreateBuilder<UnplacedPart>();

        foreach ((PartInstance instance, double length) in order)
        {
            int chosen = -1;
            double chosenStart = 0;
            double chosenResidual = double.PositiveInfinity;

            for (int t = 0; t < tubes.Count; t++)
            {
                if (!tubes[t].TryFindStart(length, mode, out double start, out double residual))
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
                var tube = new TubePlan(
                    job.Settings.StartGapMm,
                    job.Settings.RightClampStartMm,
                    job.Settings.InterPartGapMm);
                if (!tube.TryFindStart(length, FitMode.FirstFit, out double start, out _))
                {
                    unplaced.Add(new UnplacedPart(
                        instance.Id,
                        length,
                        $"part length {length.ToString("F3", CultureInfo.InvariantCulture)} mm does not fit the usable stock span " +
                        $"{job.Settings.UsableLengthMm.ToString("F3", CultureInfo.InvariantCulture)} mm"));
                    continue;
                }

                tubes.Add(tube);
                chosen = tubes.Count - 1;
                chosenStart = start;
            }

            tubes[chosen].Add(chosenStart, length);
            placements.Add(new PlanSlot(chosen, instance.Id, chosenStart, length));
        }

        return Build(job, tubes, placements, unplaced.ToImmutable());
    }

    private static NestOutcome RunRandomized(
        Job job,
        List<(PartInstance Instance, double Length)> descending,
        NestingOptions options,
        IReadOnlyDictionary<PartInstanceId, double> lengths)
    {
        // Attempt 0 is the deterministic best-fit plan, so the randomized variant can
        // never be worse than the strategy it extends.
        NestOutcome best = RunJob(job, descending, FitMode.BestFit);
        (int Unplaced, int Stocks, double Waste) bestScore = Score(best, job, lengths);

        var attemptOrder = descending.ToList();
        for (int attempt = 1; attempt < options.RandomAttempts; attempt++)
        {
            var random = new Random(unchecked(options.Seed * 31 + attempt));
            for (int i = attemptOrder.Count - 1; i > 0; i--)
            {
                int j = random.Next(i + 1);
                (attemptOrder[i], attemptOrder[j]) = (attemptOrder[j], attemptOrder[i]);
            }

            NestOutcome candidate = RunJob(job, attemptOrder, FitMode.BestFit);
            (int Unplaced, int Stocks, double Waste) score = Score(candidate, job, lengths);
            if (score.CompareTo(bestScore) < 0)
            {
                best = candidate;
                bestScore = score;
            }
        }

        return best;
    }

    private static (int Unplaced, int Stocks, double Waste) Score(
        NestOutcome outcome,
        Job job,
        IReadOnlyDictionary<PartInstanceId, double> lengths)
    {
        if (outcome.Result is null)
            return (int.MaxValue, int.MaxValue, double.PositiveInfinity);

        double waste = 0;
        foreach (StockResult stock in outcome.Result.Stocks)
        {
            double used = stock.Placements.Sum(p => lengths[p.InstanceId])
                          + job.Settings.InterPartGapMm * Math.Max(0, stock.Placements.Length - 1);
            waste += Math.Max(0, job.Settings.UsableLengthMm - used);
        }

        return (outcome.Result.UnplacedInstanceIds.Length, outcome.Result.Stocks.Length, Math.Round(waste, 6));
    }

    private static NestOutcome Build(
        Job job,
        List<TubePlan> tubes,
        List<PlanSlot> placements,
        ImmutableArray<UnplacedPart> unplaced)
    {
        var stocks = new List<StockResult>(tubes.Count);
        for (int t = 0; t < tubes.Count; t++)
        {
            List<Placement> stockPlacements = placements
                .Where(p => p.TubeIndex == t)
                .OrderBy(p => p.StartMm)
                .Select(p => new Placement(
                    p.InstanceId,
                    PlacementTransform.StockFrame(p.StartMm),
                    commonCut: null,
                    startXMm: p.StartMm))
                .ToList();

            stocks.Add(new StockResult(stocks.Count + 1, stockPlacements));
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

        ImmutableArray<string> warnings = ImmutableArray.Create(
            "end-cut compatibility is not modelled (saw kerf, cut-plane mating, common cuts are unverified)",
            "stock-frame transforms are nominal: the part-local CAD frame is not established");

        return NestOutcome.Success(result, unplaced, warnings);
    }
}
