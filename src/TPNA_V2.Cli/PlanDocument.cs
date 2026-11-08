using System.Collections.Immutable;
using System.Text.Json;

namespace TPNA_V2.Cli;

/// <summary>The immutable view of <c>plan.json</c> that the export command consumes.</summary>
public sealed record ExportPlan(
    string Strategy,
    string Format,
    double StockLengthMm,
    ImmutableArray<PlanDefinition> Definitions,
    ImmutableArray<PlanJob> Jobs);

/// <summary>One definition: its identity, its quantity and the CAD file it was measured from.</summary>
public sealed record PlanDefinition(string Id, string Name, int Quantity, string? SourcePath, bool PlacementReady);

/// <summary>One nested job and its stocks.</summary>
public sealed record PlanJob(string Id, ImmutableArray<PlanStock> Stocks);

/// <summary>One stock bar and its ordered placements.</summary>
public sealed record PlanStock(int Index, ImmutableArray<PlanPlacement> Placements);

/// <summary>One placed instance: what it is, where it starts and how long the plan says it is.</summary>
public sealed record PlanPlacement(string InstanceId, string DefinitionId, double LengthMm, double StartMm);

/// <summary>
/// Reads the <c>plan.json</c> written by <see cref="ReportWriter"/> into <see cref="ExportPlan"/>.
///
/// <para><b>No re-recognition, no re-nesting.</b> The plan is the export's only input, so this
/// reader is where a plan that cannot be exported is rejected — before a worker is started.
/// It fails closed with a field-level <see cref="InvalidDataException"/>: a placement that
/// names an unknown definition, a placement-ready definition without a source path (every
/// plan written before export provenance existed), a non-positive or non-finite length, a
/// placement that leaves the stock, or a plan with no stock at all.</para>
///
/// <para>Keys are matched case-insensitively because the writer's key casing is a
/// serialization detail, not part of the contract.</para>
/// </summary>
public static class PlanDocument
{
    /// <summary>Absolute tolerance on the stock-containment arithmetic (mm), as in the export validator.</summary>
    private const double ContainmentEpsilonMm = 1e-6;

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

        ImmutableArray<PlanDefinition> definitions = ReadDefinitions(dto.Definitions);
        ImmutableArray<PlanJob> jobs = ReadJobs(dto.Jobs, definitions, stockLengthMm);

        if (!jobs.Any(j => !j.Stocks.IsEmpty))
            throw new InvalidDataException("plan has no stock to export");

        return new ExportPlan(strategy, format, stockLengthMm, definitions, jobs);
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
                    "(the plan predates export provenance — re-run 'tpna nest' to regenerate it)");
            }

            definitions.Add(new PlanDefinition(id, name, quantity, sourcePath, ready));
        }

        return definitions.MoveToImmutable();
    }

    private static ImmutableArray<PlanJob> ReadJobs(
        JobDto[]? source, ImmutableArray<PlanDefinition> definitions, double stockLengthMm)
    {
        if (source is null || source.Length == 0)
            throw new InvalidDataException("plan is missing 'jobs' (or it is empty)");

        var byId = definitions.ToDictionary(d => d.Id, StringComparer.Ordinal);
        var jobs = ImmutableArray.CreateBuilder<PlanJob>(source.Length);

        for (int j = 0; j < source.Length; j++)
        {
            JobDto? job = source[j];
            if (job is null)
                throw new InvalidDataException($"jobs[{j}] is null");

            string jobId = RequireText(job.Id, $"jobs[{j}].id");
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

                var placements = ImmutableArray.CreateBuilder<PlanPlacement>(stock.Placements.Length);
                for (int p = 0; p < stock.Placements.Length; p++)
                {
                    placements.Add(
                        ReadPlacement(stock.Placements[p], byId, stockWhere, p, stockLengthMm));
                }

                stocks.Add(new PlanStock(index, placements.MoveToImmutable()));
            }

            jobs.Add(new PlanJob(jobId, stocks.MoveToImmutable()));
        }

        // Skipped (zero-stock) jobs make Count < Capacity, so MoveToImmutable is not usable here.
        return jobs.ToImmutable();
    }

    private static PlanPlacement ReadPlacement(
        PlacementDto? dto,
        IReadOnlyDictionary<string, PlanDefinition> definitions,
        string stockWhere,
        int position,
        double stockLengthMm)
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
                "(the plan predates export provenance — re-run 'tpna nest' to regenerate it)")
            : dto.DefinitionId!;

        if (!definitions.TryGetValue(definitionId, out PlanDefinition? definition))
            throw new InvalidDataException($"{where} references unknown definition '{definitionId}'");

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

        double endMm = startMm + lengthMm;
        if (endMm > stockLengthMm + ContainmentEpsilonMm)
        {
            throw new InvalidDataException(
                $"{where} ends at {endMm:F6} mm, beyond the stock length {stockLengthMm:F6} mm");
        }

        return new PlanPlacement(instanceId, definitionId, lengthMm, startMm);
    }

    private static string RequireText(string? value, string field) =>
        string.IsNullOrWhiteSpace(value)
            ? throw new InvalidDataException($"plan is missing '{field}'")
            : value;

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
        public PlacementDto[]? Placements { get; set; }
    }

    private sealed class PlacementDto
    {
        public string? InstanceId { get; set; }
        public string? DefinitionId { get; set; }
        public double? LengthMm { get; set; }
        public double? StartMm { get; set; }
    }
}
