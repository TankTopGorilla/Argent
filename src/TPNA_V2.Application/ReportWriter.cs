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

        sb.AppendLine();
        sb.AppendLine("## 3. Unplaced and blocked");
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
        sb.AppendLine("## 4. Warnings");
        foreach (string warning in result.Warnings)
            sb.AppendLine($"- {warning}");

        return sb.ToString();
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
