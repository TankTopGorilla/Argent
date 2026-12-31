using System.Globalization;
using System.Text;

namespace Argent.Application;

/// <summary>
/// Writes Excel-friendly (UTF-8 with BOM, RFC 4180 escaped, invariant-culture) CSV exports for
/// the workshop cut list and material purchasing list.
/// </summary>
public static class CsvReportWriter
{
    private static readonly UTF8Encoding Utf8WithBom = new(encoderShouldEmitUTF8Identifier: true);

    /// <summary>
    /// Writes the physical bar / left-to-right cut list CSV to <paramref name="path"/> and returns the path.
    /// </summary>
    public static string WriteCutList(
        PrototypeResult result,
        string path,
        CutAngleDisplayMode angleMode = CutAngleDisplayMode.NormalVsAxis)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        EnsureParentDirectory(path);

        var sb = new StringBuilder(4096);
        sb.Append("Job,CrossSection,Stock,StockLengthMm,Seq,InstanceId,PartId,LengthMm,StartMm,EndMm,LeftCut,RightCut,SharedCutWith,StockRemnantMm,StockWasteMm\r\n");

        foreach (JobReport job in result.Jobs)
        {
            foreach (StockRow stock in job.Stocks)
            {
                double stockLengthMm = stock.StockLengthMm > 0
                    ? stock.StockLengthMm
                    : result.Settings.StockLengthMm;
                PlacedRow[] ordered = stock.Placements.OrderBy(p => p.StartMm).ToArray();

                for (int i = 0; i < ordered.Length; i++)
                {
                    PlacedRow row = ordered[i];
                    string leftCut = (row.LeftEnd ?? EndCutDto.Unknown).Describe(angleMode);
                    string rightCut = row.IsTailPiece
                        ? "Raw 90° (no cut - stays in chuck)"
                        : (row.RightEnd ?? EndCutDto.Unknown).Describe(angleMode);
                    bool hasRoll = Math.Abs(row.RollDegrees) > 1e-6;
                    string sharedCutWith = (row.CommonCutPartnerId, row.IsReversed, hasRoll) switch
                    {
                        (string partner, true, true) => string.Create(CultureInfo.InvariantCulture, $"{partner} (flipped 180°, roll {row.RollDegrees:0.#}°)"),
                        (string partner, true, false) => partner + " (flipped 180°)",
                        (string partner, false, true) => string.Create(CultureInfo.InvariantCulture, $"{partner} (roll {row.RollDegrees:0.#}°)"),
                        (string partner, false, false) => partner,
                        (null, true, true) => string.Create(CultureInfo.InvariantCulture, $"Flipped 180° · roll {row.RollDegrees:0.#}°"),
                        (null, true, false) => "Flipped 180°",
                        (null, false, true) => string.Create(CultureInfo.InvariantCulture, $"Roll {row.RollDegrees:0.#}°"),
                        (null, false, false) => string.Empty,
                    };
                    if (TuckDisplay.IsTuck(row, i))
                    {
                        // Never a shared cut: name the interlock so the column cannot be misread.
                        string tuck = TuckDisplay.Describe(row, ordered[i - 1].InstanceId);
                        tuck = char.ToUpperInvariant(tuck[0]) + tuck[1..];
                        sharedCutWith = string.IsNullOrEmpty(sharedCutWith)
                            ? tuck
                            : sharedCutWith + " · " + tuck;
                    }

                    if (row.IsTailPiece)
                    {
                        sharedCutWith = string.IsNullOrEmpty(sharedCutWith)
                            ? "TAIL · KEEP IN CHUCK"
                            : sharedCutWith + " · TAIL · KEEP IN CHUCK";
                    }

                    AppendRow(
                        sb,
                        job.JobId,
                        job.CrossSection,
                        stock.Index.ToString(CultureInfo.InvariantCulture),
                        stockLengthMm.ToString("0.###", CultureInfo.InvariantCulture),
                        (i + 1).ToString(CultureInfo.InvariantCulture),
                        row.InstanceId,
                        row.DefinitionId,
                        row.LengthMm.ToString("F3", CultureInfo.InvariantCulture),
                        row.StartMm.ToString("F3", CultureInfo.InvariantCulture),
                        (row.StartMm + row.LengthMm).ToString("F3", CultureInfo.InvariantCulture),
                        leftCut,
                        rightCut,
                        sharedCutWith,
                        stock.ReusableMm.ToString("F3", CultureInfo.InvariantCulture),
                        stock.PureWasteMm.ToString("F3", CultureInfo.InvariantCulture));
                }
            }
        }

