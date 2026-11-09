using System.Collections.Immutable;
using System.Globalization;

namespace TPNA_V2.Domain;

/// <summary>
/// Independent validator for a nesting plan. Deliberately NOT part of the search: it
/// re-derives every requirement from the job and the result alone, so a search bug cannot
/// certify itself. Any violation means the plan must not be reported.
///
/// <para>Checks: every instance placed exactly once or explicitly unplaced; per stock,
/// sorted non-overlapping stations with the inter-part gap; usable-span containment;
/// rigid (orthonormal, det +1) transforms; result job id.</para>
/// </summary>
public static class NestPlanValidator
{
    public static ImmutableArray<string> Validate(Job job, NestResult result)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(result);

        var violations = new List<string>();

        if (result.Job != job.Id)
            violations.Add($"result job id '{result.Job}' does not match job '{job.Id}'");

        var definitions = job.Requests.ToDictionary(r => r.Definition.Id, r => r.Definition);
        var lengths = new Dictionary<PartInstanceId, double>();
        foreach (PartInstance instance in job.Instances)
        {
            double? measured = definitions[instance.DefinitionId].LengthMm;
            if (measured is double length && length > 0)
                lengths[instance.Id] = length;
        }

        var placedIds = new HashSet<PartInstanceId>();
        foreach (StockResult stock in result.Stocks)
        {
            List<Placement> ordered = stock.Placements.OrderBy(p => p.StartXMm).ToList();
            double previousEnd = double.NegativeInfinity;

            for (int i = 0; i < ordered.Count; i++)
            {
                Placement placement = ordered[i];
                if (!placedIds.Add(placement.InstanceId))
                    violations.Add($"stock {stock.Index}: instance '{placement.InstanceId}' is placed more than once");

                ValidateTransform(stock.Index, placement, violations);

                if (!lengths.TryGetValue(placement.InstanceId, out double length))
                {
                    violations.Add($"stock {stock.Index}: instance '{placement.InstanceId}' has no measured length");
                    continue;
                }

                double start = placement.StartXMm;
                if (start < job.Settings.StartGapMm - LengthMath.EpsilonMm)
                {
                    violations.Add(
                        $"stock {stock.Index}: '{placement.InstanceId}' starts at " +
                        $"{start.ToString("F3", CultureInfo.InvariantCulture)} mm, before the start clearance " +
                        $"{job.Settings.StartGapMm.ToString("F3", CultureInfo.InvariantCulture)} mm");
                }

                if (!LengthMath.LessEquals(start + length, job.Settings.RightClampStartMm))
                {
                    violations.Add(
                        $"stock {stock.Index}: '{placement.InstanceId}' ends at " +
                        $"{(start + length).ToString("F3", CultureInfo.InvariantCulture)} mm, beyond the right clamp boundary " +
                        $"{job.Settings.RightClampStartMm.ToString("F3", CultureInfo.InvariantCulture)} mm");
                }

                if (i > 0)
                {
                    double actual = start - previousEnd;
                    double required = placement.CommonCut is not null
                        ? job.Settings.KerfMm
                        : job.Settings.SeparationMm;

                    if (!LengthMath.GreaterEquals(actual, required))
                    {
                        violations.Add(
                            $"stock {stock.Index}: gap violation — separation between '{ordered[i - 1].InstanceId}' and " +
                            $"'{placement.InstanceId}' is {actual.ToString("F3", CultureInfo.InvariantCulture)} mm, " +
                            $"below the required {required.ToString("F3", CultureInfo.InvariantCulture)} mm");
                    }
                }

                if (placement.CommonCut is CommonCutPair pair)
                {
                    if (i == 0)
                    {
                        violations.Add(
                            $"stock {stock.Index}: '{placement.InstanceId}' records a shared cut but is first on the stock");
                    }
                    else if (ordered[i - 1].InstanceId != pair.PartnerId)
                    {
                        violations.Add(
                            $"stock {stock.Index}: '{placement.InstanceId}' names shared-cut partner " +
                            $"'{pair.PartnerId}' but its left neighbour is '{ordered[i - 1].InstanceId}'");
                    }
                    else if (pair.ThisEnd != PartEnd.Left || pair.PartnerEnd != PartEnd.Right)
                    {
                        violations.Add(
                            $"stock {stock.Index}: '{placement.InstanceId}' shared cut must record " +
                            "ThisEnd = Left and PartnerEnd = Right");
                    }
                }

                previousEnd = start + length;
            }
        }

