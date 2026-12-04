using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.CompilerServices;
using TPNA_V2.Application;
using TPNA_V2.Domain;

[assembly: InternalsVisibleTo("TPNA_V2.Cli.Tests")]

namespace TPNA_V2.Cli;

internal static class Program
{
    /// <summary>The complete option surface; anything else is a usage error (exit 2), never ignored.</summary>
    private static readonly HashSet<string> KnownOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "--parts", "--qty", "--stock", "--stock-batch", "--remnant-min",
        "--gap", "--start-gap", "--head-trim", "--clamp", "--clamp-tail-recovery",
        "--strategy", "--objective", "--angles", "--format", "--worker", "--timeout", "--out", "--repair", "--common-cuts",
        "--kerf",
    };

    /// <summary>
    /// Options this build REMOVED, with the replacement to use instead. They are not accepted: the
    /// point is that a stale script fails loudly instead of nesting every part once and printing a
    /// plan that looks plausible while every quantity in it is wrong. The message names both the
    /// option and what replaced it, because "unknown option" alone leaves an operator guessing.
    /// </summary>
    private static readonly Dictionary<string, string> RemovedOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["--cutting-list"] =
            "the cutting list was removed; the parts directory is the part list now " +
            "(--parts <dir>) and --qty <stem>=<n> overrides a quantity",
    };

    internal static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help")
        {
            PrintUsage();
            return args.Length == 0 ? 2 : 0;
        }

        string command = args[0];
        string[] rest = args[1..];

        if (string.Equals(command, "export", StringComparison.OrdinalIgnoreCase))
        {
            if (HasHelp(rest))
            {
                ExportCommand.PrintUsage();
                return 0;
            }

            return await ExportCommand.RunAsync(rest, CancellationToken.None);
        }

        if (!string.Equals(command, "nest", StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine($"unknown command '{command}'");
            PrintUsage();
            return 2;
        }

        // `tpna nest --help` is help, not a usage error: the flag may follow the subcommand.
        if (HasHelp(rest))
        {
            PrintNestUsage();
            return 0;
        }

        try
        {
            PrototypeOptions options = ParseNest(rest);
            PrototypeResult result = await PrototypeRunner.RunAsync(options, CancellationToken.None);
            ReportWriter.Write(result, options.OutputDirectory);
            // Same directory as report.md: HTML, labels, and CSV are renderings of the same result,
            // never a second source of truth.
            HtmlReportWriter.Write(result, options.OutputDirectory, options.CutAngleDisplay);
            LabelsReportWriter.Write(result, options.OutputDirectory, options.CutAngleDisplay);
            CsvReportWriter.WriteAll(result, options.OutputDirectory, options.CutAngleDisplay);

            Console.WriteLine(
                $"stocks={result.TotalStocks} unplaced={result.TotalUnplaced} blocked={result.TotalBlocked} " +
                $"review={result.TotalReview} report={Path.Combine(options.OutputDirectory, "report.md")}");

            // 0 = clean plan, 1 = a plan exists but something needs a human, 2 = run failed.
            return result.TotalUnplaced == 0 && result.TotalReview == 0 && result.TotalBlocked == 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("error: " + ex.Message);
            return 2;
        }
    }

    /// <summary>
    /// <b>Internal, not private:</b> the seam a test can reach without running a job. Parsing is
    /// where an option can be accepted and then dropped — <c>--qty</c> was parsed into a local list
    /// before anything proved that list reached <see cref="PrototypeOptions.Quantities"/>, and a
    /// mutation that discarded it left every other test green.
    /// </summary>
    internal static PrototypeOptions ParseNest(string[] args)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var repairs = new List<string>();
        var stockBatches = new List<string>();
        var quantities = new List<string>();

        for (int i = 0; i < args.Length; i++)
        {
            string key = args[i];
            if (!key.StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException($"unexpected argument '{key}'");
            if (RemovedOptions.TryGetValue(key, out string? replacement))
                throw new ArgumentException($"unknown option '{key}': {replacement}");
            if (!KnownOptions.Contains(key))
                throw new ArgumentException($"unknown option '{key}'");
            if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException($"option '{key}' needs a value");

            string value = args[++i];
            if (key.Equals("--repair", StringComparison.OrdinalIgnoreCase))
                repairs.Add(value);
            else if (key.Equals("--stock-batch", StringComparison.OrdinalIgnoreCase))
                stockBatches.Add(value);
            else if (key.Equals("--qty", StringComparison.OrdinalIgnoreCase))
                quantities.Add(value);
            else
                values[key] = value;
        }

        ImmutableArray<PartRepairSpec> parsedRepairs = ParseRepairs(repairs);

        string Required(string name) =>
            values.TryGetValue(name, out string? value)
                ? value
                : throw new ArgumentException($"missing required option {name}");

        double Number(string name, double fallback) =>
            values.TryGetValue(name, out string? raw)
                ? double.Parse(raw, NumberStyles.Float, CultureInfo.InvariantCulture)
                : fallback;

        string format = values.TryGetValue("--format", out string? f) ? f.ToUpperInvariant() : "STEP";
        if (format is not ("STEP" or "IGES"))
            throw new ArgumentException("--format must be STEP or IGES");

        TimeSpan timeout = values.TryGetValue("--timeout", out string? t)
            ? TimeSpan.FromSeconds(double.Parse(t, NumberStyles.Float, CultureInfo.InvariantCulture))
            : TimeSpan.FromMinutes(15);

        bool commonCuts = values.TryGetValue("--common-cuts", out string? cc)
            ? bool.TryParse(cc, out bool parsed)
                ? parsed
                : throw new ArgumentException($"--common-cuts must be true or false (got '{cc}')")
            : false;

        bool clampTailRecovery = values.TryGetValue("--clamp-tail-recovery", out string? ctr)
            ? bool.TryParse(ctr, out bool parsedCtr)
                ? parsedCtr
                : throw new ArgumentException($"--clamp-tail-recovery must be true or false (got '{ctr}')")
            : false;

        double kerf = Number("--kerf", 0);
        if (!double.IsFinite(kerf) || kerf < 0)
            throw new ArgumentException("--kerf must be finite and non-negative");

        double headTrim = 0;
        if (values.TryGetValue("--head-trim", out string? headTrimRaw))
        {
            if (!double.TryParse(headTrimRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out headTrim)
                || !double.IsFinite(headTrim)
                || headTrim < 0)
            {
                throw new ArgumentException($"--head-trim must be finite and non-negative (got '{headTrimRaw}')");
            }
        }

        ImmutableArray<StockBatch> batches = ParseStockBatches(stockBatches, values);

        double remnantMin = Number("--remnant-min", 300);
        if (!double.IsFinite(remnantMin) || remnantMin < 0)
            throw new ArgumentException("--remnant-min must be finite and non-negative");

        ImmutableArray<PartQuantity> quantityOverrides = ParseQuantities(quantities);

        NestObjective objective = values.TryGetValue("--objective", out string? objRaw)
            ? ParseObjective(objRaw)
            : NestObjective.MinimizeStocks;

        CutAngleDisplayMode cutAngleDisplay = values.TryGetValue("--angles", out string? anglesRaw)
            ? ParseAngles(anglesRaw)
            : CutAngleDisplayMode.NormalVsAxis;

        return new PrototypeOptions(
            PartsDirectory: Path.GetFullPath(Required("--parts")),
            StockLengthMm: batches.IsDefaultOrEmpty ? Number("--stock", 6000) : batches.Max(b => b.LengthMm),
            StartGapMm: Number("--start-gap", 0),
            InterPartGapMm: Number("--gap", 3),
            RightClampDeadzoneMm: Number("--clamp", 0),
            Strategy: values.TryGetValue("--strategy", out string? s) ? s : "best-fit",
            Format: format,
            WorkerPath: WorkerPathResolver.Resolve(values.TryGetValue("--worker", out string? w) ? w : null),
            Timeout: timeout,
            OutputDirectory: Path.GetFullPath(values.TryGetValue("--out", out string? o) ? o : "out"),
            AllowCommonCuts: commonCuts,
            KerfMm: kerf,
            StockBatches: batches,
            RemnantThresholdMm: remnantMin,
            Quantities: quantityOverrides,
            Objective: objective,
            CutAngleDisplay: cutAngleDisplay,
            Repairs: parsedRepairs,
            HeadTrimMm: headTrim,
            AllowClampTailRecovery: clampTailRecovery);
    }

    private static NestObjective ParseObjective(string raw) =>
        raw.Trim().ToLowerInvariant() switch
        {
            "minimize-stocks" or "min-stocks" or "minimizestocks" => NestObjective.MinimizeStocks,
            "max-remnant" or "maximize-longest-remnant" or "maximizelongestremnant" => NestObjective.MaximizeLongestRemnant,
            _ => throw new ArgumentException(
                $"--objective must be minimize-stocks or max-remnant (got '{raw}')"),
        };

    private static CutAngleDisplayMode ParseAngles(string raw) =>
        raw.Trim().ToLowerInvariant() switch
        {
            "normal" or "normal-vs-axis" or "normalvsaxis" => CutAngleDisplayMode.NormalVsAxis,
            "saw" or "saw-setting" or "sawsetting" => CutAngleDisplayMode.SawSetting,
            "both" => CutAngleDisplayMode.Both,
            _ => throw new ArgumentException(
                $"--angles must be normal, saw, or both (got '{raw}')"),
        };

    /// <summary>
    /// Parses repeatable <c>--repair &lt;stem&gt;:&lt;key&gt;=&lt;value&gt;[,...]</c> specifications
    /// into typed <see cref="PartRepairSpec"/> entries backed by <see cref="ProfileCorrection"/>.
    /// Every parse or validation error names <c>--repair</c> so an operator can fix the value
    /// directly without mistaking it for an unknown flag.
    /// </summary>
    private static ImmutableArray<PartRepairSpec> ParseRepairs(List<string> raw)
    {
        if (raw.Count == 0)
            return ImmutableArray<PartRepairSpec>.Empty;

        var parsed = ImmutableArray.CreateBuilder<PartRepairSpec>(raw.Count);
        var seenParts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string spec in raw)
        {
            PartRepairSpec entry = ParseSingleRepair(spec);
            if (!seenParts.Add(entry.PartId))
            {
                throw new ArgumentException(
                    $"--repair '{entry.PartId}' is declared more than once; give one repair per part");
            }

            parsed.Add(entry);
        }

        return parsed.ToImmutable();
    }

    private static PartRepairSpec ParseSingleRepair(string spec)
    {
        int colon = spec.IndexOf(':');
        if (colon <= 0 || colon == spec.Length - 1)
        {
            throw new ArgumentException(
                "--repair must be <stem>:<key>=<value>[,...] " +
                "(e.g. \"P1:dims=40x40x4,reason=operator confirmed\"); " +
                $"got '{spec}'");
        }

        string partId = spec[..colon].Trim();
        string fieldsRaw = spec[(colon + 1)..].Trim();
        if (partId.Length == 0)
        {
            throw new ArgumentException($"--repair needs a part stem before ':' (got '{spec}')");
        }

        if (fieldsRaw.Length == 0)
        {
            throw new ArgumentException($"--repair for '{partId}' needs at least one <key>=<value> field after ':'");
        }

        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string segment in fieldsRaw.Split(','))
        {
            string trimmed = segment.Trim();
            if (trimmed.Length == 0)
            {
                throw new ArgumentException($"--repair for '{partId}' contains an empty field segment (got '{spec}')");
            }

            int eq = trimmed.IndexOf('=');
            if (eq <= 0 || eq == trimmed.Length - 1)
            {
                throw new ArgumentException(
                    $"--repair for '{partId}' field '{trimmed}' must be <key>=<value>");
            }

            string rawKey = trimmed[..eq].Trim();
            string rawValue = trimmed[(eq + 1)..].Trim();
            string key = CanonicalizeRepairKey(partId, rawKey);

            if (rawValue.Length == 0)
            {
                throw new ArgumentException(
                    $"--repair for '{partId}' key '{rawKey}' requires a non-empty value");
            }

            if (!fields.TryAdd(key, rawValue))
            {
                throw new ArgumentException(
                    $"--repair for '{partId}' specifies key '{key}' more than once");
            }
        }

        if (!fields.TryGetValue("reason", out string? reason) || string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException(
                $"--repair for '{partId}' requires reason=<text> (e.g. reason=operator confirmed)");
        }

        SectionShape? shape = fields.TryGetValue("shape", out string? shapeRaw)
            ? ParseSectionShape(partId, shapeRaw)
            : null;

        bool hasDimsShorthand = fields.TryGetValue("dims", out string? dimsRaw);
        bool hasIndividualDims =
            fields.ContainsKey("width") ||
            fields.ContainsKey("height") ||
            fields.ContainsKey("wall") ||
            fields.ContainsKey("od") ||
            fields.ContainsKey("flange") ||
            fields.ContainsKey("web") ||
            fields.ContainsKey("taper") ||
            fields.ContainsKey("clear-span");

        if (hasDimsShorthand && hasIndividualDims)
        {
            throw new ArgumentException(
                $"--repair for '{partId}' cannot combine 'dims=' with individual dimension keys");
        }

        ProfileDimensions? dimensions = null;
        if (hasDimsShorthand)
        {
            dimensions = ParseRepairDimsShorthand(partId, shape, dimsRaw!);
        }
        else if (hasIndividualDims)
        {
            dimensions = ParseRepairIndividualDimensions(partId, shape, fields);
        }

        if (shape is null && dimensions is null)
        {
            throw new ArgumentException(
                $"--repair for '{partId}' must specify shape=<family>, dimensions, or both");
        }

        try
        {
            var correction = new ProfileCorrection(shape, dimensions, reason);
            return new PartRepairSpec(partId, correction);
        }
        catch (ArgumentException ex)
        {
            throw new ArgumentException($"--repair for '{partId}': {ex.Message}", ex);
        }
    }

    private static string CanonicalizeRepairKey(string partId, string rawKey) =>
        rawKey.Trim().ToLowerInvariant() switch
        {
            "shape" => "shape",
            "dims" or "dimensions" => "dims",
            "width" or "w" => "width",
            "height" or "h" => "height",
            "wall" or "t" => "wall",
            "od" or "diameter" or "d" => "od",
            "flange" or "flange-thickness" => "flange",
            "web" or "web-thickness" => "web",
            "taper" or "taper-deg" => "taper",
            "clear-span" or "clearspan" or "span" => "clear-span",
            "reason" => "reason",
            _ => throw new ArgumentException(
                $"--repair for '{partId}' has unknown key '{rawKey}'; expected shape, dims, width, height, wall, od, flange, web, taper, clear-span, or reason"),
        };

    private static SectionShape ParseSectionShape(string partId, string raw) =>
        raw.Trim().ToLowerInvariant() switch
        {
            "rectangulartube" or "rectangular-tube" or "rect" or "rectangular" or "square" or "tube" =>
                SectionShape.RectangularTube,
            "sigmaprofile" or "sigma-profile" or "sigma" =>
                SectionShape.SigmaProfile,
            "roundpipe" or "round-pipe" or "pipe" or "round" =>
                SectionShape.RoundPipe,
            "channel" or "c-channel" or "cchannel" =>
                SectionShape.Channel,
            "angle" or "l-angle" or "langle" =>
                SectionShape.Angle,
            "ibeam" or "i-beam" or "hbeam" or "h-beam" or "ipe" or "hea" or "heb" =>
                SectionShape.IBeam,
            _ => throw new ArgumentException(
                $"--repair for '{partId}' has unknown shape '{raw}'; expected RectangularTube, SigmaProfile, RoundPipe, Channel, Angle, or IBeam"),
        };

    private static ProfileDimensions ParseRepairDimsShorthand(string partId, SectionShape? shape, string dimsRaw)
    {
        string[] parts = dimsRaw.Split(new[] { 'x', 'X' }, StringSplitOptions.TrimEntries);
        if (parts.Length == 2)
        {
            if (shape is not null && shape != SectionShape.RoundPipe)
            {
                throw new ArgumentException(
                    $"--repair for '{partId}' dims='{dimsRaw}' (<od>x<wall>) only fits RoundPipe, not '{shape}'");
            }

            decimal od = ParsePositiveDecimal(partId, "od", parts[0]);
            decimal wall = ParsePositiveDecimal(partId, "wall", parts[1]);
            return new PipeProfileDimensions(od, wall);
        }

        if (parts.Length == 3)
        {
            if (shape is not null && shape is not (SectionShape.RectangularTube or SectionShape.SigmaProfile))
            {
                throw new ArgumentException(
                    $"--repair for '{partId}' dims='{dimsRaw}' (<width>x<height>x<wall>) only fits RectangularTube or SigmaProfile, not '{shape}'");
            }

            decimal width = ParsePositiveDecimal(partId, "width", parts[0]);
            decimal height = ParsePositiveDecimal(partId, "height", parts[1]);
            decimal wall = ParsePositiveDecimal(partId, "wall", parts[2]);
            return new TubeProfileDimensions(width, height, wall);
        }

        throw new ArgumentException(
            $"--repair for '{partId}' dims='{dimsRaw}' must be <width>x<height>x<wall> for tubes " +
            "or <od>x<wall> for round pipe (use height,width,flange,[web],[taper],clear-span for open profiles)");
    }

    private static ProfileDimensions ParseRepairIndividualDimensions(
        string partId,
        SectionShape? shape,
        Dictionary<string, string> fields)
    {
        bool hasPipeKey = fields.ContainsKey("od");
        bool hasOpenKey =
            fields.ContainsKey("flange") ||
            fields.ContainsKey("web") ||
            fields.ContainsKey("taper") ||
            fields.ContainsKey("clear-span");

        if (hasPipeKey || shape == SectionShape.RoundPipe)
        {
            foreach (string disallowed in new[] { "width", "height", "flange", "web", "taper", "clear-span" })
            {
                if (fields.ContainsKey(disallowed))
                {
                    throw new ArgumentException(
                        $"--repair for '{partId}' key '{disallowed}' does not apply to RoundPipe (use od and wall)");
                }
            }

            decimal od = ParseRequiredPositiveDecimal(partId, fields, "od");
            decimal wall = ParseRequiredPositiveDecimal(partId, fields, "wall");
            return new PipeProfileDimensions(od, wall);
        }

        if (hasOpenKey || shape is SectionShape.Channel or SectionShape.Angle or SectionShape.IBeam)
        {
            foreach (string disallowed in new[] { "od", "wall" })
            {
                if (fields.ContainsKey(disallowed))
                {
                    throw new ArgumentException(
                        $"--repair for '{partId}' key '{disallowed}' does not apply to open profiles " +
                        "(use height, width, flange, optional web/taper, and clear-span)");
                }
            }

            if (shape == SectionShape.Angle && fields.ContainsKey("web"))
            {
                throw new ArgumentException(
                    $"--repair for '{partId}' Angle profiles have no web thickness; omit 'web'");
            }

            if (shape is SectionShape.Channel or SectionShape.IBeam && !fields.ContainsKey("web"))
            {
                throw new ArgumentException(
                    $"--repair for '{partId}' {shape} profiles require web=<mm>");
            }

            decimal height = ParseRequiredPositiveDecimal(partId, fields, "height");
            decimal width = ParseRequiredPositiveDecimal(partId, fields, "width");
            decimal? web = fields.TryGetValue("web", out string? webRaw)
                ? ParsePositiveDecimal(partId, "web", webRaw)
                : null;
            decimal flange = ParseRequiredPositiveDecimal(partId, fields, "flange");
            decimal taper = fields.TryGetValue("taper", out string? taperRaw)
                ? ParseDecimal(partId, "taper", taperRaw)
                : 0m;
            decimal clearSpan = ParseRequiredPositiveDecimal(partId, fields, "clear-span");
            return new OpenProfileDimensions(height, width, web, flange, taper, clearSpan);
        }

        decimal tubeWidth = ParseRequiredPositiveDecimal(partId, fields, "width");
        decimal tubeHeight = ParseRequiredPositiveDecimal(partId, fields, "height");
        decimal tubeWall = ParseRequiredPositiveDecimal(partId, fields, "wall");
        return new TubeProfileDimensions(tubeWidth, tubeHeight, tubeWall);
    }

    private static decimal ParseRequiredPositiveDecimal(
        string partId,
        Dictionary<string, string> fields,
        string key)
    {
        if (!fields.TryGetValue(key, out string? raw))
        {
            throw new ArgumentException(
                $"--repair for '{partId}' is missing required dimension key '{key}'");
        }

        return ParsePositiveDecimal(partId, key, raw);
    }

    private static decimal ParsePositiveDecimal(string partId, string key, string raw)
    {
        decimal value = ParseDecimal(partId, key, raw);
        if (value <= 0)
        {
            throw new ArgumentException(
                $"--repair for '{partId}' key '{key}' must be strictly positive (got '{raw}')");
        }

        return value;
    }

    private static decimal ParseDecimal(string partId, string key, string raw)
    {
        const NumberStyles Style = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
        if (!decimal.TryParse(raw, Style, CultureInfo.InvariantCulture, out decimal value))
        {
            throw new ArgumentException(
                $"--repair for '{partId}' key '{key}' must be a valid decimal number (got '{raw}')");
        }

        return value;
    }

    /// <summary>
    /// <c>--qty &lt;stem&gt;=&lt;n&gt;</c>, once per part. The stem is a file name without its
    /// extension — the only stable key a parts folder gives us — and <c>0</c> means SKIP: the part is
    /// discovered but not requested.
    ///
    /// <para>Every malformed spec names <c>--qty</c> itself. A value error that read as
    /// "unknown option '--qty'" would send an operator looking for a different flag.</para>
    /// </summary>
    private static ImmutableArray<PartQuantity> ParseQuantities(List<string> raw)
    {
        if (raw.Count == 0)
            return default;

        var parsed = ImmutableArray.CreateBuilder<PartQuantity>(raw.Count);
        foreach (string spec in raw)
        {
            int separator = spec.LastIndexOf('=');
            if (separator <= 0 || separator == spec.Length - 1)
            {
                throw new ArgumentException(
                    $"--qty must be <stem>=<n> (e.g. \"P1-C channel 80 X 8 x 860=6\"); got '{spec}'");
            }

            string stem = spec[..separator].Trim();
            string number = spec[(separator + 1)..].Trim();

            if (stem.Length == 0)
            {
                throw new ArgumentException($"--qty needs a part stem before '=' (got '{spec}')");
            }

            if (!int.TryParse(number, NumberStyles.Integer, CultureInfo.InvariantCulture, out int quantity)
                || quantity < 0)
            {
                throw new ArgumentException(
                    $"--qty quantity for '{stem}' must be a whole number of pieces, 0 or more " +
                    $"(0 skips the part); got '{number}'");
            }

            // Declared here, not only in PartDirectory.Select: a duplicate is a command-line
            // mistake the operator can fix, and saying so before any discovery is cheaper.
            if (parsed.Any(q => string.Equals(q.Stem, stem, StringComparison.OrdinalIgnoreCase)))
            {
                throw new ArgumentException(
                    $"--qty '{stem}' is declared more than once; give one number per part");
            }

            parsed.Add(new PartQuantity(stem, quantity));
        }

        return parsed.ToImmutable();
    }

    /// <summary>
    /// <c>--stock-batch 6000x4</c> declares four 6 m bars; <c>--stock-batch 6000</c> declares the
    /// length with no count, which is the unlimited default. The flag repeats, once per length.
    /// </summary>
    private static ImmutableArray<StockBatch> ParseStockBatches(
        List<string> raw, Dictionary<string, string> values)
    {
        if (raw.Count == 0)
            return default;

        if (values.ContainsKey("--stock"))
        {
            throw new ArgumentException(
                "--stock and --stock-batch cannot be combined: --stock is the unlimited single-length " +
                "shorthand, --stock-batch declares what is on the rack");
        }

        var batches = ImmutableArray.CreateBuilder<StockBatch>(raw.Count);
        foreach (string spec in raw)
        {
            string[] parts = spec.Split('x', 'X', '*');
            if (parts.Length > 2
                || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double length))
            {
                throw new ArgumentException(
                    $"--stock-batch must be <length>x<count> (e.g. 6000x4) or <length> for unlimited (got '{spec}')");
            }

            if (!double.IsFinite(length) || length <= 0)
                throw new ArgumentException($"--stock-batch length must be finite and positive (got '{spec}')");

            int count = int.MaxValue;
            if (parts.Length == 2)
            {
                if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out count)
                    || count < 1)
                {
                    throw new ArgumentException(
                        $"--stock-batch count must be a positive integer (got '{spec}')");
                }
            }

            batches.Add(new StockBatch(length, count));
        }

        // The rack itself rejects two rows of the same length; name the option that caused it.
        try
        {
            _ = new StockInventory(batches);
        }
        catch (ArgumentException ex)
        {
            throw new ArgumentException("--stock-batch " + ex.Message);
        }

        return batches.ToImmutable();
    }

    private static void PrintUsage()
    {
        PrintNestUsage();
        Console.WriteLine();
        ExportCommand.PrintUsage();
    }

    /// <summary>True when a help flag appears anywhere after the command word.</summary>
    private static bool HasHelp(string[] arguments) =>
        arguments.Any(a =>
            string.Equals(a, "-h", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a, "--help", StringComparison.OrdinalIgnoreCase));

    private static void PrintNestUsage()
    {
        Console.WriteLine(
            """
            tpna nest — nest the parts in a directory against measured CAD files

            Required:
              --parts <dir>            directory searched (recursively) for the STEP/IGES parts.
                                       Every part found is nested once.

            Optional:
              --qty <stem>=<n>         pieces of one part, repeatable. <stem> is a file name without
                                       its extension, e.g. --qty "P1-C channel 80 X 8 x 860=6".
                                       --qty <stem>=0 SKIPS that part.
              --repair <spec>          profile correction for one part, repeatable. Syntax:
                                       <stem>:<key>=<value>[,...] with reason=<text> and shape=<family>
                                       (RectangularTube|SigmaProfile|RoundPipe|Channel|Angle|IBeam)
                                       and/or dimensions (dims=<W>x<H>x<wall> | dims=<OD>x<wall>, or
                                       width/height/wall, od/wall, height/width/flange/[web]/[taper]/clear-span).
                                       Validated against the measured solid within 0.05 mm.
              --stock <mm>             stock length, unlimited supply (default 6000)
              --stock-batch <l>x<n>    what is on the rack, once per length (e.g. 6000x4 12000x2);
                                       <l> alone means unlimited. Cannot be combined with --stock.
              --remnant-min <mm>       shortest leftover that goes back on the rack as an offcut
                                       (default 300); shorter leftovers are waste
              --gap <mm>               inter-part gap (default 3)
              --kerf <mm>              cut width removed at every cut (default 0)
              --start-gap <mm>         start clearance (default 0)
              --head-trim <mm>         stock start facing/trim allowance (default 0; consumes trim + kerf when > 0)
              --clamp <mm>             right clamp deadzone (default 0)
              --clamp-tail-recovery <bool>
                                       reclaim the right clamp deadzone with a clean 90° tail piece flush
                                       at stock end (default false)
              --common-cuts <bool>     share one cut between square-ended neighbours (default false)
              --strategy <name>        ffd | best-fit | random | auto (default best-fit)
              --objective <name>       minimize-stocks | max-remnant (default minimize-stocks)
              --angles <mode>          normal | saw | both cut angle display (default normal)
              --format <STEP|IGES>     input format (default STEP)
              --worker <exe>           recognition worker (default: repo Release build)
              --timeout <seconds>      per-batch worker budget (default 900)
              --out <dir>              report directory (default ./out)

            Exit codes: 0 clean, 1 plan produced but review/unplaced items exist, 2 run failed.
            """);
    }
}