        File.WriteAllText(path, sb.ToString(), Utf8WithBom);
        return path;
    }

    /// <summary>
    /// Writes the aggregated bar purchasing summary CSV to <paramref name="path"/> and returns the path.
    /// </summary>
    public static string WritePurchasing(MaterialEstimate estimate, string path)
    {
        ArgumentNullException.ThrowIfNull(estimate);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        EnsureParentDirectory(path);

        bool includeMaterial = !estimate.PurchasingLines.IsDefaultOrEmpty
            && estimate.PurchasingLines.Any(l => !string.IsNullOrWhiteSpace(l.MaterialDisplayName));

        var sb = new StringBuilder(1024);
        sb.Append(includeMaterial
            ? "CrossSection,Material,StockLengthMm,BarCount,TotalLengthM,SingleBarWeightKg,TotalWeightKg,EstimatedCost\r\n"
            : "CrossSection,StockLengthMm,BarCount,TotalLengthM,SingleBarWeightKg,TotalWeightKg,EstimatedCost\r\n");

        foreach (PurchasingLine line in estimate.PurchasingLines)
        {
            if (includeMaterial)
            {
                AppendRow(
                    sb,
                    line.CrossSection,
                    line.MaterialDisplayName ?? string.Empty,
                    line.StockLengthMm.ToString("0.###", CultureInfo.InvariantCulture),
                    line.BarCount.ToString(CultureInfo.InvariantCulture),
                    line.TotalLengthM.ToString("F3", CultureInfo.InvariantCulture),
                    line.SingleBarWeightKg.ToString("F3", CultureInfo.InvariantCulture),
                    line.TotalWeightKg.ToString("F3", CultureInfo.InvariantCulture),
                    line.EstimatedCost.ToString("F2", CultureInfo.InvariantCulture));
            }
            else
            {
                AppendRow(
                    sb,
                    line.CrossSection,
                    line.StockLengthMm.ToString("0.###", CultureInfo.InvariantCulture),
                    line.BarCount.ToString(CultureInfo.InvariantCulture),
                    line.TotalLengthM.ToString("F3", CultureInfo.InvariantCulture),
                    line.SingleBarWeightKg.ToString("F3", CultureInfo.InvariantCulture),
                    line.TotalWeightKg.ToString("F3", CultureInfo.InvariantCulture),
                    line.EstimatedCost.ToString("F2", CultureInfo.InvariantCulture));
            }
        }

        File.WriteAllText(path, sb.ToString(), Utf8WithBom);
        return path;
    }

    /// <summary>
    /// Writes <c>cutlist.csv</c> (and <c>purchasing.csv</c> when <paramref name="estimate"/> is supplied)
    /// into <paramref name="outputDirectory"/>.
    /// </summary>
    public static (string CutListPath, string? PurchasingPath) WriteAll(
        PrototypeResult result,
        string outputDirectory,
        CutAngleDisplayMode angleMode = CutAngleDisplayMode.NormalVsAxis,
        MaterialEstimate? estimate = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        Directory.CreateDirectory(outputDirectory);

        string cutListPath = WriteCutList(result, Path.Combine(outputDirectory, "cutlist.csv"), angleMode);
        string? purchasingPath = estimate is not null
            ? WritePurchasing(estimate, Path.Combine(outputDirectory, "purchasing.csv"))
            : null;

        return (cutListPath, purchasingPath);
    }

    private static void EnsureParentDirectory(string path)
    {
        string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
    }

    private static void AppendRow(StringBuilder sb, params string[] fields)
    {
        for (int i = 0; i < fields.Length; i++)
        {
            if (i > 0)
                sb.Append(',');
            AppendEscaped(sb, fields[i]);
        }

        sb.Append("\r\n");
    }

    private static void AppendEscaped(StringBuilder sb, string? field)
    {
        if (string.IsNullOrEmpty(field))
            return;

        bool needsQuotes = field.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0;
        if (!needsQuotes)
        {
            sb.Append(field);
            return;
        }

        sb.Append('"');
        foreach (char c in field)
        {
            if (c == '"')
                sb.Append("\"\"");
            else
                sb.Append(c);
        }

        sb.Append('"');
    }
}
