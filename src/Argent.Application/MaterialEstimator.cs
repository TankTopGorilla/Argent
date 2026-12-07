using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Argent.Domain;

namespace Argent.Application;

/// <summary>Standard workshop material density preset.</summary>
public sealed record MaterialPreset(string Key, string DisplayName, double DensityKgPerM3);

/// <summary>How raw bar material is priced by the supplier.</summary>
public enum MaterialPricingMode
{
    PerKg = 0,
    PerMeter = 1,
}

/// <summary>Material density and purchasing price configuration for weight and cost estimation.</summary>
public sealed record MaterialSpec(
    string MaterialKey,
    double DensityKgPerM3,
    MaterialPricingMode PricingMode = MaterialPricingMode.PerKg,
    double UnitPrice = 0,
    string CurrencySymbol = "$");

/// <summary>Aggregated purchasing requirement for one (cross-section, material, stock length) bar SKU.</summary>
public sealed record PurchasingLine(
    string CrossSection,
    double StockLengthMm,
    int BarCount,
    double TotalLengthM,
    double SingleBarWeightKg,
    double TotalWeightKg,
    double EstimatedCost,
    string? MaterialDisplayName = null);

/// <summary>Complete weight, scrap, and purchasing cost breakdown for a nested plan.</summary>
public sealed record MaterialEstimate(
    MaterialSpec Spec,
    ImmutableArray<PurchasingLine> PurchasingLines,
    double TotalPurchasedLengthM,
    double TotalPurchasedWeightKg,
    double NetPartWeightKg,
    double RemnantWeightKg,
    double ScrapWeightKg,
    double TotalCost,
    double ScrapCost);

/// <summary>
/// Pure deterministic estimator of nominal cross-section area, linear weight, purchasing bar
/// totals, net part mass, reusable remnant mass, scrap mass, and material cost.
/// </summary>
public static partial class MaterialEstimator
{
    public const string DefaultMaterialKey = "s235";
    public const double DefaultDensityKgPerM3 = 7850.0;

    /// <summary>Built-in material density presets shown in UI and reports.</summary>
    public static ImmutableArray<MaterialPreset> Presets { get; } = ImmutableArray.Create(
        new MaterialPreset("s235", "S235 / Mild Steel", 7850.0),
        new MaterialPreset("s355", "S355 Structural Steel", 7850.0),
        new MaterialPreset("ss304", "304 Stainless Steel", 7930.0),
        new MaterialPreset("ss316", "316 Stainless Steel", 8000.0),
        new MaterialPreset("al6061", "6061 Aluminum", 2700.0),
        new MaterialPreset("galv", "Galvanized Steel", 7850.0),
        new MaterialPreset("custom", "Custom", DefaultDensityKgPerM3));

    /// <summary>Returns the matching preset by key (case-insensitive), or the <c>custom</c> preset.</summary>
    public static MaterialPreset FindPreset(string? key)
    {
        if (!string.IsNullOrWhiteSpace(key))
        {
            string trimmed = key.Trim();
            foreach (MaterialPreset preset in Presets)
            {
                if (string.Equals(preset.Key, trimmed, StringComparison.OrdinalIgnoreCase))
                    return preset;
            }
        }

        return Presets[^1];
    }

    /// <summary>
    /// Computes the exact nominal cross-section metal area in mm² from measured domain profile dimensions.
    /// </summary>
    public static double ComputeCrossSectionAreaMm2(ProfileDimensions dimensions)
    {
        ArgumentNullException.ThrowIfNull(dimensions);

        return dimensions switch
        {
            TubeProfileDimensions tube => TubeAreaMm2(
                (double)tube.WidthMm,
                (double)tube.HeightMm,
                (double)tube.WallThicknessMm),
            PipeProfileDimensions pipe => PipeAreaMm2(
                (double)pipe.OutsideDiameterMm,
                (double)pipe.WallThicknessMm),
            OpenProfileDimensions open => open.WebThicknessMm is { } web
                ? ChannelAreaMm2((double)open.HeightMm, (double)open.WidthMm, (double)open.FlangeThicknessMm, (double)web)
                : AngleAreaMm2((double)open.HeightMm, (double)open.WidthMm, (double)open.FlangeThicknessMm),
            _ => throw new ArgumentOutOfRangeException(
                nameof(dimensions), dimensions, $"Unsupported profile dimensions type '{dimensions.GetType().Name}'."),
        };
    }

