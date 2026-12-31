using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Argent.Domain;

namespace Argent.Application;

/// <summary>
/// Writes the two prototype deliverables: <c>report.md</c> (operator-readable) and
/// <c>plan.json</c> (machine-readable). Both are deterministic: no timestamps inside the
/// tables, invariant number formatting.
/// </summary>
public static class ReportWriter
{
    public static void Write(PrototypeResult result, string outputDirectory)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        Directory.CreateDirectory(outputDirectory);

        File.WriteAllText(Path.Combine(outputDirectory, "report.md"), Markdown(result), Encoding.UTF8);
        File.WriteAllText(Path.Combine(outputDirectory, "plan.json"), Json(result), Encoding.UTF8);
    }

    private static string Markdown(PrototypeResult result)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Argent — nesting report");
        sb.AppendLine();
        sb.AppendLine($"- stocks: **{result.TotalStocks}**");
        sb.AppendLine($"- placed: **{result.TotalPlaced}**");
        sb.AppendLine($"- unplaced instances: **{result.TotalUnplaced}**");
        sb.AppendLine($"- blocked instances: **{result.TotalBlocked}**");
        sb.AppendLine($"- review instances: **{result.TotalReviewQuantity}** ({result.TotalReview} definitions not placement-ready)");
        sb.AppendLine($"- inter-part gap: **{Compact(result.Settings.InterPartGapMm)}** mm");
        sb.AppendLine($"- kerf: **{Compact(result.Settings.KerfMm)}** mm");
        if (result.Settings.HeadTrimMm > 0)
        {
            sb.AppendLine(
                $"- head trim: **{Compact(result.Settings.HeadTrimMm)}** mm " +
                $"(consumes **{Compact(result.Settings.HeadTrimConsumedMm)}** mm with kerf)");
        }
        if (result.Settings.AllowClampTailRecovery)
        {
            string tailLabel = result.TotalTailPieces == 1 ? "tail piece" : "tail pieces";
            sb.AppendLine(
                $"- clamp tail recovery: **enabled** " +
                $"({result.TotalTailPieces} {tailLabel}, " +
                $"{Mm3(result.TotalRecoveredClampMm)} mm clamp reclaimed)");
        }
        sb.AppendLine($"- stock inventory: **{result.Settings.EffectiveInventory.Describe()}**");

        if (result.TotalStocks > 0)
        {
            sb.AppendLine($"- bars used: {Bars(result.TotalConsumedByLength)}");
            sb.AppendLine(
                $"- remnants: **{Pieces(result.TotalRemnants)}, total {Mm3(result.TotalRemnantMm)} mm** " +
                $"(leftovers of at least {Compact(result.Settings.RemnantThresholdMm)} mm go back on the rack)");
        }

        sb.AppendLine();

        sb.AppendLine("## 1. Recognition and binding");
        sb.AppendLine();
        sb.AppendLine("| Definition | Qty | Measured length | Ready | Failures | Warnings |");
        sb.AppendLine("|---|---:|---:|---|---|---|");
        foreach (DefinitionReport d in result.Definitions)
        {
            sb.AppendLine(
                $"| {Escape(d.DefinitionId)} | {d.Quantity} | {Mm(d.MeasuredLengthMm)} | " +
                $"{(d.PlacementReady ? "yes" : "no")} | {Escape(string.Join("; ", d.Failures))} | " +
                $"{Escape(string.Join("; ", d.Warnings))} |");
        }

        sb.AppendLine();
        sb.AppendLine("## 2. Jobs");
        if (result.Jobs.Length == 0)
        {
            sb.AppendLine();
            sb.AppendLine("_No placement-ready cross-section group was formed._");
        }

        foreach (JobReport job in result.Jobs)
        {
            sb.AppendLine();
            sb.AppendLine($"### {Escape(job.JobId)} — {Escape(job.CrossSection)}");
            sb.AppendLine();
            sb.AppendLine($"stocks **{job.Stocks.Length}**, material utilization **{job.Utilization.ToString("P1", CultureInfo.InvariantCulture)}**{SharedCuts(job)}");
            if (!job.Consumed.IsDefaultOrEmpty)
                sb.AppendLine($"bars consumed: {Bars(job.Consumed)}");
            sb.AppendLine();
            sb.AppendLine("| Stock | Part | Length (mm) | Start (mm) | End (mm) | Stock leftover (mm) |");
            sb.AppendLine("|---:|---|---:|---:|---:|---:|");
            foreach (StockRow stock in job.Stocks)
            {
                foreach (PlacedRow row in stock.Placements)
                {
                    sb.AppendLine(
                        $"| {stock.Index} | {Escape(row.InstanceId)} | {Mm3(row.LengthMm)} | " +
                        $"{Mm3(row.StartMm)} | {Mm3(row.StartMm + row.LengthMm)} | {Mm3(stock.WasteMm)} |");
                }
            }
        }

        AppendCutSchedule(sb, result);

        sb.AppendLine();
        sb.AppendLine("## 4. Unplaced and blocked");
        var notReady = result.Definitions.Where(d => !d.PlacementReady).ToArray();
        if (result.TotalUnplaced == 0 && result.TotalBlocked == 0 && notReady.Length == 0)
        {
            sb.AppendLine();
            sb.AppendLine("_None._");
        }
        else
        {
            if (result.TotalUnplaced > 0)
            {
                sb.AppendLine();
                sb.AppendLine("| Instance | Length (mm) | Reason |");
                sb.AppendLine("|---|---:|---|");
                foreach (JobReport job in result.Jobs)
                {
                    foreach (var unplaced in job.Unplaced)
                    {
                        sb.AppendLine($"| {Escape(unplaced.InstanceId.Value)} | {Mm3(unplaced.LengthMm)} | {Escape(unplaced.Reason)} |");
                    }
                }
            }

            if (result.Blocked.Length > 0)
            {
                sb.AppendLine();
                sb.AppendLine("| Definition | Qty | Reason |");
                sb.AppendLine("|---|---:|---|");
                foreach (BlockedDefinition definition in result.Blocked)
                {
                    sb.AppendLine(
                        $"| {Escape(definition.DefinitionId)} | {definition.Quantity} | {Escape(definition.Reason)} |");
                }
            }

            // Review definitions carry their quantity in the header counts; without this list
            // the report showed "None." beside parts that never reached a stock.
            if (notReady.Length > 0)
            {
                sb.AppendLine();
                sb.AppendLine($"Not placement-ready ({result.TotalReviewQuantity} instances in {notReady.Length} definitions):");
                sb.AppendLine();
                foreach (DefinitionReport definition in notReady)
                {
                    string reason = definition.Failures.FirstOrDefault() ?? "no failure recorded";
                    sb.AppendLine($"- **{Escape(definition.DefinitionId)}** × {definition.Quantity} — {Escape(reason)}");
                }
            }
        }

        sb.AppendLine();
        sb.AppendLine("## 5. Warnings");
        foreach (string warning in result.Warnings)
            sb.AppendLine($"- {warning}");

        return sb.ToString();
    }

    /// <summary>
    /// §3: the per-stock cut schedule a person actually cuts from. Additive — the job tables
    /// above stay as they were; this is the section that says what each end is.
    ///
    /// <para>Physical order only (left to right, by start), because that is the order the saw
    /// sees. A boundary the nester merged is one saw cut and is marked once, on the right-hand
    /// part's left cut. The remnant closes each bar at its right-hand end.</para>
    /// </summary>
    private static void AppendCutSchedule(StringBuilder sb, PrototypeResult result)
    {
        sb.AppendLine();
        sb.AppendLine("## 3. Cut schedule");
        sb.AppendLine();
        sb.AppendLine(
            "Cut angles are the measured cut-plane normal against the tube axis (normal-vs-axis), " +
            "in degrees: 0° is a square end and 45° is a 45° miter. They are not deviation from " +
            "square and not the saw's own setting (saw = 90° - normal). A cut marked " +
            "*shared* is one saw cut that produces both faces.");

        if (result.TotalStocks == 0)
        {
            sb.AppendLine();
            sb.AppendLine("_No stock to cut._");
            return;
        }

        double usableMm = UsableLengthMm(result.Settings);

        foreach (JobReport job in result.Jobs)
        {
            foreach (StockRow stock in job.Stocks)
            {
                sb.AppendLine();
                sb.AppendLine(stock.StockLengthMm > 0
                    ? $"### Stock {stock.Index} ({Compact(stock.StockLengthMm)} mm) — {Escape(job.JobId)} · {Escape(job.CrossSection)}"
                    : $"### Stock {stock.Index} — {Escape(job.JobId)} · {Escape(job.CrossSection)}");
                sb.AppendLine();
                sb.AppendLine("| Seq | Part | Length (mm) | Left cut | Right cut | Starts at (mm) | Ends at (mm) |");
                sb.AppendLine("|----:|------|---:|---|---|---:|---:|");

                PlacedRow[] ordered = stock.Placements.OrderBy(p => p.StartMm).ToArray();
                for (int i = 0; i < ordered.Length; i++)
                {
                    PlacedRow row = ordered[i];
                    string orientationSuffix = FormatOrientationNote(row);
                    string tailBadge = row.IsTailPiece ? " **[TAIL · KEEP IN CHUCK]**" : string.Empty;
                    bool isTuck = TuckDisplay.IsTuck(row, i);
                    string tuckBadge = isTuck
                        ? $" **[INTERLOCKED · TUCK · −{Mm3(TuckDisplay.RecoveredMm(row, i))} mm]**"
                        : string.Empty;
                    string partCell = Escape(row.InstanceId) + orientationSuffix + tuckBadge + tailBadge;
                    string rightCutCell = row.IsTailPiece
                        ? "Raw 90° (no cut — stays in chuck)"
                        : CutCell(row.RightEnd, null);
                    string leftCutCell = isTuck
                        ? CutCell(row.LeftEnd, null) + " · " + Escape(TuckDisplay.Describe(row, ordered[i - 1].InstanceId))
                        : CutCell(row.LeftEnd, row.CommonCutPartnerId);
                    sb.AppendLine(
                        $"| {i + 1} | {partCell} | {Mm3(row.LengthMm)} | " +
                        $"{leftCutCell} | {rightCutCell} | " +
                        $"{Mm3(row.StartMm)} | {Mm3(row.StartMm + row.LengthMm)} |");
                }

                // WasteMm is already the usable length minus the used span (the nester computes it
                // from the placements), so the remnant and its arithmetic cannot disagree. A
                // classified stock says which of the two the leftover is; a hand-built row without
                // a classification keeps the pre-Gap-3 wording.
                double barUsableMm = stock.StockLengthMm > 0
                    ? stock.StockLengthMm - result.Settings.EffectiveStartMm - result.Settings.RightClampDeadzoneMm
                    : usableMm;
                sb.AppendLine();
                if (stock.HasTailPiece && stock.TailPlacement is PlacedRow tailRow)
                {
                    string gapNote;
                    if (stock.IntermediateGapMm <= 0)
                    {
                        gapNote = "No isolated intermediate scrap before the tail piece.";
                    }
                    else if (stock.RemnantMm is double gapRem && gapRem > 0)
                    {
                        gapNote =
                            $"Isolated intermediate remnant before tail piece: **{Mm3(gapRem)} mm** " +
                            $"({Mm3(stock.IntermediateGapStartMm)}–{Mm3(stock.IntermediateGapStartMm + stock.IntermediateGapMm)} mm) — " +
                            "drops ahead of the chuck, reusable (back on the rack).";
                    }
                    else
                    {
                        gapNote =
                            $"Isolated intermediate scrap before tail piece: **{Mm3(stock.IntermediateGapMm)} mm** " +
                            $"({Mm3(stock.IntermediateGapStartMm)}–{Mm3(stock.IntermediateGapStartMm + stock.IntermediateGapMm)} mm) — " +
                            "drops ahead of the chuck as SCRAP.";
                    }

                    sb.AppendLine(
                        $"**Clamp tail recovery (+{Mm3(stock.RecoveredClampMm)} mm reclaimed):** " +
                        $"**{Escape(tailRow.InstanceId)}** was pulled to the stock end by optimization and stays **GOOD in the chuck** " +
                        $"(rear 90° end left raw, no rear cut). {gapNote}");
                }
                else
                {
                    double usedMm = Math.Max(0, barUsableMm - stock.WasteMm);
                    if (stock.RemnantMm is not double remnant)
                    {
                        sb.AppendLine(
                            $"Remnant at the right-hand end: **{Mm3(stock.WasteMm)} mm** " +
                            $"({Mm3(barUsableMm)} mm usable - {Mm3(usedMm)} mm used).");
                    }
                    else if (remnant > 0)
                    {
                        sb.AppendLine(
                            $"Remnant at the right-hand end: **{Mm3(remnant)} mm** " +
                            $"({Mm3(barUsableMm)} mm usable - {Mm3(usedMm)} mm used) — reusable, back on the rack.");
                    }
                    else
                    {
                        sb.AppendLine(
                            $"Waste at the right-hand end: **{Mm3(stock.WasteMm)} mm** " +
                            $"({Mm3(barUsableMm)} mm usable - {Mm3(usedMm)} mm used), below the " +
                            $"{Compact(result.Settings.RemnantThresholdMm)} mm reusable minimum.");
                    }
                }
            }
        }
    }

    /// <summary>
    /// One cut cell. A placement without a recorded end is a review item, never a square end;
    /// a merged boundary names its partner and says that one cut serves both faces.
    /// </summary>
    private static string CutCell(EndCutDto? end, string? commonCutPartnerId)
    {
        string text = Escape((end ?? EndCutDto.Unknown).Describe());
        return commonCutPartnerId is null
            ? text
            : text + $" · shared with {Escape(commonCutPartnerId)} (one saw cut produces both faces)";
    }

    /// <summary>The span a stock offers once the effective start clearance and right clamp are gone.</summary>
    private static double UsableLengthMm(PrototypeRunSettings settings) =>
        settings.StockLengthMm - settings.EffectiveStartMm - settings.RightClampDeadzoneMm;

    /// <summary>One end in the plan's shape; the export reader ignores these keys by design.</summary>
    private static object? EndPayload(EndCutDto? end)
    {
        if (end is null)
            return null;

        return new
        {
            kind = end.Kind,
            normalAngleDeg = Round(end.NormalAngleDeg),
            regions = end.Regions.Select(r => new
            {
                normalAngleDeg = Round(r.NormalAngleDeg),
                areaMm2 = Round(r.AreaMm2),
            }),
            reason = end.Reason,
        };
    }

    private static string Json(PrototypeResult result)
    {
        var payload = new
        {
            settings = new SettingsJsonPayload
            {
                Units = "mm",
                Axis = "+X",
                Strategy = result.Settings.Strategy,
                StockLengthMm = Round9(result.Settings.StockLengthMm),
                StartGapMm = Round(result.Settings.StartGapMm),
                InterPartGapMm = Round(result.Settings.InterPartGapMm),
                RightClampDeadzoneMm = Round(result.Settings.RightClampDeadzoneMm),
                KerfMm = Round(result.Settings.KerfMm),
                HeadTrimMm = Round(result.Settings.HeadTrimMm),
                AllowClampTailRecovery = result.Settings.AllowClampTailRecovery ? true : null,
                Format = result.Settings.Format,
                // What the plan was allowed to consume: one entry per bar length, `count: null`
                // meaning unlimited. `argent export` ignores both keys (it reads placements only).
                StockInventory = result.Settings.EffectiveInventory.ByLength.Select(b => new StockInventoryJsonItem
                {
                    LengthMm = Round9(b.LengthMm),
                    Count = b.IsUnlimited ? null : b.Count,
                }).ToArray(),
                RemnantThresholdMm = Round(result.Settings.RemnantThresholdMm),
            },
            totals = new
            {
                stocks = result.TotalStocks,
                unplaced = result.TotalUnplaced,
                blocked = result.TotalBlocked,
                definitionsNotReady = result.TotalReview,
                commonCuts = result.TotalCommonCuts,
                remnants = result.TotalRemnants,
                remnantMm = Round(result.TotalRemnantMm),
                barsByLength = result.TotalConsumedByLength.Select(c => new
                {
                    lengthMm = Round(c.LengthMm),
                    count = c.Count,
                }),
            },
            definitions = result.Definitions.Select(d => new
            {
                id = d.DefinitionId,
                name = d.Name,
                quantity = d.Quantity,
                // Provenance for `argent export`: which CAD file this definition was measured from.
                sourcePath = d.SourcePath,
                measuredLengthMm = Round9(d.MeasuredLengthMm),
                placementReady = d.PlacementReady,
                failures = d.Failures,
                warnings = d.Warnings,
            }),
            blocked = result.Blocked.Select(b => new
            {
                definitionId = b.DefinitionId,
                name = b.Name,
                quantity = b.Quantity,
                reason = b.Reason,
            }),
            jobs = result.Jobs.Select(j => new
            {
                id = j.JobId,
                crossSection = j.CrossSection,
                utilization = Round(j.Utilization),
                // The bars this job actually took from the rack, per length: the count the
                // operator checks against the stock list.
                consumed = (j.Consumed.IsDefaultOrEmpty
                        ? Enumerable.Empty<StockConsumption>()
                        : (IEnumerable<StockConsumption>)j.Consumed)
                    .Select(c => new { lengthMm = Round(c.LengthMm), count = c.Count }),
                stocks = j.Stocks.Select(s => new StockJsonPayload
                {
                    Index = s.Index,
                    // The bar this stock was cut from, so a mixed rack plan is readable.
                    StockLengthMm = s.StockLengthMm > 0 ? Round9(s.StockLengthMm) : (double?)null,
                    // Leftover at the right-hand end (or isolated intermediate gap on a tail bar),
                    // split into what is reusable and what is not.
                    LeftoverMm = Round(s.WasteMm),
                    RemnantMm = s.RemnantMm is double remnant ? Round(remnant) : (double?)null,
                    WasteMm = Round(s.PureWasteMm),
                    IntermediateGapStartMm = s.HasTailPiece && s.IntermediateGapMm > 0 ? Round(s.IntermediateGapStartMm) : null,
                    IntermediateGapMm = s.HasTailPiece ? Round(s.IntermediateGapMm) : null,
                    RecoveredClampMm = s.HasTailPiece ? Round(s.RecoveredClampMm) : null,
                    Placements = s.Placements.Select(p => new PlacementJsonPayload
                    {
                        InstanceId = p.InstanceId,
                        // The definition the instance belongs to: what `argent export` resolves
                        // to a source path.
                        DefinitionId = p.DefinitionId,
                        LengthMm = Round9(p.LengthMm),
                        StartMm = Round9(p.StartMm),
                        EndMm = Round9(p.StartMm + p.LengthMm),
                        // The left neighbour this boundary shares its cut with, when the nester
                        // merged it. The export reader re-checks the pairing, so it must travel.
                        CommonCutPartnerId = p.CommonCutPartnerId,
                        // Emitted ONLY when non-default so existing square-tube plan.json files
                        // stay byte-identical.
                        Reversed = p.IsReversed ? true : null,
                        RollDegrees = Math.Abs(p.RollDegrees) > 1e-6 ? Round(p.RollDegrees) : null,
                        ProfileAdvanceMm = p.ProfileAdvanceMm != 0 ? Round9(p.ProfileAdvanceMm) : null,
                        IsTailPiece = p.IsTailPiece ? true : null,
                        // What each end is, as measured. `argent export` ignores these keys; an
                        // operator (and any cut-list consumer) reads them.
                        LeftEnd = EndPayload(p.LeftEnd),
                        RightEnd = EndPayload(p.RightEnd),
                    }).ToArray(),
                }),
                unplaced = j.Unplaced.Select(u => new
                {
                    instanceId = u.InstanceId.Value,
                    lengthMm = Round(u.LengthMm),
                    reason = u.Reason,
                }),
            }),
            warnings = result.Warnings,
        };

        return JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
    }

    private static string Mm(double? value) =>
        value is null ? "—" : value.Value.ToString("F3", CultureInfo.InvariantCulture);

    private static string Mm3(double value) =>
        value.ToString("F3", CultureInfo.InvariantCulture);

    /// <summary>Compact invariant number: 2 → "2", 2.5 → "2.5".</summary>
    private static string Compact(double value) =>
        value.ToString("0.###", CultureInfo.InvariantCulture);

    private static string SharedCuts(JobReport job)
    {
        int shared = job.Stocks.Sum(s => s.CommonCutCount);
        string text = shared > 0 ? $", shared cuts **{shared}**" : string.Empty;

        // Separately cut interlocks are reported on their own: they save stock, never a cut.
        int tucks = 0;
        double recovered = 0;
        foreach (StockRow stock in job.Stocks)
        {
            (int count, double mm) = TuckDisplay.Summarize(stock);
            tucks += count;
            recovered += mm;
        }

        return tucks > 0
            ? text + $", interlocked tucks **{tucks}** (separate cuts, {Mm3(recovered)} mm recovered)"
            : text;
    }

    /// <summary>"2 × 6000 mm, 1 × 12000 mm" — bars consumed, per length.</summary>
    private static string Bars(ImmutableArray<StockConsumption> consumed) =>
        consumed.IsDefaultOrEmpty
            ? "—"
            : string.Join(", ", consumed.Select(c => $"**{c.Count} × {Compact(c.LengthMm)} mm**"));

    private static string Pieces(int count) => count == 1 ? "1 piece" : $"{count} pieces";

    private static double Round(double value) => Math.Round(value, 3);

    private static double? Round(double? value) => value is null ? null : Math.Round(value.Value, 3);

    /// <summary>9-decimal rounding keeps multi-term IEEE-754 quantization error at &lt;= 2e-9 mm.</summary>
    private static double Round9(double value) => Math.Round(value, 9);

    private static double? Round9(double? value) => value is null ? null : Math.Round(value.Value, 9);

    // Table cells are single-line: raw worker output (stderr, multi-line reasons) must be folded
    // before the pipe escape, and "<br>" must survive untouched on a later Escape pass.
    private static string Escape(string value) =>
        value.Replace("\r\n", "\n", StringComparison.Ordinal)
             .Replace("\n", "<br>", StringComparison.Ordinal)
             .Replace("|", "\\|", StringComparison.Ordinal);

    private static string FormatOrientationNote(PlacedRow row)
    {
        bool hasRoll = Math.Abs(row.RollDegrees) > 1e-6;
        if (row.IsReversed && hasRoll)
            return $" (flipped 180°, rolled {row.RollDegrees.ToString("0.#", CultureInfo.InvariantCulture)}°)";
        if (row.IsReversed)
            return " (flipped 180°)";
        if (hasRoll)
            return $" (rolled {row.RollDegrees.ToString("0.#", CultureInfo.InvariantCulture)}°)";
        return string.Empty;
    }

    private sealed class PlacementJsonPayload
    {
        [JsonPropertyName("instanceId")]
        public required string InstanceId { get; init; }

        [JsonPropertyName("definitionId")]
        public required string DefinitionId { get; init; }

        [JsonPropertyName("lengthMm")]
        public required double LengthMm { get; init; }

        [JsonPropertyName("startMm")]
        public required double StartMm { get; init; }

        [JsonPropertyName("endMm")]
        public required double EndMm { get; init; }

        [JsonPropertyName("commonCutPartnerId")]
        public string? CommonCutPartnerId { get; init; }

        [JsonPropertyName("reversed")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? Reversed { get; init; }

        [JsonPropertyName("rollDegrees")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? RollDegrees { get; init; }

        [JsonPropertyName("profileAdvanceMm")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? ProfileAdvanceMm { get; init; }

        [JsonPropertyName("isTailPiece")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? IsTailPiece { get; init; }

        [JsonPropertyName("leftEnd")]
        public object? LeftEnd { get; init; }

        [JsonPropertyName("rightEnd")]
        public object? RightEnd { get; init; }
    }

    private sealed class SettingsJsonPayload
    {
        [JsonPropertyName("units")]
        public required string Units { get; init; }

        [JsonPropertyName("axis")]
        public required string Axis { get; init; }

        [JsonPropertyName("strategy")]
        public required string Strategy { get; init; }

        [JsonPropertyName("stockLengthMm")]
        public required double StockLengthMm { get; init; }

        [JsonPropertyName("startGapMm")]
        public required double StartGapMm { get; init; }

        [JsonPropertyName("interPartGapMm")]
        public required double InterPartGapMm { get; init; }

        [JsonPropertyName("rightClampDeadzoneMm")]
        public required double RightClampDeadzoneMm { get; init; }

        [JsonPropertyName("kerfMm")]
        public required double KerfMm { get; init; }

        [JsonPropertyName("headTrimMm")]
        public required double HeadTrimMm { get; init; }

        [JsonPropertyName("allowClampTailRecovery")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? AllowClampTailRecovery { get; init; }

        [JsonPropertyName("format")]
        public required string Format { get; init; }

        [JsonPropertyName("stockInventory")]
        public required StockInventoryJsonItem[] StockInventory { get; init; }

        [JsonPropertyName("remnantThresholdMm")]
        public required double RemnantThresholdMm { get; init; }
    }

    private sealed class StockInventoryJsonItem
    {
        [JsonPropertyName("lengthMm")]
        public required double LengthMm { get; init; }

        [JsonPropertyName("count")]
        public int? Count { get; init; }
    }

    private sealed class StockJsonPayload
    {
        [JsonPropertyName("index")]
        public required int Index { get; init; }

        [JsonPropertyName("stockLengthMm")]
        public double? StockLengthMm { get; init; }

        [JsonPropertyName("leftoverMm")]
        public required double LeftoverMm { get; init; }

        [JsonPropertyName("remnantMm")]
        public double? RemnantMm { get; init; }

        [JsonPropertyName("wasteMm")]
        public required double WasteMm { get; init; }

        [JsonPropertyName("intermediateGapStartMm")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? IntermediateGapStartMm { get; init; }

        [JsonPropertyName("intermediateGapMm")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? IntermediateGapMm { get; init; }

        [JsonPropertyName("recoveredClampMm")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? RecoveredClampMm { get; init; }

        [JsonPropertyName("placements")]
        public required PlacementJsonPayload[] Placements { get; init; }
    }
}

/// <summary>
/// One definition of a separately cut profile interlock ("tuck") for every report: a placement
/// after the first whose left end nests into its left neighbour's right end
/// (<see cref="PlacedRow.ProfileAdvanceMm"/> &lt; 0) while the boundary is still cut twice
/// (<see cref="PlacedRow.CommonCutPartnerId"/> is null). It is never a shared cut; the
/// millimetres it recovers are exactly <c>-ProfileAdvanceMm</c> versus a plain gap + kerf.
/// </summary>
internal static class TuckDisplay
{
    /// <summary>True for a tucked (interlocked, separately cut) placement at <paramref name="index"/> &gt; 0.</summary>
    public static bool IsTuck(PlacedRow row, int index) =>
        index > 0
        && row.CommonCutPartnerId is null
        && double.IsFinite(row.ProfileAdvanceMm)
        && row.ProfileAdvanceMm < -PrototypeRunner.TuckAdvanceEpsilonMm;

    /// <summary>The stock length the interlock recovers (0 for anything that is not a tuck).</summary>
    public static double RecoveredMm(PlacedRow row, int index) =>
        IsTuck(row, index) ? -row.ProfileAdvanceMm : 0;

    /// <summary>Count and recovered millimetres of tucks on one stock (placements read in start order).</summary>
    public static (int Count, double RecoveredMm) Summarize(StockRow stock)
    {
        if (stock.Placements.IsDefaultOrEmpty)
            return (0, 0);

        PlacedRow[] ordered = stock.Placements.OrderBy(p => p.StartMm).ToArray();
        int count = 0;
        double recovered = 0;
        for (int i = 1; i < ordered.Length; i++)
        {
            if (!IsTuck(ordered[i], i))
                continue;
            count++;
            recovered += -ordered[i].ProfileAdvanceMm;
        }

        return (count, recovered);
    }

    /// <summary>"interlocked tuck with A#1 · separate cuts · nested 9.370 mm" (invariant culture).</summary>
    public static string Describe(PlacedRow row, string previousInstanceId) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"interlocked tuck with {previousInstanceId} · separate cuts · nested {-row.ProfileAdvanceMm:F3} mm");
}
