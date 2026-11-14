using System.Globalization;
using System.Text;
using System.Text.Json;

namespace TPNA_V2.Application;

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
        sb.AppendLine("# TPNA_V2 prototype — nesting report");
        sb.AppendLine();
        sb.AppendLine($"- stocks: **{result.TotalStocks}**");
        sb.AppendLine($"- placed: **{result.TotalPlaced}**");
        sb.AppendLine($"- unplaced instances: **{result.TotalUnplaced}**");
        sb.AppendLine($"- blocked instances: **{result.TotalBlocked}**");
        sb.AppendLine($"- review instances: **{result.TotalReviewQuantity}** ({result.TotalReview} definitions not placement-ready)");
        sb.AppendLine($"- inter-part gap: **{Compact(result.Settings.InterPartGapMm)}** mm");
        sb.AppendLine($"- kerf: **{Compact(result.Settings.KerfMm)}** mm");
        sb.AppendLine();

        sb.AppendLine("## 1. Recognition and binding");
        sb.AppendLine();
        sb.AppendLine("| Definition | Qty | Measured length | Cutting-list length | Ready | Failures | Warnings |");
        sb.AppendLine("|---|---:|---:|---:|---|---|---|");
        foreach (DefinitionReport d in result.Definitions)
        {
            sb.AppendLine(
                $"| {Escape(d.DefinitionId)} | {d.Quantity} | {Mm(d.MeasuredLengthMm)} | {Mm(d.CuttingListLengthMm)} | " +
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
            sb.AppendLine();
            sb.AppendLine("| Stock | Part | Length (mm) | Start (mm) | End (mm) | Stock waste (mm) |");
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
            // the report showed "None." beside parts that never reached the cutting list.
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
            "square and not the cutting list's saw setting (saw = 90° - normal). A cut marked " +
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
                sb.AppendLine($"### Stock {stock.Index} — {Escape(job.JobId)} · {Escape(job.CrossSection)}");
                sb.AppendLine();
                sb.AppendLine("| Seq | Part | Length (mm) | Left cut | Right cut | Starts at (mm) | Ends at (mm) |");
                sb.AppendLine("|----:|------|---:|---|---|---:|---:|");

                PlacedRow[] ordered = stock.Placements.OrderBy(p => p.StartMm).ToArray();
                for (int i = 0; i < ordered.Length; i++)
                {
                    PlacedRow row = ordered[i];
                    sb.AppendLine(
                        $"| {i + 1} | {Escape(row.InstanceId)} | {Mm3(row.LengthMm)} | " +
                        $"{CutCell(row.LeftEnd, row.CommonCutPartnerId)} | {CutCell(row.RightEnd, null)} | " +
                        $"{Mm3(row.StartMm)} | {Mm3(row.StartMm + row.LengthMm)} |");
                }

                // WasteMm is already the usable length minus the used span (PrototypeRunner
                // computes it that way), so the remnant and its arithmetic cannot disagree.
                sb.AppendLine();
                sb.AppendLine(
                    $"Remnant at the right-hand end: **{Mm3(stock.WasteMm)} mm** " +
                    $"({Mm3(usableMm)} mm usable - {Mm3(Math.Max(0, usableMm - stock.WasteMm))} mm used).");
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

    /// <summary>The span a stock offers once the start gap and the right clamp are gone.</summary>
    private static double UsableLengthMm(PrototypeRunSettings settings) =>
        settings.StockLengthMm - settings.StartGapMm - settings.RightClampDeadzoneMm;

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
            settings = new
            {
                units = "mm",
                axis = "+X",
                strategy = result.Settings.Strategy,
                stockLengthMm = Round(result.Settings.StockLengthMm),
                startGapMm = Round(result.Settings.StartGapMm),
                interPartGapMm = Round(result.Settings.InterPartGapMm),
                rightClampDeadzoneMm = Round(result.Settings.RightClampDeadzoneMm),
                kerfMm = Round(result.Settings.KerfMm),
                format = result.Settings.Format,
            },
            totals = new
            {
                stocks = result.TotalStocks,
                unplaced = result.TotalUnplaced,
                blocked = result.TotalBlocked,
                definitionsNotReady = result.TotalReview,
                commonCuts = result.TotalCommonCuts,
            },
            definitions = result.Definitions.Select(d => new
            {
                id = d.DefinitionId,
                name = d.Name,
                quantity = d.Quantity,
                // Provenance for `tpna export`: which CAD file this definition was measured from.
                sourcePath = d.SourcePath,
                measuredLengthMm = Round(d.MeasuredLengthMm),
                cuttingListLengthMm = Round(d.CuttingListLengthMm),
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
                stocks = j.Stocks.Select(s => new
                {
                    index = s.Index,
                    wasteMm = Round(s.WasteMm),
                    placements = s.Placements.Select(p => new
                    {
                        instanceId = p.InstanceId,
                        // The definition the instance belongs to: what `tpna export` resolves
                        // to a source path.
                        definitionId = p.DefinitionId,
                        lengthMm = Round(p.LengthMm),
                        startMm = Round(p.StartMm),
                        endMm = Round(p.StartMm + p.LengthMm),
                        // The left neighbour this boundary shares its cut with, when the nester
                        // merged it. The export reader re-checks the pairing, so it must travel.
                        commonCutPartnerId = p.CommonCutPartnerId,
                        // What each end is, as measured. `tpna export` ignores these keys; an
                        // operator (and any cut-list consumer) reads them.
                        leftEnd = EndPayload(p.LeftEnd),
                        rightEnd = EndPayload(p.RightEnd),
                    }),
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
        return shared > 0 ? $", shared cuts **{shared}**" : string.Empty;
    }

    private static double Round(double value) => Math.Round(value, 3);

    private static double? Round(double? value) => value is null ? null : Math.Round(value.Value, 3);

    // Table cells are single-line: raw worker output (stderr, multi-line reasons) must be folded
    // before the pipe escape, and "<br>" must survive untouched on a later Escape pass.
    private static string Escape(string value) =>
        value.Replace("\r\n", "\n", StringComparison.Ordinal)
             .Replace("\n", "<br>", StringComparison.Ordinal)
             .Replace("|", "\\|", StringComparison.Ordinal);
}
