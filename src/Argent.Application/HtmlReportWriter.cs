using System.Globalization;
using System.Text;
using Argent.Domain;

namespace Argent.Application;

/// <summary>
/// Writes <c>report.html</c> next to the Markdown report: one self-contained page (inline CSS and
/// SVG only — no JavaScript, no external assets) with one scaled bar per stock, so a person can
/// see in five seconds whether a plan is sane. Same <see cref="PrototypeResult"/> as
/// <see cref="ReportWriter"/>, so the two deliverables cannot disagree.
/// </summary>
public static class HtmlReportWriter
{
    private const int ViewBoxWidth = 1000;
    private const int BarTop = 8;
    private const int BarHeight = 30;

    private static readonly string[] PartFills =
    {
        "#4f7cac", "#5b9e8f", "#b07aa1", "#c98b3e", "#7a8f4a", "#8d7fb5",
    };

    /// <summary>Writes report.html next to the Markdown report. Returns the path.</summary>
    public static string Write(
        PrototypeResult result,
        string outputDirectory,
        CutAngleDisplayMode angleMode = CutAngleDisplayMode.NormalVsAxis,
        MaterialEstimate? estimate = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        Directory.CreateDirectory(outputDirectory);

        string path = Path.Combine(outputDirectory, "report.html");
        File.WriteAllText(path, Html(result, angleMode, estimate), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    private static string Html(
        PrototypeResult result,
        CutAngleDisplayMode angleMode,
        MaterialEstimate? estimate)
    {
        PrototypeRunSettings settings = result.Settings;
        var sb = new StringBuilder(16 * 1024);

        string title = "Nesting plan — " + (result.Jobs.Length == 0
            ? "no jobs"
            : string.Join(" · ", result.Jobs.Select(j => j.JobId)));

        El(sb, "<!doctype html>");
        El(sb, "<html lang=\"en\"><head><meta charset=\"utf-8\">");
        El(sb, "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        El(sb, $"<title>{Escape(title)}</title>");
        El(sb, "<style>");
        sb.Append(Style.Replace("\r\n", "\n", StringComparison.Ordinal));
        El(sb, "</style>");
        El(sb, "</head><body>");

        El(sb, "<header>");
        El(sb, "<h1>Nesting plan</h1>");
        string headTrimMeta = settings.HeadTrimMm > 0
            ? $" · head trim: {Mm(settings.HeadTrimMm)} mm ({Mm(settings.HeadTrimConsumedMm)} mm with kerf)"
            : string.Empty;
        string tailMeta = settings.AllowClampTailRecovery
            ? $" · clamp tail recovery: on ({Int(result.TotalTailPieces)} tail, +{Mm(result.TotalRecoveredClampMm)} mm reclaimed)"
            : string.Empty;
        El(sb,
            "<p class=\"meta\">" +
            $"jobs: {Int(result.Jobs.Length)} · strategy: {Escape(settings.Strategy)} · " +
            $"stock length: {Mm(settings.StockLengthMm)} mm · gap: {Mm(settings.InterPartGapMm)} mm · " +
            $"kerf: {Mm(settings.KerfMm)} mm · " +
            $"start gap: {Mm(settings.StartGapMm)} mm{headTrimMeta} · clamp: {Mm(settings.RightClampDeadzoneMm)} mm{tailMeta}</p>");
        El(sb, "<ul class=\"totals\">");
        El(sb, $"<li>stocks: <b>{Int(result.TotalStocks)}</b></li>");
        El(sb, $"<li>placed: <b>{Int(result.TotalPlaced)}</b></li>");
        El(sb, $"<li>shared cuts: <b>{Int(result.TotalCommonCuts)}</b></li>");
        (int tuckCount, double tuckRecoveredMm) = result.Jobs
            .SelectMany(j => j.Stocks)
            .Select(TuckDisplay.Summarize)
            .Aggregate((Count: 0, Mm: 0.0), (acc, s) => (acc.Count + s.Count, acc.Mm + s.RecoveredMm));
        if (tuckCount > 0)
            El(sb, $"<li>interlocked tucks (separate cuts): <b>{Int(tuckCount)}</b> (−{Mm(tuckRecoveredMm)} mm)</li>");
        if (result.TotalTailPieces > 0)
            El(sb, $"<li>tail pieces (in chuck): <b>{Int(result.TotalTailPieces)}</b> (+{Mm(result.TotalRecoveredClampMm)} mm)</li>");
        El(sb, $"<li>unplaced: <b>{Int(result.TotalUnplaced)}</b></li>");
        El(sb, $"<li>blocked: <b>{Int(result.TotalBlocked)}</b></li>");
        El(sb, $"<li>review: <b>{Int(result.TotalReviewQuantity)}</b> ({Int(result.TotalReview)} definitions)</li>");
        El(sb, $"<li>utilization: <b>{Pct(OverallUtilization(result))}</b></li>");
        El(sb, "</ul>");
        El(sb, "<ul class=\"legend\">");
        El(sb, "<li><span class=\"swatch part\"></span>part</li>");
        if (result.TotalTailPieces > 0 || settings.AllowClampTailRecovery)
        {
            El(sb, "<li><span class=\"swatch tail-piece\"></span>tail piece (good · in chuck)</li>");
            El(sb, "<li><span class=\"swatch inter-scrap\"></span>isolated intermediate scrap (drops)</li>");
        }
        El(sb, "<li><span class=\"swatch waste\"></span>waste</li>");
        if (tuckCount > 0)
            El(sb, "<li><span class=\"swatch interlock\"></span>interlock overlap (tuck · separate cuts)</li>");
        El(sb, "<li><span class=\"swatch start-gap\"></span>start gap</li>");
        if (settings.HeadTrimMm > 0)
            El(sb, "<li><span class=\"swatch head-trim\"></span>head trim</li>");
        El(sb, "<li><span class=\"swatch clamp\"></span>right clamp / boundary</li>");
        El(sb, "</ul>");
        El(sb, "</header>");

        El(sb, "<main>");
        if (settings.StockLengthMm <= 0 || result.TotalStocks == 0)
        {
            El(sb, "<p class=\"empty\">_No stocks._</p>");
        }
        else
        {
            El(sb, ConventionParagraph(angleMode));

            int section = 0;
            foreach (JobReport job in result.Jobs)
            {
                foreach (StockRow stock in job.Stocks)
                {
                    section++;
                    AppendStock(sb, job, stock, settings, section, angleMode);
                }
            }
        }

        if (estimate is not null)
            AppendMaterialSummary(sb, estimate);

        AppendAttention(sb, result);
        El(sb, "</main>");

        El(sb,
            $"<footer>generated {DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)} · Argent</footer>");
        El(sb, "</body></html>");

        return sb.ToString();
    }

    private static void AppendStock(
        StringBuilder sb,
        JobReport job,
        StockRow stock,
        PrototypeRunSettings settings,
        int section,
        CutAngleDisplayMode angleMode)
    {
        // A mixed rack draws each bar to its own length; a single-length plan is unchanged.
        double stockLength = stock.StockLengthMm > 0 ? stock.StockLengthMm : settings.StockLengthMm;
        PlacedRow[] rows = stock.Placements.OrderBy(p => p.StartMm).ToArray();
        double used = Math.Max(0.0, rows.Sum(p => p.LengthMm + (p.ProfileAdvanceMm < 0 ? p.ProfileAdvanceMm : 0.0)));
        double utilization = stockLength <= 0 ? 0 : Math.Min(1.0, used / stockLength);
        double lastEnd = rows.Length == 0 ? 0 : rows[^1].StartMm + rows[^1].LengthMm;

        string aria = $"Stock {stock.Index}: {rows.Length} parts, {Mm(stock.WasteMm)} mm waste";
        string sharedCuts = stock.CommonCutCount > 0
            ? $" · shared cuts {Int(stock.CommonCutCount)}"
            : string.Empty;
        (int stockTucks, double stockTuckMm) = TuckDisplay.Summarize(stock);
        if (stockTucks > 0)
            sharedCuts += $" · interlocked tucks {Int(stockTucks)} (−{Mm(stockTuckMm)} mm)";
        string jobMaterialSuffix = ResolveJobMaterialSuffix(job.MaterialKey);

        El(sb, $"<section class=\"stock\" id=\"stock-{Int(section)}\">");
        El(sb,
            $"<h2>Stock {Int(stock.Index)} — {F1(used)} / {Mm(stockLength)} mm used ({Pct(utilization)})" +
            $"{sharedCuts}" +
            $" <span class=\"job\">job {Escape(job.JobId)} · {Escape(job.CrossSection)}{jobMaterialSuffix}</span></h2>");

        El(sb, "<svg viewBox=\"0 0 1000 46\" preserveAspectRatio=\"none\" role=\"img\" " +
               $"aria-label=\"{Escape(aria)}\">");
        El(sb, $"<rect class=\"bar\" x=\"0\" y=\"{BarTop}\" width=\"{ViewBoxWidth}\" height=\"{BarHeight}\"/>");

        if (!stock.HasTailPiece)
        {
            double wasteWidth = (stockLength - lastEnd) / stockLength * ViewBoxWidth;
            if (wasteWidth > 0.01)
            {
                El(sb,
                    $"<rect class=\"waste\" x=\"{Mm(lastEnd / stockLength * ViewBoxWidth)}\" y=\"{BarTop}\" " +
                    $"width=\"{Mm(wasteWidth)}\" height=\"{BarHeight}\"/>");
            }
        }
        else if (stock.IntermediateGapMm > 0.01)
        {
            double gapX = stock.IntermediateGapStartMm / stockLength * ViewBoxWidth;
            double gapW = Math.Max(2, stock.IntermediateGapMm / stockLength * ViewBoxWidth);
            bool isReusableRemnant = stock.RemnantMm is double gapRem && gapRem > 0;
            string gapClass = isReusableRemnant ? "inter-remnant" : "inter-scrap";
            string gapTitle = isReusableRemnant
                ? $"Isolated intermediate remnant (reusable) {Mm(stock.IntermediateGapMm)} mm · drops ahead of chuck"
                : $"Isolated intermediate scrap (drops) {Mm(stock.IntermediateGapMm)} mm · ahead of chuck";
            El(sb,
                $"<rect class=\"zone {gapClass}\" x=\"{Mm(gapX)}\" y=\"{BarTop}\" width=\"{Mm(gapW)}\" height=\"{BarHeight}\">" +
                $"<title>{Escape(gapTitle)}</title></rect>");
        }

        StockBarStartZones startZones = StockBarGeometry.BuildStartZones(
            settings.StartGapMm, settings.HeadTrimMm, settings.KerfMm, stockLength, ViewBoxWidth);
        if (startZones.StartGapWidth > 0)
        {
            El(sb,
                $"<rect class=\"zone start-gap\" x=\"0\" y=\"{BarTop}\" width=\"{Mm(startZones.StartGapWidth)}\" height=\"{BarHeight}\">" +
                $"<title>Start gap {Mm(settings.StartGapMm)} mm</title></rect>");
        }

        if (startZones.HeadTrimWidth > 0)
        {
            El(sb,
                $"<rect class=\"zone head-trim\" x=\"{Mm(startZones.HeadTrimX)}\" y=\"{BarTop}\" width=\"{Mm(startZones.HeadTrimWidth)}\" height=\"{BarHeight}\">" +
                $"<title>Head trim {Mm(settings.HeadTrimMm)} mm + kerf {Mm(settings.KerfMm)} mm ({Mm(settings.HeadTrimConsumedMm)} mm)</title></rect>");
        }

        if (settings.RightClampDeadzoneMm > 0 && !stock.HasTailPiece)
        {
            double width = Math.Min(ViewBoxWidth, settings.RightClampDeadzoneMm / stockLength * ViewBoxWidth);
            double x = Math.Max(0, ViewBoxWidth - width);
            El(sb,
                $"<rect class=\"zone clamp\" x=\"{Mm(x)}\" y=\"{BarTop}\" width=\"{Mm(width)}\" height=\"{BarHeight}\">" +
                $"<title>Right clamp {Mm(settings.RightClampDeadzoneMm)} mm</title></rect>");
        }

        // Part rects share their scaling with the desktop UI; only the drawing lives here.
        var segments = StockBarGeometry.Build(
            rows.Select(r => (r.InstanceId, r.StartMm, r.LengthMm, SharedCutBefore: false, r.IsTailPiece)),
            stockLength,
            ViewBoxWidth);

        for (int i = 0; i < segments.Length; i++)
        {
            StockBarSegment segment = segments[i];
            string end = Mm(segment.StartMm + segment.LengthMm);
            string cls = segment.IsTailPiece ? "part tail-piece" : $"part p{Int(i % PartFills.Length)}";
            string title = segment.IsTailPiece
                ? $"{segment.InstanceId} [TAIL · KEEP IN CHUCK · RAW REAR END] · {Mm(segment.LengthMm)} mm · {Mm(segment.StartMm)}–{end}"
                : $"{segment.InstanceId} · {Mm(segment.LengthMm)} mm · {Mm(segment.StartMm)}–{end}";

            El(sb,
                $"<rect class=\"{cls}\" x=\"{Mm(segment.X)}\" y=\"{BarTop}\" " +
                $"width=\"{Mm(segment.Width)}\" height=\"{BarHeight}\">" +
                $"<title>{Escape(title)}</title></rect>");
        }

        // Interlocked spans overlap in millimetres; the part rects above are clamped so they never
        // paint over each other, and the true tuck overlap is drawn here as its own band (skipping
        // non-tuck shared-miter overlaps so the SVG matches the tuck legend and desktop StockBar).
        for (int i = 1; i < segments.Length; i++)
        {
            StockBarSegment segment = segments[i];
            if (!segment.HasOverlapBefore)
                continue;

            PlacedRow row = rows[i];
            bool isTuck = TuckDisplay.IsTuck(row, i);
            if (!isTuck)
                continue;

            double overlapMm = Math.Max(0, Math.Min(rows[i - 1].StartMm + rows[i - 1].LengthMm, row.StartMm + row.LengthMm) - row.StartMm);
            double drawWidth = Math.Max(1.5, segment.OverlapWidth);
            double drawX = Math.Clamp(segment.OverlapX + (segment.OverlapWidth - drawWidth) / 2, 0, Math.Max(0, ViewBoxWidth - drawWidth));
            string overlapTitle = $"{row.InstanceId} {TuckDisplay.Describe(row, rows[i - 1].InstanceId)} · spans overlap {Mm(overlapMm)} mm";
            El(sb,
                $"<rect class=\"interlock tuck\" x=\"{Mm(drawX)}\" y=\"{BarTop}\" " +
                $"width=\"{Mm(drawWidth)}\" height=\"{BarHeight}\">" +
                $"<title>{Escape(overlapTitle)}</title></rect>");
        }

        // Non-occluding physical clamp boundary overlay when a tail piece sits inside the chuck.
        if (settings.RightClampDeadzoneMm > 0 && stock.HasTailPiece)
        {
            double width = Math.Min(ViewBoxWidth, settings.RightClampDeadzoneMm / stockLength * ViewBoxWidth);
            double x = Math.Max(0, ViewBoxWidth - width);
            El(sb,
                $"<rect class=\"clamp-overlay\" x=\"{Mm(x)}\" y=\"{BarTop - 2}\" width=\"{Mm(width)}\" height=\"{BarHeight + 4}\">" +
                $"<title>Physical clamp boundary ({Mm(settings.RightClampDeadzoneMm)} mm) — no laser cut inside this zone</title></rect>");
            El(sb,
                $"<line class=\"clamp-boundary\" x1=\"{Mm(x)}\" y1=\"2\" x2=\"{Mm(x)}\" y2=\"{BarTop + BarHeight + 6}\"/>");
        }

        El(sb, "</svg>");

        if (stock.HasTailPiece && stock.TailPlacement is PlacedRow tailRow)
        {
            string dropInfo;
            if (stock.IntermediateGapMm <= 0)
            {
                dropInfo = "No isolated intermediate scrap drops ahead of it.";
            }
            else if (stock.RemnantMm is double gapRem && gapRem > 0)
            {
                dropInfo = $"Ahead of it, a <b>{Mm3(gapRem)} mm</b> isolated intermediate piece drops (reusable remnant).";
            }
            else
            {
                dropInfo = $"Ahead of it, a <b>{Mm3(stock.IntermediateGapMm)} mm</b> isolated piece drops as <b>SCRAP</b>.";
            }

            El(sb,
                "<p class=\"tail-notice\">" +
                $"<b>CLAMP TAIL RECOVERY (+{Mm(stock.RecoveredClampMm)} mm):</b> " +
                $"<b>{Escape(tailRow.InstanceId)}</b> was moved to the bar end by optimization and stays <b>GOOD in the chuck</b> " +
                "(rear 90° end left raw — no rear cut). " +
                $"{dropInfo}</p>");
        }

        AppendCutTable(sb, stock, rows, settings, stockLength, angleMode);

        El(sb, "<ol class=\"placements\">");
        for (int i = 0; i < rows.Length; i++)
        {
            PlacedRow row = rows[i];
            string? orientation = OrientationBadgeText(row);
            string orientationNote = orientation is null ? string.Empty : " · " + orientation;
            if (TuckDisplay.IsTuck(row, i))
                orientationNote += " · " + Escape(TuckDisplay.Describe(row, rows[i - 1].InstanceId));
            El(sb,
                $"<li><b>{Escape(row.InstanceId)}</b> · {Escape(row.DefinitionId)} · {Mm(row.LengthMm)} mm · " +
                $"{Mm(row.StartMm)}–{Mm(row.StartMm + row.LengthMm)}{orientationNote}</li>");
        }

        El(sb, "</ol>");
        El(sb, "</section>");
    }

    /// <summary>
    /// The stock's cut schedule as HTML text beside its bar: the same seven columns, the same
    /// shared-cut marker and the same remnant as the Markdown report, because both are
    /// renderings of one <see cref="PrototypeResult"/>.
    /// </summary>
    private static void AppendCutTable(
        StringBuilder sb,
        StockRow stock,
        PlacedRow[] rows,
        PrototypeRunSettings settings,
        double stockLength,
        CutAngleDisplayMode angleMode)
    {
        El(sb, "<table class=\"cuts\">");
        El(sb, "<caption>Cut schedule, left to right</caption>");
        El(sb,
            "<thead><tr><th>Seq</th><th>Part</th><th>Length (mm)</th><th>Left cut</th>" +
            "<th>Right cut</th><th>Starts at (mm)</th><th>Ends at (mm)</th></tr></thead>");
        El(sb, "<tbody>");

        for (int i = 0; i < rows.Length; i++)
        {
            PlacedRow row = rows[i];
            string? badge = OrientationBadgeText(row);
            string tailBadge = row.IsTailPiece
                ? " <span class=\"tail-badge\">KEEP IN CHUCK · TAIL</span>"
                : string.Empty;
            bool isTuck = TuckDisplay.IsTuck(row, i);
            string tuckBadge = isTuck
                ? $" <span class=\"tuck-badge\">INTERLOCKED · TUCK · −{Mm3(TuckDisplay.RecoveredMm(row, i))} mm</span>"
                : string.Empty;
            string partCell = Escape(row.InstanceId)
                + (badge is not null ? $" <span class=\"flipped-badge\">{badge}</span>" : string.Empty)
                + tuckBadge
                + tailBadge;
            string rightCutCell = row.IsTailPiece
                ? "Raw 90° (no cut — stays in chuck)"
                : CutCell(row.RightEnd, null, angleMode);
            string leftCutCell = isTuck
                ? CutCell(row.LeftEnd, null, angleMode) + " · " + Escape(TuckDisplay.Describe(row, rows[i - 1].InstanceId))
                : CutCell(row.LeftEnd, row.CommonCutPartnerId, angleMode);
            El(sb,
                $"<tr><td>{Int(i + 1)}</td><td>{partCell}</td><td>{Mm3(row.LengthMm)}</td>" +
                $"<td>{leftCutCell}</td>" +
                $"<td>{rightCutCell}</td>" +
                $"<td>{Mm3(row.StartMm)}</td><td>{Mm3(row.StartMm + row.LengthMm)}</td></tr>");
        }

        El(sb, "</tbody>");
        El(sb, "</table>");

        if (stock.HasTailPiece)
        {
            string summary = stock.IntermediateGapMm <= 0
                ? $"No isolated intermediate scrap before tail piece (<b>+{Mm3(stock.RecoveredClampMm)} mm</b> clamp reclaimed)."
                : stock.RemnantMm is double rem && rem > 0
                    ? $"Isolated intermediate remnant before tail piece: <b>{Mm3(rem)} mm</b> (reusable · <b>+{Mm3(stock.RecoveredClampMm)} mm</b> clamp reclaimed)."
                    : $"Isolated intermediate scrap before tail piece: <b>{Mm3(stock.IntermediateGapMm)} mm</b> (drops as scrap · <b>+{Mm3(stock.RecoveredClampMm)} mm</b> clamp reclaimed).";
            El(sb, $"<p class=\"remnant\">{summary}</p>");
        }
        else
        {
            double usable = stockLength - settings.EffectiveStartMm - settings.RightClampDeadzoneMm;
            // A classified stock says whether its offcut is worth putting back (Gap 3); an
            // unclassified, hand-built row keeps the pre-Gap-3 sentence.
            double reusable = stock.RemnantMm ?? stock.WasteMm;
            string remnantLabel = stock.RemnantMm is double remnant && remnant <= 0
                ? $"Waste at the right-hand end: <b>{Mm3(stock.WasteMm)} mm</b>"
                : $"Remnant at the right-hand end: <b>{Mm3(reusable)} mm</b>";
            El(sb,
                $"<p class=\"remnant\">{remnantLabel} " +
                $"({Mm3(usable)} mm usable - {Mm3(Math.Max(0, usable - stock.WasteMm))} mm used).</p>");
        }
    }

    /// <summary>
    /// One cut cell. An end that was never recorded is a review item, never a square end; a
    /// merged boundary names its partner and says that one cut serves both faces.
    /// </summary>
    private static string CutCell(EndCutDto? end, string? commonCutPartnerId, CutAngleDisplayMode angleMode)
    {
        string text = Escape((end ?? EndCutDto.Unknown).Describe(angleMode));
        return commonCutPartnerId is null
            ? text
            : text + $" · shared with {Escape(commonCutPartnerId)} (one saw cut produces both faces)";
    }

    private static string ConventionParagraph(CutAngleDisplayMode angleMode) => angleMode switch
    {
        CutAngleDisplayMode.NormalVsAxis =>
            "<p class=\"convention\">Cut angles are the measured cut-plane normal against the " +
            "tube axis (normal-vs-axis), in degrees: 0° is a square end and 45° is a 45° miter. " +
            "They are not deviation from square and not the saw's own setting " +
            "(saw = 90° - normal). A cut marked <em>shared</em> is one saw cut that produces " +
            "both faces.</p>",
        CutAngleDisplayMode.SawSetting =>
            "<p class=\"convention\">Cut angles are shown as saw-setting degrees " +
            "(saw = 90° - normal): 90° is a square end and 45° is a 45° miter. " +
            "A cut marked <em>shared</em> is one saw cut that produces both faces.</p>",
        CutAngleDisplayMode.Both =>
            "<p class=\"convention\">Cut angles show both the measured cut-plane normal against the " +
            "tube axis (normal-vs-axis: 0° is square) and the saw's own setting " +
            "(saw = 90° - normal: 90° is square). A cut marked <em>shared</em> is one saw cut that " +
            "produces both faces.</p>",
        _ => throw new ArgumentOutOfRangeException(nameof(angleMode), angleMode, "Unknown cut angle display mode."),
    };

    private static void AppendMaterialSummary(StringBuilder sb, MaterialEstimate estimate)
    {
        MaterialSpec spec = estimate.Spec;
        MaterialPreset preset = MaterialEstimator.FindPreset(spec.MaterialKey);
        string materialName = string.Equals(preset.Key, "custom", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(spec.MaterialKey)
            && !string.Equals(spec.MaterialKey, "custom", StringComparison.OrdinalIgnoreCase)
                ? spec.MaterialKey
                : preset.DisplayName;
        string unitSuffix = spec.PricingMode == MaterialPricingMode.PerKg ? "kg" : "m";
        string currency = string.IsNullOrWhiteSpace(spec.CurrencySymbol) ? "$" : spec.CurrencySymbol;

        El(sb, "<section class=\"material\">");
        El(sb, "<h2>Material &amp; Purchasing Summary</h2>");
        El(sb,
            "<p class=\"meta\">" +
            $"material: {Escape(materialName)} · density: {Mm(spec.DensityKgPerM3)} kg/m³ · " +
            $"unit price: {Escape(currency)}{F2(spec.UnitPrice)}/{unitSuffix}</p>");

        El(sb, "<ul class=\"totals material-totals\">");
        El(sb, $"<li>purchased length: <b>{F2(estimate.TotalPurchasedLengthM)} m</b></li>");
        El(sb, $"<li>purchased weight: <b>{F2(estimate.TotalPurchasedWeightKg)} kg</b></li>");
        El(sb, $"<li>net parts: <b>{F2(estimate.NetPartWeightKg)} kg</b></li>");
        El(sb, $"<li>remnants: <b>{F2(estimate.RemnantWeightKg)} kg</b></li>");
        El(sb, $"<li>scrap: <b>{F2(estimate.ScrapWeightKg)} kg</b></li>");
        El(sb, $"<li>total cost: <b>{Escape(currency)}{F2(estimate.TotalCost)}</b></li>");
        El(sb, $"<li>scrap cost: <b>{Escape(currency)}{F2(estimate.ScrapCost)}</b></li>");
        El(sb, "</ul>");

        if (estimate.PurchasingLines.IsDefaultOrEmpty)
        {
            El(sb, "<p class=\"none\">No stock bars required.</p>");
        }
        else
        {
            bool showMaterial = estimate.PurchasingLines.Any(l => !string.IsNullOrWhiteSpace(l.MaterialDisplayName));
            El(sb, "<table class=\"cuts purchasing\">");
            El(sb, "<caption>Stock bars to purchase</caption>");
            El(sb, showMaterial
                ? "<thead><tr><th>Cross-section</th><th>Material</th><th>Stock length (mm)</th><th>Bars</th>" +
                  "<th>Total length (m)</th><th>Single bar (kg)</th><th>Total weight (kg)</th>" +
                  "<th>Estimated cost</th></tr></thead>"
                : "<thead><tr><th>Cross-section</th><th>Stock length (mm)</th><th>Bars</th>" +
                  "<th>Total length (m)</th><th>Single bar (kg)</th><th>Total weight (kg)</th>" +
                  "<th>Estimated cost</th></tr></thead>");
            El(sb, "<tbody>");

            foreach (PurchasingLine line in estimate.PurchasingLines)
            {
                string materialCell = showMaterial ? $"<td>{Escape(line.MaterialDisplayName)}</td>" : string.Empty;
                El(sb,
                    $"<tr><td>{Escape(line.CrossSection)}</td>" +
                    materialCell +
                    $"<td>{Mm(line.StockLengthMm)}</td>" +
                    $"<td>{Int(line.BarCount)}</td>" +
                    $"<td>{F3(line.TotalLengthM)}</td>" +
                    $"<td>{F3(line.SingleBarWeightKg)}</td>" +
                    $"<td>{F3(line.TotalWeightKg)}</td>" +
                    $"<td>{Escape(currency)}{F2(line.EstimatedCost)}</td></tr>");
            }

            El(sb, "</tbody>");
            El(sb, "</table>");
        }

        El(sb, "</section>");
    }

    private static void AppendAttention(StringBuilder sb, PrototypeResult result)
    {
        UnplacedPart[] unplaced = result.Jobs.SelectMany(j => j.Unplaced).ToArray();
        DefinitionReport[] notReady = result.Definitions.Where(d => !d.PlacementReady).ToArray();

        El(sb, "<section class=\"attention\">");
        El(sb, "<h2>Needs attention</h2>");

        if (unplaced.Length == 0 && result.Blocked.Length == 0 && notReady.Length == 0 && result.Warnings.Length == 0)
        {
            El(sb, "<p class=\"none\">None.</p>");
            El(sb, "</section>");
            return;
        }

        if (unplaced.Length > 0)
        {
            El(sb, $"<h3>Unplaced ({Int(unplaced.Length)})</h3>");
            El(sb, "<ul>");
            foreach (UnplacedPart part in unplaced)
            {
                El(sb,
                    $"<li><b>{Escape(part.InstanceId.Value)}</b> · {Mm(part.LengthMm)} mm — " +
                    $"{Escape(part.Reason)}</li>");
            }

            El(sb, "</ul>");
        }

        if (result.Blocked.Length > 0)
        {
            El(sb, $"<h3>Blocked ({Int(result.Blocked.Length)} definitions, {Int(result.TotalBlocked)} instances)</h3>");
            El(sb, "<ul>");
            foreach (BlockedDefinition definition in result.Blocked)
            {
                El(sb,
                    $"<li><b>{Escape(definition.DefinitionId)}</b> × {Int(definition.Quantity)} — " +
                    $"{Escape(definition.Reason)}</li>");
            }

            El(sb, "</ul>");
        }

        if (notReady.Length > 0)
        {
            El(sb, $"<h3>Review ({Int(result.TotalReviewQuantity)} instances in {Int(notReady.Length)} definitions)</h3>");
            El(sb, "<ul>");
            foreach (DefinitionReport definition in notReady)
            {
                string reason = definition.Failures.FirstOrDefault() ?? "no failure recorded";
                El(sb,
                    $"<li><b>{Escape(definition.DefinitionId)}</b> × {Int(definition.Quantity)} — " +
                    $"{Escape(reason)}</li>");
            }

            El(sb, "</ul>");
        }

        if (result.Warnings.Length > 0)
        {
            El(sb, $"<h3>Warnings ({Int(result.Warnings.Length)})</h3>");
            El(sb, "<ul class=\"warnings\">");
            foreach (string warning in result.Warnings)
                El(sb, $"<li>{Escape(warning)}</li>");
            El(sb, "</ul>");
        }

        El(sb, "</section>");
    }

    private static string ResolveJobMaterialSuffix(string? materialKey)
    {
        if (string.IsNullOrWhiteSpace(materialKey))
            return string.Empty;

        MaterialPreset preset = MaterialEstimator.FindPreset(materialKey);
        string name = string.Equals(preset.Key, "custom", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(materialKey.Trim(), "custom", StringComparison.OrdinalIgnoreCase)
            ? materialKey.Trim()
            : preset.DisplayName;
        return $" · {Escape(name)}";
    }

    private static double OverallUtilization(PrototypeResult result)
    {
        double capacity = result.Jobs.Sum(
            j => j.Stocks.Sum(s => s.StockLengthMm > 0 ? s.StockLengthMm : result.Settings.StockLengthMm));
        if (capacity <= 0)
            return 0;

        double used = result.Jobs.Sum(j => j.Stocks.Sum(s =>
            Math.Max(0.0, s.Placements.Sum(p => p.LengthMm + (p.ProfileAdvanceMm < 0 ? p.ProfileAdvanceMm : 0.0)))));
        return Math.Min(1.0, used / capacity);
    }

    private static string? OrientationBadgeText(PlacedRow row)
    {
        bool hasRoll = Math.Abs(row.RollDegrees) > 1e-6;
        if (row.IsReversed && hasRoll)
            return string.Create(CultureInfo.InvariantCulture, $"↻ Flipped 180° · ⟲ {row.RollDegrees:0.#}°");
        if (row.IsReversed)
            return "↻ Flipped 180°";
        if (hasRoll)
            return string.Create(CultureInfo.InvariantCulture, $"⟲ {row.RollDegrees:0.#}°");
        return null;
    }

    private static void El(StringBuilder sb, string text) => sb.Append(text).Append('\n');

    private static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string F1(double value) => value.ToString("F1", CultureInfo.InvariantCulture);

    private static string F2(double value) => value.ToString("F2", CultureInfo.InvariantCulture);

    private static string F3(double value) => value.ToString("F3", CultureInfo.InvariantCulture);

    private static string Mm(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static string Mm3(double value) => value.ToString("F3", CultureInfo.InvariantCulture);

    private static string Pct(double fraction) => (fraction * 100).ToString("F1", CultureInfo.InvariantCulture) + " %";

    // Every text value goes through here: markup characters are escaped and line breaks become
    // <br>, because worker reasons are frequently multi-line.
    private static string Escape(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        string normalized = value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var sb = new StringBuilder(normalized.Length + 16);
        foreach (char c in normalized)
        {
            switch (c)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '"': sb.Append("&quot;"); break;
                case '\'': sb.Append("&#39;"); break;
                case '\n': sb.Append("<br>"); break;
                default: sb.Append(c); break;
            }
        }

        return sb.ToString();
    }

    private const string Style = """
        :root { color-scheme: light; }
        html { background: #fff; color: #1b1b1b; }
        body { margin: 2rem auto; max-width: 1080px; padding: 0 1rem;
               font: 14px/1.45 -apple-system, "Segoe UI", Roboto, Helvetica, Arial, sans-serif; }
        h1 { font-size: 1.6rem; margin: 0 0 .25rem; }
        h2 { font-size: 1.05rem; margin: 1.5rem 0 .5rem; }
        h2 .job { font-weight: 400; color: #666; font-size: .85rem; margin-left: .5rem; }
        h3 { font-size: .95rem; margin: 1rem 0 .25rem; }
        .meta { color: #555; margin: 0 0 .75rem; }
        .totals, .legend { display: flex; flex-wrap: wrap; gap: .25rem 1.25rem; list-style: none;
                           padding: 0; margin: 0; }
        .totals { padding-bottom: .75rem; border-bottom: 1px solid #ddd; }
        .legend { padding: .5rem 0 .25rem; color: #555; font-size: .8rem; }
        .totals b { font-variant-numeric: tabular-nums; }
        .swatch { display: inline-block; width: .85rem; height: .85rem; vertical-align: -.1rem;
                  margin-right: .35rem; border: 1px solid #bbb; }
        .swatch.part { background: linear-gradient(90deg,
            #4f7cac 0 25%, #5b9e8f 25% 50%, #b07aa1 50% 75%, #c98b3e 75% 100%); }
        .swatch.tail-piece { background: #10b981; border-color: #047857; }
        .swatch.inter-scrap { background: #d97706; border-color: #92400e; }
        .swatch.waste { background: #e4e4e4; }
        .swatch.interlock { background: repeating-linear-gradient(45deg, #7c3aed 0 2px, #ede9fe 2px 4px); border-color: #5b21b6; }
        .swatch.start-gap { background: #d9a441; }
        .swatch.head-trim { background: #c96f32; }
        .swatch.clamp { background: #c05a5a; }
        .stock { break-inside: avoid; }
        svg { display: block; width: 100%; height: 46px; margin: .25rem 0 .5rem; }
        rect.bar { fill: #f2f2f2; }
        rect.waste { fill: #e4e4e4; }
        rect.zone.start-gap { fill: #d9a441; fill-opacity: .55; }
        rect.zone.head-trim { fill: #c96f32; fill-opacity: .60; }
        rect.zone.clamp { fill: #c05a5a; fill-opacity: .45; }
        rect.zone.inter-scrap { fill: #f59e0b; fill-opacity: .65; stroke: #b45309; stroke-width: .75; }
        rect.zone.inter-remnant { fill: #34d399; fill-opacity: .35; stroke: #059669; stroke-width: .75; }
        rect.part { min-width: 2px; stroke: #fff; stroke-width: .5; }
        rect.part.p0 { fill: #4f7cac; } rect.part.p1 { fill: #5b9e8f; }
        rect.part.p2 { fill: #b07aa1; } rect.part.p3 { fill: #c98b3e; }
        rect.part.p4 { fill: #7a8f4a; } rect.part.p5 { fill: #8d7fb5; }
        rect.part.tail-piece { fill: #10b981; stroke: #065f46; stroke-width: 1; }
        rect.interlock { fill: #7c3aed; fill-opacity: .55; stroke: #4c1d95; stroke-width: .75; stroke-dasharray: 2 1; pointer-events: all; }
        rect.interlock.tuck { fill: #a855f7; }
        .tuck-badge { display: inline-block; margin-left: .35rem; padding: .04rem .35rem;
                      background: #ede9fe; border: 1px solid #6d28d9; color: #2e1065;
                      font-weight: 700; font-size: .72rem; border-radius: 3px; white-space: nowrap; }
        rect.clamp-overlay { fill: none; stroke: #dc2626; stroke-width: 1.5; stroke-dasharray: 4 3; pointer-events: none; }
        line.clamp-boundary { stroke: #dc2626; stroke-width: 2; pointer-events: none; }
        .tail-notice { margin: .2rem 0 .6rem; padding: .45rem .65rem; background: #ecfdf5;
                       border-left: 3px solid #059669; color: #064e3b; font-size: .84rem; }
        .tail-badge { display: inline-block; margin-left: .35rem; padding: .04rem .35rem;
                      background: #d1fae5; border: 1px solid #059669; color: #064e3b;
                      font-weight: 700; font-size: .72rem; border-radius: 3px; white-space: nowrap; }
        .placements { margin: 0; padding-left: 1.25rem; color: #333; }
        .placements li { font-variant-numeric: tabular-nums; }
        .convention { color: #555; font-size: .85rem; margin: .5rem 0 1rem; }
        table.cuts { border-collapse: collapse; margin: .25rem 0 .5rem; font-size: .85rem;
                     font-variant-numeric: tabular-nums; }
        table.cuts caption { caption-side: top; text-align: left; color: #555; padding-bottom: .2rem; }
        table.cuts th, table.cuts td { border-bottom: 1px solid #e4e4e4; padding: .15rem .75rem .15rem 0;
                                       text-align: left; vertical-align: top; }
        table.cuts th { color: #555; font-weight: 600; }
        .flipped-badge { display: inline-block; margin-left: .35rem; padding: .04rem .35rem;
                         background: #dee7f6; border: 1px solid #31547e; color: #08111f;
                         font-weight: 600; font-size: .72rem; border-radius: 3px; white-space: nowrap; }
        .remnant { margin: 0 0 .5rem; color: #333; font-variant-numeric: tabular-nums; }
        .material { margin-top: 2rem; border-top: 1px solid #ddd; padding-top: .5rem; break-inside: avoid; }
        .material-totals { border-bottom: none; padding-bottom: .5rem; }
        .attention { margin-top: 2rem; border-top: 1px solid #ddd; padding-top: .5rem; }
        .attention ul { margin: .25rem 0 0; padding-left: 1.25rem; }
        .none { color: #555; }
        footer { margin-top: 2rem; border-top: 1px solid #ddd; padding-top: .75rem;
                 color: #666; font-size: .85rem; }
        @media print { body { margin: 0; max-width: none; } }
        """;
}
