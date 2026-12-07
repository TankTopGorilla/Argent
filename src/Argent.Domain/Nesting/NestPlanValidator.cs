using System.Collections.Immutable;
using System.Globalization;

namespace Argent.Domain;

/// <summary>
/// Independent validator for a nesting plan. Deliberately NOT part of the search: it
/// re-derives every requirement from the job and the result alone, so a search bug cannot
/// certify itself. Any violation means the plan must not be reported.
///
/// <para>Checks: every instance placed exactly once or explicitly unplaced; per stock,
/// sorted non-overlapping stations with the inter-part gap; usable-span containment;
/// rigid (orthonormal, det +1) transforms; result job id.</para>
///
/// <para><b>True end geometry.</b> Every boundary is checked against the parts' own end
/// profiles — material offsets relative to each datum, never a bounding box. Stock starts use
/// <c>start + left.Min</c>, stock ends use <c>start + span + right.Max</c>, and a boundary
/// between parts requires <c>max_θ [right(θ) − left(θ)]</c> on top of the clearance policy.
/// Constant profiles make all three terms 0, so square-ended jobs are validated exactly as
/// before.</para>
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
        IReadOnlyList<PartAxialOrientation> allowedOrientations = EndProfileMath.AllowedOrientations(job.CrossSection);
        bool sectionAllowsFlip = allowedOrientations.Any(o => o.IsReversed);
        var placeable = new Dictionary<PartInstanceId, ImportedPartDefinition>();
        foreach (PartInstance instance in job.Instances)
        {
            ImportedPartDefinition definition = definitions[instance.DefinitionId];
            if (definition.LengthMm is double measured && measured > 0)
                placeable[instance.Id] = definition;
        }

        var placedIds = new HashSet<PartInstanceId>();
        foreach (StockResult stock in result.Stocks)
        {
            // A bar's clamp sits at its own far end: a 12 m bar does not end where the 6 m
            // reference length does. Hand-built stocks that do not record their length fall back
            // to the job's single reference length, which is what every pre-inventory plan meant.
            double stockLengthMm = stock.StockLengthMm > 0
                ? stock.StockLengthMm
                : job.Settings.StockLengthMm;
            double rightClampStartMm = stock.StockLengthMm > 0
                ? job.Settings.RightClampStartFor(stock.StockLengthMm)
                : job.Settings.RightClampStartMm;

            List<Placement> ordered = stock.Placements.OrderBy(p => p.StartXMm).ToList();
            double previousEnd = double.NegativeInfinity;
            EndCut? previousRightCut = null;
            EndProfile previousRightProfile = EndProfile.Constant;

            for (int i = 0; i < ordered.Count; i++)
            {
                Placement placement = ordered[i];
                if (!placedIds.Add(placement.InstanceId))
                    violations.Add($"stock {stock.Index}: instance '{placement.InstanceId}' is placed more than once");

                bool hasMeasured = placeable.TryGetValue(placement.InstanceId, out ImportedPartDefinition? definition);
                ValidateTransform(stock.Index, placement, hasMeasured ? definition!.LengthMm : null, violations);

                if (!hasMeasured || definition is null)
                {
                    violations.Add($"stock {stock.Index}: instance '{placement.InstanceId}' has no measured length");
                    continue;
                }

                double length = definition.LengthMm!.Value;
                double start = placement.StartXMm;
                (EndCut effectiveLeftCut, EndCut effectiveRightCut, EndProfile effectiveLeftProfile, EndProfile effectiveRightProfile) =
                    EndProfileMath.TransformEnds(
                        definition.LeftEnd,
                        definition.RightEnd,
                        definition.LeftProfile,
                        definition.RightProfile,
                        placement.IsReversed,
                        placement.RollDegrees);

                double leftMaterial = start + EndProfileMath.LeftStockClearance(effectiveLeftProfile);
                if (leftMaterial < job.Settings.EffectiveStartMm - LengthMath.EpsilonMm)
                {
                    string clearanceBreakdown = job.Settings.HeadTrimMm > 0
                        ? $" (start gap {job.Settings.StartGapMm.ToString("F3", CultureInfo.InvariantCulture)} mm + " +
                          $"head trim {job.Settings.HeadTrimMm.ToString("F3", CultureInfo.InvariantCulture)} mm + " +
                          $"kerf {job.Settings.KerfMm.ToString("F3", CultureInfo.InvariantCulture)} mm)"
                        : string.Empty;
                    violations.Add(
                        $"stock {stock.Index}: '{placement.InstanceId}' starts at " +
                        $"{start.ToString("F3", CultureInfo.InvariantCulture)} mm" +
                        DescribeProfileOffset(effectiveLeftProfile.Min, "left end-profile") +
                        $", before the start clearance " +
                        $"{job.Settings.EffectiveStartMm.ToString("F3", CultureInfo.InvariantCulture)} mm{clearanceBreakdown}");
                }

                double rightMaterial = start + length + EndProfileMath.RightStockOvershoot(effectiveRightProfile);
                if (placement.IsTailPiece)
                {
                    if (!job.Settings.AllowClampTailRecovery)
                    {
                        violations.Add(
                            $"stock {stock.Index}: '{placement.InstanceId}' is marked as a clamp tail piece " +
                            "but clamp tail recovery is disabled in job settings");
                    }

                    if (job.Settings.RightClampDeadzoneMm <= 0)
                    {
                        violations.Add(
                            $"stock {stock.Index}: '{placement.InstanceId}' is marked as a clamp tail piece " +
                            "but the right clamp deadzone is 0 mm");
                    }

                    if (i != ordered.Count - 1)
                    {
                        violations.Add(
                            $"stock {stock.Index}: tail piece '{placement.InstanceId}' must be the last placement on the stock");
                    }

                    if (Math.Abs((start + length) - stockLengthMm) > LengthMath.EpsilonMm)
                    {
                        violations.Add(
                            $"stock {stock.Index}: tail piece '{placement.InstanceId}' ends at " +
                            $"{(start + length).ToString("F3", CultureInfo.InvariantCulture)} mm, " +
                            $"not flush with the stock end {stockLengthMm.ToString("F3", CultureInfo.InvariantCulture)} mm");
                    }

                    if (effectiveRightCut is not SquareEndCut || !effectiveRightProfile.IsConstant)
                    {
                        violations.Add(
                            $"stock {stock.Index}: tail piece '{placement.InstanceId}' rear end must be a 90° square cut");
                    }

                    if (placement.IsReversed && !sectionAllowsFlip)
                    {
                        violations.Add(
                            $"stock {stock.Index}: tail piece '{placement.InstanceId}' is flipped 180° " +
                            $"which is not legal for section shape '{job.CrossSection.Shape}'");
                    }

                    double? effectiveRightCleanSpan = placement.IsReversed
                        ? definition.LeftEndCleanSpanMm
                        : definition.RightEndCleanSpanMm;
                    if (effectiveRightCleanSpan is null
                        || !LengthMath.GreaterEquals(effectiveRightCleanSpan.Value, job.Settings.RightClampDeadzoneMm))
                    {
                        string measuredText = effectiveRightCleanSpan is double clean
                            ? $"{clean.ToString("F3", CultureInfo.InvariantCulture)} mm"
                            : "unmeasured";
                        violations.Add(
                            $"stock {stock.Index}: tail piece '{placement.InstanceId}' clean rear span ({measuredText}) " +
                            $"is below the required clamp deadzone {job.Settings.RightClampDeadzoneMm.ToString("F3", CultureInfo.InvariantCulture)} mm");
                    }

                    double frontCutRightmost = start
                        + (effectiveLeftProfile.IsConstant ? 0.0 : Math.Max(0.0, effectiveLeftProfile.Max));
                    if (!LengthMath.LessEquals(frontCutRightmost, rightClampStartMm))
                    {
                        violations.Add(
                            $"stock {stock.Index}: tail piece '{placement.InstanceId}' front cut reaches " +
                            $"{frontCutRightmost.ToString("F3", CultureInfo.InvariantCulture)} mm, " +
                            $"inside the right clamp deadzone starting at {rightClampStartMm.ToString("F3", CultureInfo.InvariantCulture)} mm");
                    }
                }
                else if (!LengthMath.LessEquals(rightMaterial, rightClampStartMm))
                {
                    violations.Add(
                        $"stock {stock.Index}: '{placement.InstanceId}' ends at " +
                        $"{rightMaterial.ToString("F3", CultureInfo.InvariantCulture)} mm" +
                        DescribeProfileOffset(effectiveRightProfile.Max, "right end-profile") +
                        $", beyond the right clamp boundary " +
                        $"{rightClampStartMm.ToString("F3", CultureInfo.InvariantCulture)} mm");
                }

                string? boundaryProfileProblem = null;
                if (i > 0)
                {
                    double actual = start - previousEnd;

                    // Profiles with different θ bases cannot be compared; a malformed job must
                    // surface as a violation (the plan is uncertifiable), never as an exception
                    // escaping the validator.
                    double profileAdvance = 0;
                    try
                    {
                        profileAdvance = EndProfileMath.RequiredProfileAdvance(
                            previousRightProfile,
                            effectiveLeftProfile);
                    }
                    catch (ArgumentException ex)
                    {
                        boundaryProfileProblem = ex.Message;
                    }

                    if (boundaryProfileProblem is not null)
                    {
                        violations.Add(
                            $"stock {stock.Index}: '{placement.InstanceId}' cannot be certified against " +
                            $"'{ordered[i - 1].InstanceId}' — {boundaryProfileProblem}");
                    }
                    else
                    {
                        double required;
                        if (placement.CommonCut is not null)
                        {
                            if (previousRightCut is SquareEndCut && effectiveLeftCut is SquareEndCut)
                            {
                                required = profileAdvance + job.Settings.KerfMm;
                            }
                            else if (previousRightCut is not null)
                            {
                                MiterMatingResult mating = EndProfileMath.TryCheckSharedCutMating(
                                    previousRightCut, previousRightProfile,
                                    effectiveLeftCut, effectiveLeftProfile,
                                    job.Settings.KerfMm);
                                required = mating.CanMate
                                    ? mating.ProfileAdvanceMm + mating.AxialKerfMm
                                    : profileAdvance + job.Settings.KerfMm;
                            }
                            else
                            {
                                required = profileAdvance + job.Settings.KerfMm;
                            }
                        }
                        else
                        {
                            required = profileAdvance + job.Settings.SeparationMm;
                        }

                        if (!LengthMath.GreaterEquals(actual, required))
                        {
                            violations.Add(
                                $"stock {stock.Index}: gap violation — separation between '{ordered[i - 1].InstanceId}' and " +
                                $"'{placement.InstanceId}' is {actual.ToString("F3", CultureInfo.InvariantCulture)} mm, " +
                                $"below the required {required.ToString("F3", CultureInfo.InvariantCulture)} mm" +
                                DescribeProfileAdvance(profileAdvance));
                        }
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
                    else if (previousRightCut is not null && boundaryProfileProblem is null)
                    {
                        bool compatible =
                            (previousRightCut is SquareEndCut && effectiveLeftCut is SquareEndCut)
                            || EndProfileMath.TryCheckSharedCutMating(
                                previousRightCut, previousRightProfile,
                                effectiveLeftCut, effectiveLeftProfile,
                                job.Settings.KerfMm).CanMate;

                        if (!compatible)
                        {
                            violations.Add(
                                $"stock {stock.Index}: '{placement.InstanceId}' records a shared cut with " +
                                $"'{pair.PartnerId}' but the facing ends are not compatible for a shared cut");
                        }
                    }
                }

                previousRightCut = effectiveRightCut;
                previousRightProfile = effectiveRightProfile;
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

    /// <summary>
    /// Names a non-zero end-profile offset in a violation message, so a profile-driven failure
    /// cannot be mistaken for a station arithmetic error. Empty for a square end.
    /// </summary>
    private static string DescribeProfileOffset(double offsetMm, string label) =>
        offsetMm == 0
            ? string.Empty
            : $" (station plus {offsetMm.ToString("F3", CultureInfo.InvariantCulture)} mm of {label})";

    /// <summary>
    /// Names the profile term of a boundary requirement when it is non-zero (the datum span and
    /// the clearance policy are already reported separately).
    /// </summary>
    private static string DescribeProfileAdvance(double advanceMm) =>
        advanceMm == 0
            ? string.Empty
            : advanceMm > 0
                ? $" plus {advanceMm.ToString("F3", CultureInfo.InvariantCulture)} mm of end-profile advance"
                : $" less {(-advanceMm).ToString("F3", CultureInfo.InvariantCulture)} mm of end-profile advance";

    private static void ValidateTransform(
        int stockIndex,
        Placement placement,
        double? lengthMm,
        List<string> violations)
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

        // The nominal transform is identity + an axial station, or 180° Z-rotation + (station + length)
        // when IsReversed is true (<see cref="PlacementTransform"/>).
        const double stationTolerance = 1e-6;
        double expectedTx = placement.IsReversed && lengthMm is double len
            ? placement.StartXMm + len
            : placement.StartXMm;
        bool matchesStation = Math.Abs(t.TxMm - expectedTx) <= stationTolerance;
        bool onAxis = Math.Abs(t.TyMm) <= stationTolerance && Math.Abs(t.TzMm) <= stationTolerance;
        if (!matchesStation || !onAxis)
        {
            string expectedDesc = placement.IsReversed
                ? "expected Tx = station + length, Ty = Tz = 0"
                : "expected Tx = station, Ty = Tz = 0";
            violations.Add(
                $"stock {stockIndex}: '{placement.InstanceId}' transform translation " +
                $"(Tx={t.TxMm.ToString("F3", CultureInfo.InvariantCulture)}, " +
                $"Ty={t.TyMm.ToString("F3", CultureInfo.InvariantCulture)}, " +
                $"Tz={t.TzMm.ToString("F3", CultureInfo.InvariantCulture)}) does not match the placement station " +
                $"{expectedTx.ToString("F3", CultureInfo.InvariantCulture)} mm ({expectedDesc})");
        }
    }
}
