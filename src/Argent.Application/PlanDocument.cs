using System.Collections.Immutable;
using System.Text.Json;

namespace Argent.Application;

/// <summary>The immutable view of <c>plan.json</c> that the export command consumes.</summary>
public sealed record ExportPlan(
    string Strategy,
    string Format,
    double StockLengthMm,
    double StartGapMm,
    double InterPartGapMm,
    double RightClampDeadzoneMm,
    ImmutableArray<PlanDefinition> Definitions,
    ImmutableArray<PlanJob> Jobs,
    double KerfMm = 0,
    double HeadTrimMm = 0,
    bool AllowClampTailRecovery = false)
{
    public double HeadTrimConsumedMm => HeadTrimMm > 0 ? HeadTrimMm + KerfMm : 0.0;

    public double EffectiveStartMm => StartGapMm + HeadTrimConsumedMm;
}

/// <summary>One definition: its identity, its quantity and the CAD file it was measured from.</summary>
public sealed record PlanDefinition(string Id, string Name, int Quantity, string? SourcePath, bool PlacementReady);

/// <summary>One nested job and its stocks.</summary>
public sealed record PlanJob(string Id, ImmutableArray<PlanStock> Stocks);

/// <summary>One stock bar and its ordered placements.</summary>
public sealed record PlanStock(int Index, ImmutableArray<PlanPlacement> Placements, double StockLengthMm = 0);

/// <summary>One placed instance: what it is, where it starts, how long the plan says it is, whether it is flipped 180°, any shared-cut profile advance, any axial roll angle, tail-piece flag, and optional verified left common-cut partner.</summary>
public sealed record PlanPlacement(
    string InstanceId,
    string DefinitionId,
    double LengthMm,
    double StartMm,
    bool IsReversed = false,
    double ProfileAdvanceMm = 0,
    double RollDegrees = 0,
    bool IsTailPiece = false,
    string? CommonCutPartnerId = null);

/// <summary>
/// Reads the <c>plan.json</c> written by <see cref="ReportWriter"/> into <see cref="ExportPlan"/>.
///
/// <para><b>No re-recognition, no re-nesting.</b> The plan is the export's only input, so this
/// reader is where a plan that cannot be exported is rejected — before a worker is started.
/// It fails closed with a field-level <see cref="InvalidDataException"/>: a placement that
/// names an unknown definition, a placement-ready definition without a source path (every
/// plan written before export provenance existed), a non-positive or non-finite length, a
/// placement that leaves the usable window (the start gap, the stock length or the right
/// clamp deadzone), two parts closer than the inter-part gap plus the kerf (or than one kerf
/// where the cut is shared), a shared-cut partner that is not the left neighbour, one
/// instance twice on the same stock, or a plan with no stock at all. A job with no stocks is
/// not a failure: every part of it was too long to fit, so it is skipped with a warning.</para>
///
/// <para>Keys are matched case-insensitively because the writer's key casing is a
/// serialization detail, not part of the contract.</para>
/// </summary>
public static class PlanDocument
{
    /// <summary>Absolute tolerance on the stock-containment arithmetic (mm), absorbing multi-term plan.json rounding drift.</summary>
    private const double ContainmentEpsilonMm = 5e-6;

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>
    /// Loads and validates one plan. Throws <see cref="FileNotFoundException"/> when the file
    /// is missing and <see cref="InvalidDataException"/> when the plan cannot be exported.
    /// </summary>
    public static ExportPlan Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        string full = Path.GetFullPath(path);
        if (!File.Exists(full))
            throw new FileNotFoundException($"plan not found: {full}", full);

