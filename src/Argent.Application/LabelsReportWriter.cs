using System.Globalization;
using System.Text;

namespace Argent.Application;

/// <summary>
/// Writes self-contained, print-ready <c>labels.html</c> (inline CSS and SVG only — no JavaScript,
/// no external assets) with one workshop sticker card per placed part instance in physical bar and
/// left-to-right cut sequence order.
/// </summary>
public static class LabelsReportWriter
{
    private const int NarrowUnit = 1;
    private const int WideUnit = 3;
    private const int BarcodeHeight = 26;

    // Standard Code-39 9-element patterns (bar, space, bar, space, bar, space, bar, space, bar).
    // 'w' = wide (3 units), 'n' = narrow (1 unit).
    private static readonly (char Key, string Pattern)[] Code39Table =
    {
        ('0', "nnnwwnwnn"), ('1', "wnnwnnnnw"), ('2', "nnwwnnnnw"), ('3', "wnwwnnnnn"),
        ('4', "nnnwwnnnw"), ('5', "wnnwwnnnn"), ('6', "nnwwwnnnn"), ('7', "nnnwnnwnw"),
        ('8', "wnnwnnwnn"), ('9', "nnwwnnwnn"), ('A', "wnnnnwnnw"), ('B', "nnwnnwnnw"),
        ('C', "wnwnnwnnn"), ('D', "nnnnwwnnw"), ('E', "wnnnwwnnn"), ('F', "nnwnwwnnn"),
        ('G', "nnnnnwwnw"), ('H', "wnnnnwwnn"), ('I', "nnwnnwwnn"), ('J', "nnnnwwwnn"),
        ('K', "wnnnnnnww"), ('L', "nnwnnnnww"), ('M', "wnwnnnnwn"), ('N', "nnnnwnnww"),
        ('O', "wnnnwnnwn"), ('P', "nnwnwnnwn"), ('Q', "nnnnnnwww"), ('R', "wnnnnnwwn"),
        ('S', "nnwnnnwwn"), ('T', "nnnnwnwwn"), ('U', "wwnnnnnnw"), ('V', "nwwnnnnnw"),
        ('W', "wwwnnnnnn"), ('X', "nwnnwnnnw"), ('Y', "wwnnwnnnn"), ('Z', "nwwnwnnnn"),
        ('-', "nwnnnnwnw"), ('.', "wwnnnnwnn"), (' ', "nwwnnnwnn"), ('$', "nwnwnwnnn"),
        ('/', "nwnwnnnwn"), ('+', "nwnnnwnwn"), ('%', "nnnwnwnwn"),
    };

    private const string StartStopPattern = "nwnnwnwnn"; // '*'

    private static readonly Dictionary<char, string> Code39Lookup = BuildCode39Lookup();

    /// <summary>Writes <c>labels.html</c> into <paramref name="outputDirectory"/> and returns its path.</summary>
    public static string Write(
        PrototypeResult result,
        string outputDirectory,
        CutAngleDisplayMode angleMode = CutAngleDisplayMode.Both)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        Directory.CreateDirectory(outputDirectory);