    /// <summary>
    /// Fallback parser that estimates nominal cross-section area (mm²) from a report label such as
    /// <c>"RectangularTube 40x40x4"</c>, <c>"RoundPipe 32x2"</c>, <c>"Channel 80x45x7.789w5.5"</c>,
    /// or <c>"Angle 110x110x9"</c> when <see cref="JobReport.CrossSectionAreaMm2"/> is not populated.
    /// </summary>
    public static bool TryParseCrossSectionAreaMm2(string? crossSection, out double areaMm2)
    {
        areaMm2 = 0;
        if (string.IsNullOrWhiteSpace(crossSection))
            return false;

        string trimmed = crossSection.Trim();

        Match ibeam = IBeamPattern().Match(trimmed);
        if (ibeam.Success
            && TryParsePositive(ibeam.Groups["h"].Value, out double ibH)
            && TryParsePositive(ibeam.Groups["w"].Value, out double ibW)
            && TryParsePositive(ibeam.Groups["f"].Value, out double ibF)
            && TryParsePositive(ibeam.Groups["web"].Value, out double ibWeb))
        {
            areaMm2 = ChannelAreaMm2(ibH, ibW, ibF, ibWeb);
            return areaMm2 > 0;
        }

        Match channel = ChannelPattern().Match(trimmed);
        if (channel.Success
            && TryParsePositive(channel.Groups["h"].Value, out double chH)
            && TryParsePositive(channel.Groups["w"].Value, out double chW)
            && TryParsePositive(channel.Groups["f"].Value, out double chF)
            && TryParsePositive(channel.Groups["web"].Value, out double chWeb))
        {
            areaMm2 = ChannelAreaMm2(chH, chW, chF, chWeb);
            return areaMm2 > 0;
        }

        Match angle = AnglePattern().Match(trimmed);
        if (angle.Success
            && TryParsePositive(angle.Groups["h"].Value, out double anH)
            && TryParsePositive(angle.Groups["w"].Value, out double anW)
            && TryParsePositive(angle.Groups["f"].Value, out double anF))
        {
            areaMm2 = AngleAreaMm2(anH, anW, anF);
            return areaMm2 > 0;
        }

        Match pipe = PipePattern().Match(trimmed);
        if (pipe.Success
            && TryParsePositive(pipe.Groups["od"].Value, out double od)
            && TryParsePositive(pipe.Groups["wall"].Value, out double pipeWall))
        {
            areaMm2 = PipeAreaMm2(od, pipeWall);
            return areaMm2 > 0;
        }

        Match tube = TubePattern().Match(trimmed);
        if (tube.Success
            && TryParsePositive(tube.Groups["w"].Value, out double tW)
            && TryParsePositive(tube.Groups["h"].Value, out double tH)
            && TryParsePositive(tube.Groups["wall"].Value, out double tWall))
        {
            areaMm2 = TubeAreaMm2(tW, tH, tWall);
            return areaMm2 > 0;
        }

        return false;
    }

    /// <summary>
    /// Computes deterministic weight, scrap, and purchasing summaries for <paramref name="result"/>
    /// using <paramref name="spec"/>.
    /// </summary>
    public static MaterialEstimate Estimate(PrototypeResult result, MaterialSpec spec)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(spec);

