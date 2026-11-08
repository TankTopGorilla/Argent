namespace TPNA_V2.Geometry.Export;

/// <summary>
/// Absolute-station checks for one stock, applied AFTER measurement: every placement must
/// lie inside the stock and no two placements may overlap. Pure arithmetic — no CAD, no
/// files — so the 1e-6 plan epsilon is exact and the check can be reasoned about alone.
///
/// <para><b>Why a separate epsilon from the length gate.</b> The measured-vs-planned length
/// gate tolerates 0.5 mm (warning) / 1.0 mm (failure) because measurement and modelling
/// differ; the plan itself is exact to 1e-6. A part that grew 0.6 mm inside that warning
/// band must still not be exported overlapping its neighbour — that is this check.</para>
/// </summary>
public static class ExportStationCheck
{
    /// <summary>Absolute tolerance of the plan arithmetic (mm) — the same value the request validator uses.</summary>
    public const double EpsilonMm = 1e-6;

    /// <summary>Absolute-station checks against a stock, after measurement.</summary>
    public static string[] Validate(
        IReadOnlyList<(string InstanceId, double StartMm, double MeasuredLengthMm)> items,
        double stockLengthMm)
    {
        ArgumentNullException.ThrowIfNull(items);

        var errors = new List<string>();
        var spans = new List<(string Id, double Start, double End)>();
        foreach (var item in items)
        {
            double end = item.StartMm + item.MeasuredLengthMm;
            if (item.StartMm < -EpsilonMm)
                errors.Add($"{item.InstanceId}: start {item.StartMm:F3} mm is before the stock origin");
            if (end > stockLengthMm + EpsilonMm)
                errors.Add($"{item.InstanceId}: ends at {end:F3} mm beyond the {stockLengthMm:F3} mm stock");
            spans.Add((item.InstanceId, item.StartMm, end));
        }

        var ordered = spans.OrderBy(s => s.Start).ToArray();
        for (int i = 1; i < ordered.Length; i++)
            if (ordered[i].Start < ordered[i - 1].End - EpsilonMm)
                errors.Add($"{ordered[i].Id} overlaps {ordered[i - 1].Id} " +
                           $"({ordered[i].Start:F3} < {ordered[i - 1].End:F3})");
        return errors.ToArray();
    }
}