        // File.ReadAllText honours a byte-order mark, which the writer emits.
        string text = File.ReadAllText(full);
        PlanDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<PlanDto>(text, ReadOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"plan '{full}' is not valid JSON: {ex.Message}", ex);
        }

        if (dto is null)
            throw new InvalidDataException($"plan '{full}' is empty");

        SettingsDto settings = dto.Settings
            ?? throw new InvalidDataException("plan is missing 'settings'");

        string strategy = RequireText(settings.Strategy, "settings.strategy");
        string format = RequireText(settings.Format, "settings.format");

        double stockLengthMm = settings.StockLengthMm
            ?? throw new InvalidDataException("plan is missing 'settings.stockLengthMm'");
        if (!double.IsFinite(stockLengthMm) || stockLengthMm <= 0)
        {
            throw new InvalidDataException(
                $"'settings.stockLengthMm' must be finite and positive (got {stockLengthMm})");
        }

        // The three gaps are part of the plan's contract, not decoration: the export re-checks
        // the same usable window the nester used. A plan written before they were recorded has
        // no gap setting, and zero is the shape those plans were nested with.
        double startGapMm = ReadGap(settings.StartGapMm, "settings.startGapMm");
        double interPartGapMm = ReadGap(settings.InterPartGapMm, "settings.interPartGapMm");
        double rightClampDeadzoneMm = ReadGap(settings.RightClampDeadzoneMm, "settings.rightClampDeadzoneMm");
        // A plan written before kerf or head trim was recorded has no key at all; zero is the
        // width those plans were nested with.
        double kerfMm = ReadGap(settings.KerfMm, "settings.kerfMm");
        double headTrimMm = ReadGap(settings.HeadTrimMm, "settings.headTrimMm");
        bool allowClampTailRecovery = settings.AllowClampTailRecovery ?? false;

        var window = new StockWindow(
            stockLengthMm, startGapMm, interPartGapMm, rightClampDeadzoneMm, kerfMm, headTrimMm, allowClampTailRecovery);

        ImmutableArray<PlanDefinition> definitions = ReadDefinitions(dto.Definitions);
        ImmutableArray<PlanJob> jobs = ReadJobs(dto.Jobs, definitions, window);

        if (!jobs.Any(j => !j.Stocks.IsEmpty))
            throw new InvalidDataException("plan has no stock to export");

        return new ExportPlan(
            strategy, format, stockLengthMm, startGapMm, interPartGapMm, rightClampDeadzoneMm,
            definitions, jobs, kerfMm, headTrimMm, allowClampTailRecovery);
    }

    private static double ReadGap(double? value, string field)
    {
        double gap = value ?? 0;
        if (!double.IsFinite(gap) || gap < 0)
            throw new InvalidDataException($"'{field}' must be finite and non-negative (got {gap})");

        return gap;
    }

    private static ImmutableArray<PlanDefinition> ReadDefinitions(DefinitionDto[]? source)
    {
        if (source is null || source.Length == 0)
            throw new InvalidDataException("plan is missing 'definitions' (or it is empty)");

        var definitions = ImmutableArray.CreateBuilder<PlanDefinition>(source.Length);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < source.Length; i++)
        {
            DefinitionDto? dto = source[i];
            if (dto is null)
                throw new InvalidDataException($"definitions[{i}] is null");

            string id = RequireText(dto.Id, $"definitions[{i}].id");
            if (!seen.Add(id))
                throw new InvalidDataException($"definition '{id}' appears more than once");

            string name = string.IsNullOrWhiteSpace(dto.Name) ? id : dto.Name!;
            int quantity = dto.Quantity
                ?? throw new InvalidDataException($"definition '{id}': 'quantity' is missing");
            if (quantity < 0)
                throw new InvalidDataException($"definition '{id}': 'quantity' is negative ({quantity})");

            bool ready = dto.PlacementReady ?? false;
            string? sourcePath = string.IsNullOrWhiteSpace(dto.SourcePath) ? null : dto.SourcePath;

            if (sourcePath is not null && !Path.IsPathFullyQualified(sourcePath))
            {
                throw new InvalidDataException(
                    $"definition '{id}': 'sourcePath' is not an absolute path ('{sourcePath}')");
            }

            if (ready && sourcePath is null)
            {
                throw new InvalidDataException(
                    $"definition '{id}' is placement-ready but has no sourcePath " +
                    "(the plan predates export provenance — re-run 'argent nest' to regenerate it)");
            }

            definitions.Add(new PlanDefinition(id, name, quantity, sourcePath, ready));
        }

        return definitions.MoveToImmutable();
    }

    private static ImmutableArray<PlanJob> ReadJobs(
        JobDto[]? source, ImmutableArray<PlanDefinition> definitions, StockWindow window)
    {
        if (source is null || source.Length == 0)
            throw new InvalidDataException("plan is missing 'jobs' (or it is empty)");

        var byId = definitions.ToDictionary(d => d.Id, StringComparer.Ordinal);
        var jobs = ImmutableArray.CreateBuilder<PlanJob>(source.Length);
        var seenJobIds = new HashSet<string>(StringComparer.Ordinal);

        for (int j = 0; j < source.Length; j++)
        {
            JobDto? job = source[j];
            if (job is null)
                throw new InvalidDataException($"jobs[{j}] is null");

            string jobId = RequireText(job.Id, $"jobs[{j}].id");
            if (!seenJobIds.Add(jobId))
                throw new InvalidDataException($"job '{jobId}' appears more than once");
            string where = $"job '{jobId}'";

            if (job.Stocks is null || job.Stocks.Length == 0)
            {
                // A zero-stock job is a normal outcome, not a broken plan: every part of this
                // job was too long to fit, so nothing was placed. The rest of the plan is
                // still exportable; the plan-level check below still refuses a plan whose
                // every job is empty.
                Console.Error.WriteLine($"warning: job '{jobId}' has no stocks; skipped");
                continue;
            }

            var stocks = ImmutableArray.CreateBuilder<PlanStock>(job.Stocks.Length);
            var seenIndexes = new HashSet<int>();
            for (int s = 0; s < job.Stocks.Length; s++)
            {
                StockDto? stock = job.Stocks[s];
                if (stock is null)
                    throw new InvalidDataException($"{where}: stocks[{s}] is null");

                int index = stock.Index
                    ?? throw new InvalidDataException($"{where}: stocks[{s}].index is missing");
                if (!seenIndexes.Add(index))
                    throw new InvalidDataException($"{where}: stock index {index} appears more than once");

                string stockWhere = $"{where} stock {index}";
                if (stock.Placements is null || stock.Placements.Length == 0)
                    throw new InvalidDataException($"{stockWhere}: no placements");

                if (stock.StockLengthMm is double specified && (!double.IsFinite(specified) || specified <= 0))
                {
                    throw new InvalidDataException(
                        FormattableString.Invariant(
                            $"{stockWhere}: 'stockLengthMm' must be finite and positive (got {specified})"));
                }

                double stockLength = stock.StockLengthMm ?? window.StockLengthMm;
                StockWindow stockWindow = window with { StockLengthMm = stockLength };

                stocks.Add(new PlanStock(
                    index, ReadStockPlacements(stock.Placements, byId, stockWhere, stockWindow), stockLength));
            }

            jobs.Add(new PlanJob(jobId, stocks.MoveToImmutable()));
        }

        // Skipped (zero-stock) jobs make Count < Capacity, so MoveToImmutable is not usable here.
        return jobs.ToImmutable();
    }

    /// <summary>
    /// Reads one stock's placements and enforces what an export needs to be physical: no
    /// instance twice on the same bar, and the separation a real cut leaves behind. Two
    /// separately cut neighbours need the inter-part gap plus one kerf; a boundary whose cut is
    /// shared needs one kerf, and its partner must be the placement immediately to its left —
    /// the plan records a shared cut once, on the right-hand placement. The result is ordered by
    /// start, so a hand-edited file cannot put the machine's cut sequence out of order.
    /// </summary>
    private static ImmutableArray<PlanPlacement> ReadStockPlacements(
        PlacementDto[] source,
        IReadOnlyDictionary<string, PlanDefinition> definitions,
        string stockWhere,
        StockWindow window)
    {
        var placements = new List<(PlanPlacement Placement, string? CommonCutPartnerId)>(source.Length);
        for (int p = 0; p < source.Length; p++)
        {
            PlacementDto? dto = source[p];
            PlanPlacement placement = ReadPlacement(dto, definitions, stockWhere, p, window);
            // ReadPlacement rejects a null entry, so dto is non-null here.
            placements.Add((placement, dto!.CommonCutPartnerId));
        }

        (PlanPlacement Placement, string? CommonCutPartnerId)[] ordered = placements
            .OrderBy(entry => entry.Placement.StartMm)
            .ToArray();

        var seenInstances = new HashSet<string>(StringComparer.Ordinal);
        foreach ((PlanPlacement placement, _) in ordered)
        {
            if (!seenInstances.Add(placement.InstanceId))
            {
                throw new InvalidDataException(
                    $"{stockWhere}: placement '{placement.InstanceId}' appears more than once");
            }
        }

        for (int i = 0; i < ordered.Length; i++)
        {
            if (ordered[i].Placement.IsTailPiece && i != ordered.Length - 1)
            {
                throw new InvalidDataException(
                    $"{stockWhere}: tail piece '{ordered[i].Placement.InstanceId}' must be the last placement on the stock");
            }
        }

        for (int i = 1; i < ordered.Length; i++)
        {
            PlanPlacement previous = ordered[i - 1].Placement;
            PlanPlacement current = ordered[i].Placement;
            string? commonCutPartnerId = ordered[i].CommonCutPartnerId;

            double actual = current.StartMm - (previous.StartMm + previous.LengthMm);
            double required;
            if (commonCutPartnerId is null)
            {
                // A separately cut boundary may still interlock ("tuck"): the current part's left
                // end nests into the previous part's right end by -ProfileAdvanceMm. Only a
                // non-positive advance is physical here, and it can never swallow either part.
                double profileAdvance = current.ProfileAdvanceMm;
                if (!double.IsFinite(profileAdvance) || profileAdvance > 0)
                {
                    throw new InvalidDataException(FormattableString.Invariant(
                        $"{stockWhere}: placement '{current.InstanceId}' has profileAdvanceMm {profileAdvance:F6} on a separately cut boundary; only a non-positive (interlocking) advance is allowed without a shared cut"));
                }

                if (profileAdvance <= -previous.LengthMm || profileAdvance <= -current.LengthMm)
                {
                    throw new InvalidDataException(FormattableString.Invariant(
                        $"{stockWhere}: placement '{current.InstanceId}' has profileAdvanceMm {profileAdvance:F6}, deeper than its own length {current.LengthMm:F6} mm or the previous part '{previous.InstanceId}' length {previous.LengthMm:F6} mm"));
                }

                required = profileAdvance + window.InterPartGapMm + window.KerfMm;
            }
            else
            {
                if (!double.IsFinite(current.ProfileAdvanceMm))
                {
                    throw new InvalidDataException(FormattableString.Invariant(
                        $"{stockWhere}: placement '{current.InstanceId}' has non-finite profileAdvanceMm ({current.ProfileAdvanceMm})"));
                }

                double profileAdvance = current.ProfileAdvanceMm < 0 ? current.ProfileAdvanceMm : 0;
                if (profileAdvance <= -previous.LengthMm || profileAdvance <= -current.LengthMm)
                {
                    throw new InvalidDataException(FormattableString.Invariant(
                        $"{stockWhere}: placement '{current.InstanceId}' has profileAdvanceMm {profileAdvance:F6}, deeper than its own length {current.LengthMm:F6} mm or the previous part '{previous.InstanceId}' length {previous.LengthMm:F6} mm"));
                }

                required = profileAdvance + window.KerfMm;
            }

            if (actual < required - ContainmentEpsilonMm)
            {
                throw new InvalidDataException(
                    $"{stockWhere}: placement '{current.InstanceId}' starts {actual:F6} mm after the previous part, " +
                    $"below the required {required:F6} mm");
            }

            if (commonCutPartnerId is not null && commonCutPartnerId != previous.InstanceId)
            {
                throw new InvalidDataException(
                    $"{stockWhere}: placement '{current.InstanceId}' names shared-cut partner '{commonCutPartnerId}' " +
                    $"but its left neighbour is '{previous.InstanceId}'");
            }
        }

        // The first placement has no left neighbour, so it can neither share a cut nor interlock:
        // its advance is clamped to 0. A later separately cut boundary keeps its verified
        // non-positive (tuck) advance — the export grants exactly that much overlap and no more —
        // and never carries a partner id, so the toolpath never merges its two cuts. The
        // verified left-neighbour partner id is attached only on shared boundaries (i > 0).
        var sanitized = ImmutableArray.CreateBuilder<PlanPlacement>(ordered.Length);
        for (int i = 0; i < ordered.Length; i++)
        {
            PlanPlacement placement = ordered[i].Placement;
            string? verifiedPartnerId = i > 0 ? ordered[i].CommonCutPartnerId : null;
            if (verifiedPartnerId is null)
            {
                double keptAdvance = i > 0 ? placement.ProfileAdvanceMm : 0;
                if (placement.ProfileAdvanceMm != keptAdvance || placement.CommonCutPartnerId is not null)
                    placement = placement with { ProfileAdvanceMm = keptAdvance, CommonCutPartnerId = null };
            }
            else if (!string.Equals(placement.CommonCutPartnerId, verifiedPartnerId, StringComparison.Ordinal))
            {
                placement = placement with { CommonCutPartnerId = verifiedPartnerId };
            }

            sanitized.Add(placement);
        }

        return sanitized.MoveToImmutable();
    }

    private static PlanPlacement ReadPlacement(
        PlacementDto? dto,
        IReadOnlyDictionary<string, PlanDefinition> definitions,
        string stockWhere,
        int position,
        StockWindow window)
    {
        if (dto is null)
            throw new InvalidDataException($"{stockWhere}: placements[{position}] is null");

        string instanceId = string.IsNullOrWhiteSpace(dto.InstanceId)
            ? $"placements[{position}]"
            : dto.InstanceId!;
        string where = $"{stockWhere}: placement '{instanceId}'";

        string definitionId = string.IsNullOrWhiteSpace(dto.DefinitionId)
            ? throw new InvalidDataException(
                $"{where} has no definitionId " +
                "(the plan predates export provenance — re-run 'argent nest' to regenerate it)")
            : dto.DefinitionId!;

        if (!definitions.TryGetValue(definitionId, out PlanDefinition? definition))
            throw new InvalidDataException($"{where} references unknown definition '{definitionId}'");

        if (!definition.PlacementReady)
        {
            throw new InvalidDataException(
                $"{where}: definition '{definitionId}' is not placement-ready (blocked or requires review)");
        }

        if (definition.SourcePath is null)
            throw new InvalidDataException($"{where}: definition '{definitionId}' has no sourcePath");

        double lengthMm = dto.LengthMm
            ?? throw new InvalidDataException($"{where}: 'lengthMm' is missing");
        double startMm = dto.StartMm
            ?? throw new InvalidDataException($"{where}: 'startMm' is missing");

        if (!double.IsFinite(lengthMm) || lengthMm <= 0)
            throw new InvalidDataException($"{where}: length must be finite and positive (got {lengthMm})");

        if (!double.IsFinite(startMm) || startMm < 0)
            throw new InvalidDataException($"{where}: start must be finite and non-negative (got {startMm})");

        if (startMm < window.EffectiveStartMm - ContainmentEpsilonMm)
        {
            if (window.HeadTrimMm > 0)
            {
                throw new InvalidDataException(FormattableString.Invariant(
                    $"{where} starts at {startMm:F6} mm, inside the start clearance + head trim zone ({window.EffectiveStartMm:F6} mm = start gap {window.StartGapMm:F6} mm + head trim {window.HeadTrimMm:F6} mm + kerf {window.KerfMm:F6} mm)"));
            }

            throw new InvalidDataException(
                $"{where} starts at {startMm:F6} mm, inside the start gap " +
                $"({window.StartGapMm:F6} mm)");
        }

        double usableEndMm = window.UsableEndMm;
        double endMm = startMm + lengthMm;
        bool isTailPiece = dto.IsTailPiece ?? false;
        if (isTailPiece)
        {
            if (!window.AllowClampTailRecovery || window.RightClampDeadzoneMm <= 0)
            {
                throw new InvalidDataException(
                    $"{where} is marked as a clamp tail piece, but clamp tail recovery is not enabled with a positive right clamp deadzone");
            }

            if (Math.Abs(endMm - window.StockLengthMm) > ContainmentEpsilonMm)
            {
                throw new InvalidDataException(
                    $"{where} is a tail piece ending at {endMm:F6} mm, not flush with stock length {window.StockLengthMm:F6} mm");
            }

            if (startMm > usableEndMm + ContainmentEpsilonMm)
            {
                throw new InvalidDataException(
                    $"{where} is a tail piece starting at {startMm:F6} mm, inside the right clamp deadzone starting at {usableEndMm:F6} mm");
            }
        }
        else if (endMm > usableEndMm + ContainmentEpsilonMm)
        {
            throw new InvalidDataException(
                $"{where} ends at {endMm:F6} mm, beyond the usable stock length {usableEndMm:F6} mm " +
                $"(stock {window.StockLengthMm:F6} mm minus the right clamp deadzone " +
                $"{window.RightClampDeadzoneMm:F6} mm)");
        }

        double profileAdvanceMm = dto.ProfileAdvanceMm ?? 0;
        if (!double.IsFinite(profileAdvanceMm))
            throw new InvalidDataException($"{where}: profileAdvanceMm must be finite (got {profileAdvanceMm})");

        double rollDegrees = dto.RollDegrees ?? 0;
        if (!double.IsFinite(rollDegrees))
            throw new InvalidDataException($"{where}: rollDegrees must be finite (got {rollDegrees})");

        return new PlanPlacement(
            instanceId,
            definitionId,
            lengthMm,
            startMm,
            dto.Reversed ?? false,
            profileAdvanceMm,
            rollDegrees,
            isTailPiece);
    }

    private static string RequireText(string? value, string field) =>
        string.IsNullOrWhiteSpace(value)
            ? throw new InvalidDataException($"plan is missing '{field}'")
            : value;

    /// <summary>
    /// The usable window one stock offers, as the plan records it: the machine cannot use
    /// <c>[0, StartGapMm)</c> nor <c>(StockLengthMm - RightClampDeadzoneMm, StockLengthMm]</c>,
    /// and two parts on the same stock must be at least <see cref="InterPartGapMm"/> plus
    /// <see cref="KerfMm"/> apart — or <see cref="KerfMm"/> apart where one cut is shared.
    /// </summary>
    private readonly record struct StockWindow(
        double StockLengthMm,
        double StartGapMm,
        double InterPartGapMm,
        double RightClampDeadzoneMm,
        double KerfMm,
        double HeadTrimMm = 0,
        bool AllowClampTailRecovery = false)
    {
        public double HeadTrimConsumedMm => HeadTrimMm > 0 ? HeadTrimMm + KerfMm : 0.0;

        public double EffectiveStartMm => StartGapMm + HeadTrimConsumedMm;

        public double UsableEndMm => StockLengthMm - RightClampDeadzoneMm;
    }

    // Mirrors of the writer's shape. Only the members the export needs are modelled; every
    // other key in plan.json is ignored, so the report can grow without breaking export.
    private sealed class PlanDto
    {
        public SettingsDto? Settings { get; set; }
        public DefinitionDto[]? Definitions { get; set; }
        public JobDto[]? Jobs { get; set; }
    }

    private sealed class SettingsDto
    {
        public string? Strategy { get; set; }
        public string? Format { get; set; }
        public double? StockLengthMm { get; set; }
        public double? StartGapMm { get; set; }
        public double? InterPartGapMm { get; set; }
        public double? RightClampDeadzoneMm { get; set; }
        public double? KerfMm { get; set; }
        public double? HeadTrimMm { get; set; }
        public bool? AllowClampTailRecovery { get; set; }
    }

    private sealed class DefinitionDto
    {
        public string? Id { get; set; }
        public string? Name { get; set; }
        public int? Quantity { get; set; }
        public string? SourcePath { get; set; }
        public bool? PlacementReady { get; set; }
    }

    private sealed class JobDto
    {
        public string? Id { get; set; }
        public StockDto[]? Stocks { get; set; }
    }

    private sealed class StockDto
    {
        public int? Index { get; set; }
        public double? StockLengthMm { get; set; }
        public PlacementDto[]? Placements { get; set; }
    }

    private sealed class PlacementDto
    {
        public string? InstanceId { get; set; }
        public string? DefinitionId { get; set; }
        public double? LengthMm { get; set; }
        public double? StartMm { get; set; }

        /// <summary>The left neighbour this boundary shares its cut with, when the nester merged it.</summary>
        public string? CommonCutPartnerId { get; set; }

        /// <summary>True when the placement is flipped 180° about stock +Z.</summary>
        public bool? Reversed { get; set; }

        /// <summary>Right-handed axial roll angle (degrees) applied about stock +X before optional Z-flip.</summary>
        public double? RollDegrees { get; set; }

        /// <summary>Verified profile advance on a shared miter boundary (mm; negative recovers miter overlap).</summary>
        public double? ProfileAdvanceMm { get; set; }

        /// <summary>True when this placement is a clamp-tail-recovered part flush at the stock end.</summary>
        public bool? IsTailPiece { get; set; }
    }
}