        if (!double.IsFinite(spec.DensityKgPerM3) || spec.DensityKgPerM3 < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(spec), spec.DensityKgPerM3, "Material density must be finite and non-negative.");
        }

        if (!double.IsFinite(spec.UnitPrice) || spec.UnitPrice < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(spec), spec.UnitPrice, "Material unit price must be finite and non-negative.");
        }

        if (spec.PricingMode is not (MaterialPricingMode.PerKg or MaterialPricingMode.PerMeter))
        {
            throw new ArgumentOutOfRangeException(
                nameof(spec), spec.PricingMode, "Unknown material pricing mode.");
        }

        string defaultMaterialName = FindPreset(spec.MaterialKey).DisplayName;
        var groups = new Dictionary<(string CrossSection, string MaterialDisplayName, double StockLengthMm), LineAccumulator>();
        double netPartWeightKg = 0;
        double remnantWeightKg = 0;
        double scrapWeightKg = 0;
        double totalScrapLengthM = 0;

        foreach (JobReport job in result.Jobs)
        {
            double densityKgPerM3 = spec.DensityKgPerM3;
            string materialDisplayName = defaultMaterialName;

            if (!string.IsNullOrWhiteSpace(job.MaterialKey))
            {
                MaterialPreset jobPreset = FindPreset(job.MaterialKey);
                if (!string.Equals(jobPreset.Key, "custom", StringComparison.OrdinalIgnoreCase))
                {
                    densityKgPerM3 = jobPreset.DensityKgPerM3;
                    materialDisplayName = jobPreset.DisplayName;
                }
            }

            double areaMm2 = ResolveAreaMm2(job);
            double kgPerMeter = areaMm2 * 1e-6 * densityKgPerM3;

            foreach (StockRow stock in job.Stocks)
            {
                double stockLengthMm = stock.StockLengthMm > 0
                    ? stock.StockLengthMm
                    : result.Settings.StockLengthMm;

                if (!double.IsFinite(stockLengthMm) || stockLengthMm <= 0)
                    continue;

                double barLengthM = stockLengthMm / 1000.0;
                double barWeightKg = barLengthM * kgPerMeter;

                double partsLengthMm = 0;
                foreach (PlacedRow placement in stock.Placements)
                {
                    if (double.IsFinite(placement.LengthMm) && placement.LengthMm > 0)
                        partsLengthMm += placement.LengthMm;
                    if (double.IsFinite(placement.ProfileAdvanceMm) && placement.ProfileAdvanceMm < 0)
                        partsLengthMm += placement.ProfileAdvanceMm;
                }

                partsLengthMm = Math.Clamp(partsLengthMm, 0.0, stockLengthMm);

                double remnantMm = Math.Clamp(stock.ReusableMm, 0.0, Math.Max(0.0, stockLengthMm - partsLengthMm));
                double scrapMm = Math.Max(0.0, stockLengthMm - partsLengthMm - remnantMm);

                netPartWeightKg += (partsLengthMm / 1000.0) * kgPerMeter;
                remnantWeightKg += (remnantMm / 1000.0) * kgPerMeter;
                scrapWeightKg += (scrapMm / 1000.0) * kgPerMeter;
                totalScrapLengthM += scrapMm / 1000.0;

                var key = (job.CrossSection, materialDisplayName, stockLengthMm);
                if (!groups.TryGetValue(key, out LineAccumulator? acc))
                {
                    acc = new LineAccumulator();
                    groups[key] = acc;
                }

                acc.BarCount++;
                acc.TotalLengthM += barLengthM;
                acc.TotalWeightKg += barWeightKg;
            }
        }

        var lines = ImmutableArray.CreateBuilder<PurchasingLine>(groups.Count);
        double totalPurchasedLengthM = 0;
        double totalPurchasedWeightKg = 0;
        double totalCost = 0;

        foreach (KeyValuePair<(string CrossSection, string MaterialDisplayName, double StockLengthMm), LineAccumulator> entry in groups
                     .OrderBy(kv => kv.Key.CrossSection, StringComparer.Ordinal)
                     .ThenBy(kv => kv.Key.MaterialDisplayName, StringComparer.Ordinal)
                     .ThenBy(kv => kv.Key.StockLengthMm))
        {
            LineAccumulator acc = entry.Value;
            double singleBarWeightKg = acc.BarCount > 0 ? acc.TotalWeightKg / acc.BarCount : 0.0;
            double estimatedCost = spec.PricingMode == MaterialPricingMode.PerKg
                ? acc.TotalWeightKg * spec.UnitPrice
                : acc.TotalLengthM * spec.UnitPrice;

            lines.Add(new PurchasingLine(
                CrossSection: entry.Key.CrossSection,
                StockLengthMm: entry.Key.StockLengthMm,
                BarCount: acc.BarCount,
                TotalLengthM: acc.TotalLengthM,
                SingleBarWeightKg: singleBarWeightKg,
                TotalWeightKg: acc.TotalWeightKg,
                EstimatedCost: estimatedCost,
                MaterialDisplayName: entry.Key.MaterialDisplayName));

            totalPurchasedLengthM += acc.TotalLengthM;
            totalPurchasedWeightKg += acc.TotalWeightKg;
            totalCost += estimatedCost;
        }

        double scrapCost = spec.PricingMode == MaterialPricingMode.PerKg
            ? scrapWeightKg * spec.UnitPrice
            : totalScrapLengthM * spec.UnitPrice;

        return new MaterialEstimate(
            Spec: spec,
            PurchasingLines: lines.ToImmutable(),
            TotalPurchasedLengthM: totalPurchasedLengthM,
            TotalPurchasedWeightKg: totalPurchasedWeightKg,
            NetPartWeightKg: netPartWeightKg,
            RemnantWeightKg: remnantWeightKg,
            ScrapWeightKg: scrapWeightKg,
            TotalCost: totalCost,
            ScrapCost: scrapCost);
    }

    private static double ResolveAreaMm2(JobReport job)
    {
        if (job.CrossSectionAreaMm2 is { } area && double.IsFinite(area) && area > 0)
            return area;

        return TryParseCrossSectionAreaMm2(job.CrossSection, out double parsed) ? parsed : 0.0;
    }

    private static double TubeAreaMm2(double widthMm, double heightMm, double wallMm) =>
        widthMm * heightMm
        - Math.Max(0.0, widthMm - 2.0 * wallMm) * Math.Max(0.0, heightMm - 2.0 * wallMm);

    private static double PipeAreaMm2(double outsideDiameterMm, double wallMm)
    {
        double outerRadius = outsideDiameterMm / 2.0;
        double innerRadius = Math.Max(0.0, outerRadius - wallMm);
        return Math.PI * (outerRadius * outerRadius - innerRadius * innerRadius);
    }

    private static double ChannelAreaMm2(double heightMm, double widthMm, double flangeMm, double webMm) =>
        2.0 * widthMm * flangeMm + Math.Max(0.0, heightMm - 2.0 * flangeMm) * webMm;

    private static double AngleAreaMm2(double heightMm, double widthMm, double flangeMm) =>
        (widthMm + Math.Max(0.0, heightMm - flangeMm)) * flangeMm;

    private static bool TryParsePositive(string raw, out double value) =>
        double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
        && double.IsFinite(value)
        && value > 0;

    private sealed class LineAccumulator
    {
        public int BarCount;
        public double TotalLengthM;
        public double TotalWeightKg;
    }

    [GeneratedRegex(
        @"^(?:ibeam|i-beam|hbeam|h-beam|ipe|hea|heb|hem|inp)\s+(?<h>\d+(?:\.\d+)?)\s*[x×]\s*(?<w>\d+(?:\.\d+)?)\s*[x×]\s*(?<f>\d+(?:\.\d+)?)\s*w\s*(?<web>\d+(?:\.\d+)?)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex IBeamPattern();

    [GeneratedRegex(
        @"^(?:channel|unp|c)\s+(?<h>\d+(?:\.\d+)?)\s*[x×]\s*(?<w>\d+(?:\.\d+)?)\s*[x×]\s*(?<f>\d+(?:\.\d+)?)\s*w\s*(?<web>\d+(?:\.\d+)?)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ChannelPattern();

    [GeneratedRegex(
        @"^(?:angle|l)\s+(?<h>\d+(?:\.\d+)?)\s*[x×]\s*(?<w>\d+(?:\.\d+)?)\s*[x×]\s*(?<f>\d+(?:\.\d+)?)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AnglePattern();

    [GeneratedRegex(
        @"^(?:(?:roundpipe|pipe|chs)\s+)?ø?(?<od>\d+(?:\.\d+)?)\s*[x×]\s*(?<wall>\d+(?:\.\d+)?)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PipePattern();

    [GeneratedRegex(
        @"^(?:rectangulartube|sigmaprofile|square|tube|rhs|shs)\s+(?<w>\d+(?:\.\d+)?)\s*[x×]\s*(?<h>\d+(?:\.\d+)?)\s*[x×]\s*(?<wall>\d+(?:\.\d+)?)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TubePattern();
}