        foreach (PartInstanceId unplaced in result.UnplacedInstanceIds)
        {
            if (!job.Instances.Any(i => i.Id == unplaced))
                violations.Add($"unplaced id '{unplaced}' is not an instance of job '{job.Id}'");
        }

        foreach (PartInstance instance in job.Instances)
        {
            bool placed = placedIds.Contains(instance.Id);
            bool unplaced = result.UnplacedInstanceIds.Contains(instance.Id);
            if (!placed && !unplaced)
                violations.Add($"instance '{instance.Id}' is neither placed nor listed as unplaced");
            if (placed && unplaced)
                violations.Add($"instance '{instance.Id}' is both placed and unplaced");
        }

        return violations.ToImmutableArray();
    }

    private static void ValidateTransform(int stockIndex, Placement placement, List<string> violations)
    {
        RigidTransform3D t = placement.Transform;
        double[] r = { t.M11, t.M12, t.M13, t.M21, t.M22, t.M23, t.M31, t.M32, t.M33 };

        const double tolerance = 1e-9;
        for (int i = 0; i < 3; i++)
        {
            for (int j = i; j < 3; j++)
            {
                double dot = r[i * 3] * r[j * 3] + r[i * 3 + 1] * r[j * 3 + 1] + r[i * 3 + 2] * r[j * 3 + 2];
                double expected = i == j ? 1 : 0;
                if (Math.Abs(dot - expected) > tolerance)
                {
                    violations.Add(
                        $"stock {stockIndex}: '{placement.InstanceId}' transform is not orthonormal " +
                        $"(row {i}·row {j} = {dot.ToString("F12", CultureInfo.InvariantCulture)})");
                }
            }
        }

        double det = r[0] * (r[4] * r[8] - r[5] * r[7])
                     - r[1] * (r[3] * r[8] - r[5] * r[6])
                     + r[2] * (r[3] * r[7] - r[4] * r[6]);
        if (det <= 0)
            violations.Add($"stock {stockIndex}: '{placement.InstanceId}' transform is not a proper rotation (det = {det.ToString("F12", CultureInfo.InvariantCulture)})");

        // The nominal transform is identity + an axial station (<see cref="PlacementTransform"/>).
        // Orthonormality alone would accept an identity transform on a part placed at 3000 mm, so
        // the translation must be tied to the station the plan reports.
        const double stationTolerance = 1e-6;
        bool matchesStation = Math.Abs(t.TxMm - placement.StartXMm) <= stationTolerance;
        bool onAxis = Math.Abs(t.TyMm) <= stationTolerance && Math.Abs(t.TzMm) <= stationTolerance;
        if (!matchesStation || !onAxis)
        {
            violations.Add(
                $"stock {stockIndex}: '{placement.InstanceId}' transform translation " +
                $"(Tx={t.TxMm.ToString("F3", CultureInfo.InvariantCulture)}, " +
                $"Ty={t.TyMm.ToString("F3", CultureInfo.InvariantCulture)}, " +
                $"Tz={t.TzMm.ToString("F3", CultureInfo.InvariantCulture)}) does not match the placement station " +
                $"{placement.StartXMm.ToString("F3", CultureInfo.InvariantCulture)} mm " +
                "(expected Tx = station, Ty = Tz = 0)");
        }
    }
}
