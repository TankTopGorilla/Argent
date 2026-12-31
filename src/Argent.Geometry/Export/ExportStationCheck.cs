namespace Argent.Geometry.Export;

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
    /// <summary>Absolute tolerance of the plan arithmetic (mm), aligned with <c>PlanDocument.ContainmentEpsilonMm</c> to absorb 9-decimal plan.json quantization drift on flush tail pieces.</summary>
    public const double EpsilonMm = 5e-6;

    /// <summary>Absolute-station checks against a stock, after measurement.</summary>
    public static string[] Validate(
        IReadOnlyList<(string InstanceId, double StartMm, double MeasuredLengthMm)> items,
        double stockLengthMm)
    {
        ArgumentNullException.ThrowIfNull(items);

        var withOverlap = new (string InstanceId, double StartMm, double MeasuredLengthMm, double AllowedOverlapBeforeMm)[items.Count];
        for (int i = 0; i < items.Count; i++)
            withOverlap[i] = (items[i].InstanceId, items[i].StartMm, items[i].MeasuredLengthMm, 0);

        return Validate(withOverlap, stockLengthMm);
    }

    /// <summary>
    /// Absolute-station checks against a stock, after measurement, permitting a verified miter
    /// common-cut overlap (<c>AllowedOverlapBeforeMm &gt; 0</c>) on the boundary before an item.
    /// </summary>
    public static string[] Validate(
        IReadOnlyList<(string InstanceId, double StartMm, double MeasuredLengthMm, double AllowedOverlapBeforeMm)> items,
        double stockLengthMm)
    {
        ArgumentNullException.ThrowIfNull(items);

        var errors = new List<string>();
        var spans = new List<(string Id, double Start, double End, double AllowedOverlap)>();
        foreach (var item in items)
        {
            double end = item.StartMm + item.MeasuredLengthMm;
            if (item.StartMm < -EpsilonMm)
                errors.Add(FormattableString.Invariant($"{item.InstanceId}: start {item.StartMm:F3} mm is before the stock origin"));
            if (end > stockLengthMm + EpsilonMm)
                errors.Add(FormattableString.Invariant($"{item.InstanceId}: ends at {end:F3} mm beyond the {stockLengthMm:F3} mm stock"));
            if (!double.IsFinite(item.AllowedOverlapBeforeMm) || item.AllowedOverlapBeforeMm < 0)
            {
                errors.Add(FormattableString.Invariant($"{item.InstanceId}: allowed overlap {item.AllowedOverlapBeforeMm:F3} mm must be finite and non-negative"));
                spans.Add((item.InstanceId, item.StartMm, end, 0));
            }
            else
            {
                spans.Add((item.InstanceId, item.StartMm, end, item.AllowedOverlapBeforeMm));
            }
        }

        var ordered = spans.OrderBy(s => s.Start).ToArray();
        for (int i = 1; i < ordered.Length; i++)
        {
            double prevLength = ordered[i - 1].End - ordered[i - 1].Start;
            double currLength = ordered[i].End - ordered[i].Start;
            double minLength = Math.Min(prevLength, currLength);
            if (ordered[i].AllowedOverlap >= minLength)
            {
                errors.Add(FormattableString.Invariant(
                    $"{ordered[i].Id}: allowed overlap {ordered[i].AllowedOverlap:F3} mm must be less than both part lengths ({ordered[i - 1].Id}={prevLength:F3} mm, {ordered[i].Id}={currLength:F3} mm)"));
            }

            double minStart = ordered[i - 1].End - ordered[i].AllowedOverlap;
            if (ordered[i].Start < minStart - EpsilonMm)
            {
                errors.Add(FormattableString.Invariant(
                    $"{ordered[i].Id} overlaps {ordered[i - 1].Id} ({ordered[i].Start:F3} < {minStart:F3})"));
            }
        }

        return errors.ToArray();
    }
}