        string path = Path.Combine(outputDirectory, "labels.html");
        File.WriteAllText(path, Html(result, angleMode), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    private static string Html(PrototypeResult result, CutAngleDisplayMode angleMode)
    {
        var sb = new StringBuilder(16 * 1024);

        string title = "Cut-Part Labels — " + (result.Jobs.Length == 0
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

        El(sb, "<header class=\"sheet-header\">");
        El(sb, "<h1>Cut-Part Workshop Labels</h1>");
        El(sb,
            "<p class=\"meta\">" +
            $"labels: <b>{Int(result.TotalPlaced)}</b> · stocks: <b>{Int(result.TotalStocks)}</b> · " +
            $"angles: <b>{Escape(AngleModeLabel(angleMode))}</b></p>");
        El(sb, "</header>");

        if (result.TotalPlaced == 0)
        {
            El(sb, "<p class=\"empty\">No placed parts to label.</p>");
        }
        else
        {
            El(sb, "<main class=\"label-grid\">");
            foreach (JobReport job in result.Jobs)
            {
                foreach (StockRow stock in job.Stocks)
                {
                    PlacedRow[] ordered = stock.Placements.OrderBy(p => p.StartMm).ToArray();
                    int totalOnStock = ordered.Length;
                    for (int i = 0; i < totalOnStock; i++)
                    {
                        AppendCard(sb, job, stock, ordered[i], i + 1, totalOnStock, angleMode);
                    }
                }
            }

            El(sb, "</main>");
        }

        El(sb, "</body></html>");
        return sb.ToString();
    }

    private static void AppendCard(
        StringBuilder sb,
        JobReport job,
        StockRow stock,
        PlacedRow row,
        int seq,
        int totalOnStock,
        CutAngleDisplayMode angleMode)
    {
        string leftCut = (row.LeftEnd ?? EndCutDto.Unknown).Describe(angleMode);
        string rightCut = row.IsTailPiece
            ? "Raw 90° (no cut — stays in chuck)"
            : (row.RightEnd ?? EndCutDto.Unknown).Describe(angleMode);
        double endMm = row.StartMm + row.LengthMm;

        El(sb, row.IsTailPiece ? "<article class=\"label tail-label\">" : "<article class=\"label\">");

        El(sb, "<div class=\"label-top\">");
        El(sb, $"<span class=\"badge\">Stock {Int(stock.Index)} · Cut #{Int(seq)}/{Int(totalOnStock)}</span>");
        El(sb, $"<span class=\"profile\">{Escape(job.CrossSection)}</span>");
        El(sb, "</div>");

        bool hasRoll = Math.Abs(row.RollDegrees) > 1e-6;
        string? labelBadge = (row.IsReversed, hasRoll) switch
        {
            (true, true) => string.Create(CultureInfo.InvariantCulture, $"↻ FLIPPED 180° · ⟲ {row.RollDegrees:0.#}°"),
            (true, false) => "↻ FLIPPED 180°",
            (false, true) => string.Create(CultureInfo.InvariantCulture, $"⟲ {row.RollDegrees:0.#}°"),
            _ => null,
        };
        string tailBadge = row.IsTailPiece
            ? " <span class=\"tail-badge\">KEEP IN CHUCK · RAW REAR END</span>"
            : string.Empty;
        El(sb, $"<div class=\"part-id\">{Escape(row.InstanceId)}" +
               (labelBadge is not null ? $" <span class=\"flipped-badge\">{labelBadge}</span>" : string.Empty) +
               tailBadge +
               "</div>");

        El(sb, "<div class=\"dims\">");
        El(sb, $"<span class=\"length\">{F1(row.LengthMm)} mm</span>");
        El(sb, $"<span class=\"station\">Station {Mm(row.StartMm)}–{Mm(endMm)} mm</span>");
        El(sb, "</div>");

        El(sb, "<div class=\"cuts\">");
        El(sb, $"<div class=\"cut-row\"><span class=\"cut-tag\">L:</span> <span class=\"cut-val\">{Escape(leftCut)}</span>");
        if (row.CommonCutPartnerId is not null)
        {
            El(sb, $" <span class=\"shared-badge\">SHARED CUT · {Escape(row.CommonCutPartnerId)}</span>");
        }

        El(sb, "</div>");
        El(sb, $"<div class=\"cut-row\"><span class=\"cut-tag\">R:</span> <span class=\"cut-val\">{Escape(rightCut)}</span></div>");
        El(sb, "</div>");

        AppendBarcodeSvg(sb, row.InstanceId);

        El(sb, "</article>");
    }

    internal static string NormalizeCode39Payload(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "PART";

        var sb = new StringBuilder(value.Length);
        bool lastWasDash = false;
        foreach (char raw in value)
        {
            char mapped = raw switch
            {
                'İ' or 'ı' or 'I' or 'i' => 'I',
                'Ş' or 'ş' => 'S',
                'Ğ' or 'ğ' => 'G',
                'Ü' or 'ü' => 'U',
                'Ö' or 'ö' => 'O',
                'Ç' or 'ç' => 'C',
                _ => char.ToUpperInvariant(raw),
            };

            if (Code39Lookup.ContainsKey(mapped))
            {
                sb.Append(mapped);
                lastWasDash = mapped == '-';
                continue;
            }

            bool decomposedMatch = false;
            foreach (char ch in mapped.ToString().Normalize(NormalizationForm.FormD))
            {
                if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
                    continue;
                char up = char.ToUpperInvariant(ch);
                if (Code39Lookup.ContainsKey(up))
                {
                    sb.Append(up);
                    lastWasDash = up == '-';
                    decomposedMatch = true;
                }
            }

            if (!decomposedMatch && !lastWasDash && sb.Length > 0)
            {
                sb.Append('-');
                lastWasDash = true;
            }
        }

        string normalized = sb.ToString().Trim('-');
        return normalized.Length > 0 ? normalized : "PART";
    }

    private static void AppendBarcodeSvg(StringBuilder sb, string value)
    {
        string displayLabel = string.IsNullOrEmpty(value) ? "PART" : value;
        string encoded = NormalizeCode39Payload(value);
        var patterns = new List<string>(encoded.Length + 2) { StartStopPattern };
        foreach (char c in encoded)
        {
            if (Code39Lookup.TryGetValue(c, out string? pattern))
                patterns.Add(pattern);
        }

        patterns.Add(StartStopPattern);

        var rects = new StringBuilder(512);
        int x = 0;
        for (int p = 0; p < patterns.Count; p++)
        {
            string pattern = patterns[p];
            for (int e = 0; e < pattern.Length; e++)
            {
                int width = pattern[e] == 'w' ? WideUnit : NarrowUnit;
                bool isBar = (e & 1) == 0;
                if (isBar)
                {
                    rects.Append("<rect x=\"")
                         .Append(Int(x))
                         .Append("\" y=\"0\" width=\"")
                         .Append(Int(width))
                         .Append("\" height=\"")
                         .Append(Int(BarcodeHeight))
                         .Append("\"/>");
                }

                x += width;
            }

            // Inter-character narrow space.
            if (p + 1 < patterns.Count)
                x += NarrowUnit;
        }

        int totalWidth = Math.Max(1, x);
        El(sb,
            $"<div class=\"barcode-wrap\"><svg class=\"barcode\" viewBox=\"0 0 {Int(totalWidth)} {Int(BarcodeHeight)}\" " +
            $"preserveAspectRatio=\"none\" role=\"img\" aria-label=\"Barcode for {Escape(displayLabel)}\">" +
            rects +
            "</svg></div>");
    }

    private static string AngleModeLabel(CutAngleDisplayMode mode) => mode switch
    {
        CutAngleDisplayMode.NormalVsAxis => "normal-vs-axis (0° = square)",
        CutAngleDisplayMode.SawSetting => "saw setting (90° = square)",
        CutAngleDisplayMode.Both => "normal-vs-axis + saw setting",
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown cut angle display mode."),
    };

    private static Dictionary<char, string> BuildCode39Lookup()
    {
        var map = new Dictionary<char, string>(Code39Table.Length);
        foreach ((char key, string pattern) in Code39Table)
            map[key] = pattern;
        return map;
    }

    private static void El(StringBuilder sb, string text) => sb.Append(text).Append('\n');

    private static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string F1(double value) => value.ToString("F1", CultureInfo.InvariantCulture);

    private static string Mm(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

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
        * { box-sizing: border-box; }
        html { background: #fff; color: #111; }
        body { margin: 1.25rem auto; max-width: 1100px; padding: 0 1rem;
               font: 13px/1.35 -apple-system, "Segoe UI", Roboto, Helvetica, Arial, sans-serif; }
        .sheet-header { margin-bottom: 1rem; border-bottom: 1px solid #d0d0d0; padding-bottom: .5rem; }
        .sheet-header h1 { font-size: 1.25rem; margin: 0 0 .2rem; }
        .meta { margin: 0; color: #555; font-size: .85rem; }
        .empty { color: #555; font-style: italic; }
        .label-grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(300px, 1fr));
                      gap: .75rem; }
        .label { border: 1.5px solid #222; border-radius: 4px; padding: .6rem .75rem;
                 background: #fff; break-inside: avoid; page-break-inside: avoid;
                 display: flex; flex-direction: column; gap: .35rem; }
        .label-top { display: flex; justify-content: space-between; align-items: baseline;
                     gap: .5rem; border-bottom: 1px solid #ddd; padding-bottom: .25rem; }
        .badge { display: inline-block; background: #1b1b1b; color: #fff; font-weight: 700;
                 font-size: .75rem; padding: .12rem .4rem; border-radius: 2px;
                 font-variant-numeric: tabular-nums; white-space: nowrap; }
        .profile { font-size: .78rem; color: #333; font-weight: 600; text-align: right;
                   overflow-wrap: anywhere; }
        .part-id { font-size: 1.25rem; font-weight: 800; letter-spacing: -.01em; color: #000;
                   overflow-wrap: anywhere; line-height: 1.15; }
        .dims { display: flex; justify-content: space-between; align-items: baseline; gap: .5rem;
                font-variant-numeric: tabular-nums; }
        .length { font-size: 1.05rem; font-weight: 700; color: #111; }
        .station { font-size: .82rem; color: #444; }
        .cuts { font-size: .82rem; border-top: 1px dashed #ccc; padding-top: .3rem;
                display: flex; flex-direction: column; gap: .15rem; font-variant-numeric: tabular-nums; }
        .cut-tag { font-weight: 700; color: #111; display: inline-block; min-width: 1.2rem; }
        .shared-badge { display: inline-block; margin-left: .25rem; padding: .05rem .35rem;
                        background: #fff3cd; border: 1px solid #b58105; color: #664d03;
                        font-weight: 700; font-size: .72rem; border-radius: 2px; }
        .flipped-badge { display: inline-block; margin-left: .3rem; padding: .06rem .35rem;
                         background: #dee7f6; border: 1px solid #31547e; color: #08111f;
                         font-weight: 700; font-size: .68rem; border-radius: 2px; vertical-align: middle; }
        .tail-label { border-color: #059669; }
        .tail-badge { display: inline-block; margin-left: .3rem; padding: .06rem .35rem;
                      background: #d1fae5; border: 1px solid #059669; color: #064e3b;
                      font-weight: 700; font-size: .68rem; border-radius: 2px; vertical-align: middle; }
        .barcode-wrap { margin-top: .2rem; padding-top: .25rem; border-top: 1px solid #eee; }
        svg.barcode { display: block; width: 100%; height: 26px; shape-rendering: crispEdges; }
        svg.barcode rect { fill: #000; }
        @media print {
          body { margin: 0; max-width: none; padding: 0; }
          .sheet-header { display: none; }
          .label-grid { grid-template-columns: repeat(2, 1fr); gap: 6mm; }
          .label { border-color: #000; }
          .badge { -webkit-print-color-adjust: exact; print-color-adjust: exact; }
          .shared-badge { -webkit-print-color-adjust: exact; print-color-adjust: exact; }
          .flipped-badge { -webkit-print-color-adjust: exact; print-color-adjust: exact; }
          .tail-badge { -webkit-print-color-adjust: exact; print-color-adjust: exact; }
        }
        """;
}
