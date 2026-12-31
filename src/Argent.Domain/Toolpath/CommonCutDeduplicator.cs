using System.Collections.Immutable;

namespace Argent.Domain.Toolpath;

/// <summary>One contour retained after common-cut deduplication and tail-piece filtering.</summary>
public sealed record DeduplicatedContour(
    string PartInstanceId,
    int PartOrderIndex,
    ExtractedContour Contour,
    bool IsSharedCommonCut,
    string? CommonCutPartnerId);

/// <summary>One placed part (in ascending bar order) with its retained contours.</summary>
public sealed record DeduplicatedPart(
    ExtractedPartContours SourcePart,
    ImmutableArray<DeduplicatedContour> Contours);

/// <summary>Output of <see cref="CommonCutDeduplicator.Deduplicate"/>.</summary>
public sealed record DeduplicationResult(
    DeduplicatedContour? HeadTrimContour,
    ImmutableArray<DeduplicatedPart> Parts,
    int CommonCutSavedCount,
    ImmutableArray<string> Warnings,
    ImmutableArray<DeduplicatedContour> HeadTrimContours = default)
{
    public ImmutableArray<DeduplicatedContour> EffectiveHeadTrimContours =>
        !HeadTrimContours.IsDefaultOrEmpty
            ? HeadTrimContours
            : (HeadTrimContour is not null
                ? ImmutableArray.Create(HeadTrimContour)
                : ImmutableArray<DeduplicatedContour>.Empty);
}

/// <summary>
/// Stage 1 of the pure-domain laser toolpath pipeline:
/// orders parts head-to-tail along the stock bar, synthesizes optional head-trim cutoff,
/// deduplicates adjacent shared common cuts, and suppresses rear raw-end cutoffs on tail pieces.
/// </summary>
public static class CommonCutDeduplicator
{
    public const string HeadTrimPartInstanceId = "__HEAD_TRIM__";
    public const string HeadTrimContourId = "head-trim-cutoff";

    private const double TailEndToleranceMm = 1.5;
    private const double CommonCutNegativePenetrationToleranceMm = 0.05;
    private const double CommonCutYzToleranceMm = 2.5;
    private const double CommonCutOpposingNormalCosLimit = -0.95;
    private const double CommonCutBevelDiffLimitDeg = 3.0;

    public static DeduplicationResult Deduplicate(StockContourInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var warnings = ImmutableArray.CreateBuilder<string>();

        // Sort parts head-to-tail along +X (stable tie-break on original index).
        var orderedParts = input.Parts.IsDefaultOrEmpty
            ? Array.Empty<ExtractedPartContours>()
            : input.Parts
                .Select((part, idx) => (part, idx))
                .OrderBy(x => x.part.StartMm)
                .ThenBy(x => x.idx)
                .Select(x => x.part)
                .ToArray();

        // Optional head-trim cutoff(s) at X = StartGapMm + HeadTrimMm.
        // Multi-plate open sections (I-beam) emit 3 separate passes (top flange, central web,
        // bottom flange) with safe Z retracts between passes; all other profiles emit 1 pass.
        DeduplicatedContour? headTrim = null;
        ImmutableArray<DeduplicatedContour> headTrimContours = ImmutableArray<DeduplicatedContour>.Empty;
        if (input.HeadTrimMm > 0.0)
        {
            double trimX = input.StartGapMm + input.HeadTrimMm;
            ImmutableArray<ExtractedContour> trimContours = SynthesizeHeadTrimContours(
                trimX,
                orderedParts.Length > 0 ? orderedParts[0] : null);
            var htBuilder = ImmutableArray.CreateBuilder<DeduplicatedContour>(trimContours.Length);
            foreach (var tc in trimContours)
            {
                htBuilder.Add(new DeduplicatedContour(
                    PartInstanceId: HeadTrimPartInstanceId,
                    PartOrderIndex: -1,
                    Contour: tc,
                    IsSharedCommonCut: false,
                    CommonCutPartnerId: null));
            }

            headTrimContours = htBuilder.MoveToImmutable();
            headTrim = headTrimContours.Length > 0 ? headTrimContours[0] : null;
        }

        // Mutable working lists per ordered part so we can mark prev's EndCutRight as shared
        // when dropping curr's duplicate EndCutLeft.
        var partWorkingContours = new List<WorkingContour>[orderedParts.Length];
        for (int i = 0; i < orderedParts.Length; i++)
        {
            var part = orderedParts[i];
            var list = new List<WorkingContour>();
            if (!part.Contours.IsDefaultOrEmpty)
            {
                foreach (var contour in part.Contours)
                {
                    // Tail piece: skip EndCutRight near raw stock end so the rear stays raw in the chuck.
                    if (part.IsTailPiece
                        && contour.Kind == ContourKind.EndCutRight
                        && contour.MaxXMm >= input.StockLengthMm - TailEndToleranceMm)
                    {
                        continue;
                    }

                    list.Add(new WorkingContour(contour));
                }
            }

            partWorkingContours[i] = list;
        }

        int commonCutSavedCount = 0;

        for (int i = 1; i < orderedParts.Length; i++)
        {
            ExtractedPartContours prev = orderedParts[i - 1];
            ExtractedPartContours curr = orderedParts[i];

            // ONLY an explicit nesting-declared partner may share one cut. An axial overlap without a
            // partner (AllowedOverlapBeforeMm > 0, CommonCutPartnerId == null) is an INTERLOCKED / tucked
            // non-common-cut boundary (e.g. saddle-cope ears entering the neighbour's troughs): BOTH end
            // cuts are real, physically separate cuts and dropping either would scrap a part.
            bool explicitPartnerMatch =
                !string.IsNullOrEmpty(curr.CommonCutPartnerId)
                && string.Equals(curr.CommonCutPartnerId, prev.InstanceId, StringComparison.Ordinal);

            if (!explicitPartnerMatch)
                continue;

            var prevList = partWorkingContours[i - 1];
            var currList = partWorkingContours[i];

            var prevEndRight = prevList.Where(c => c.Contour.Kind == ContourKind.EndCutRight).ToList();
            if (prevEndRight.Count == 0)
                continue;

            // Axial kerf tolerance between coincident facing cut contours: both MinX and MaxX
            // shift by kerf (NOT by miter overlap, which shifts both parts together along X).
            double kerfTolMm = Math.Max(2.5, input.KerfMm + 1.5);
            var matchedPrevIndices = new HashSet<int>();

            for (int cIdx = currList.Count - 1; cIdx >= 0; cIdx--)
            {
                WorkingContour candidateLeft = currList[cIdx];
                if (candidateLeft.Contour.Kind != ContourKind.EndCutLeft)
                    continue;

                int bestRightIdx = -1;
                double bestScore = double.PositiveInfinity;
                bool sawAxialMatchWithBadNormal = false;

                for (int rIdx = 0; rIdx < prevEndRight.Count; rIdx++)
                {
                    if (matchedPrevIndices.Contains(rIdx))
                        continue;

                    WorkingContour rightCut = prevEndRight[rIdx];
                    if (!AreEndCutsCoincidentInBounds(rightCut.Contour, candidateLeft.Contour, kerfTolMm, out double score))
                        continue;

                    if (!AreCutNormalsCompatibleForCommonCut(rightCut.Contour, candidateLeft.Contour))
                    {
                        sawAxialMatchWithBadNormal = true;
                        continue;
                    }

                    if (score < bestScore)
                    {
                        bestScore = score;
                        bestRightIdx = rIdx;
                    }
                }

                if (bestRightIdx >= 0)
                {
                    WorkingContour chosenRight = prevEndRight[bestRightIdx];
                    chosenRight.IsSharedCommonCut = true;
                    chosenRight.CommonCutPartnerId = curr.InstanceId;
                    matchedPrevIndices.Add(bestRightIdx);
                    currList.RemoveAt(cIdx);
                    commonCutSavedCount++;
                }
                else if (sawAxialMatchWithBadNormal)
                {
                    warnings.Add(
                        $"Common-cut between '{prev.InstanceId}' and '{curr.InstanceId}' skipped for '{candidateLeft.Contour.ContourId}': facing cut-face normals/bevels are incompatible; keeping both cuts.");
                }
            }
        }

        var partsBuilder = ImmutableArray.CreateBuilder<DeduplicatedPart>(orderedParts.Length);
        for (int i = 0; i < orderedParts.Length; i++)
        {
            var part = orderedParts[i];
            var contoursBuilder = ImmutableArray.CreateBuilder<DeduplicatedContour>(partWorkingContours[i].Count);
            foreach (var wc in partWorkingContours[i])
            {
                contoursBuilder.Add(new DeduplicatedContour(
                    PartInstanceId: part.InstanceId,
                    PartOrderIndex: i,
                    Contour: wc.Contour,
                    IsSharedCommonCut: wc.IsSharedCommonCut,
                    CommonCutPartnerId: wc.CommonCutPartnerId));
            }

            partsBuilder.Add(new DeduplicatedPart(part, contoursBuilder.MoveToImmutable()));
        }

        return new DeduplicationResult(
            HeadTrimContour: headTrim,
            Parts: partsBuilder.MoveToImmutable(),
            CommonCutSavedCount: commonCutSavedCount,
            Warnings: warnings.ToImmutable(),
            HeadTrimContours: headTrimContours);
    }

    private static bool AreEndCutsCoincidentInBounds(
        ExtractedContour prevRight,
        ExtractedContour currLeft,
        double axialTolMm,
        out double matchScore)
    {
        matchScore = double.PositiveInfinity;

        if (prevRight.IsClosed != currLeft.IsClosed)
            return false;

        // Signed directional axial gap: valid shared cuts have currLeft >= prevRight - 0.05 mm
        // (delta ≈ +axialKerf >= 0). Solid penetration > 0.05 mm must NEVER be merged so that
        // currLeft stays intact and BeforeExportValidator fails closed on neighbour gouge.
        double minXDelta = currLeft.MinXMm - prevRight.MinXMm;
        double maxXDelta = currLeft.MaxXMm - prevRight.MaxXMm;
        if (!(minXDelta >= -CommonCutNegativePenetrationToleranceMm && minXDelta <= axialTolMm
              && maxXDelta >= -CommonCutNegativePenetrationToleranceMm && maxXDelta <= axialTolMm))
            return false;

        double yzDiff = 0.0;
        if (!prevRight.Points.IsDefaultOrEmpty && !currLeft.Points.IsDefaultOrEmpty)
        {
            var (rMinY, rMaxY, rMinZ, rMaxZ) = ComputeYzBounds(prevRight.Points);
            var (lMinY, lMaxY, lMinZ, lMaxZ) = ComputeYzBounds(currLeft.Points);

            double dyMin = Math.Abs(lMinY - rMinY);
            double dyMax = Math.Abs(lMaxY - rMaxY);
            double dzMin = Math.Abs(lMinZ - rMinZ);
            double dzMax = Math.Abs(lMaxZ - rMaxZ);
            yzDiff = Math.Max(Math.Max(dyMin, dyMax), Math.Max(dzMin, dzMax));

            if (yzDiff > CommonCutYzToleranceMm)
                return false;
        }

        matchScore = Math.Abs(minXDelta) + Math.Abs(maxXDelta) + yzDiff;
        return true;
    }

    /// <summary>
    /// TubesT <c>CheckCommonPathNormal</c>-equivalent guard: verifies that facing end-cut
    /// contours lie on parallel opposing planes (outward cut-face normals anti-parallel,
    /// <c>dot &lt;= -0.95</c>) and matching signed bevel angles at corresponding wall normals.
    /// Rejects crossing/opposing X-shaped miters so incompatible bevels are never merged.
    /// </summary>
    private static bool AreCutNormalsCompatibleForCommonCut(
        ExtractedContour prevRight,
        ExtractedContour currLeft)
    {
        if (prevRight.Points.IsDefaultOrEmpty || currLeft.Points.IsDefaultOrEmpty)
            return true;

        int compared = 0;
        int compatible = 0;

        foreach (var lp in currLeft.Points)
        {
            Vec3D lCut = lp.CutFaceNormal.Normalized();
            Vec3D lSurf = lp.SurfaceNormal.Normalized();
            if (lCut.Length < 0.5 || lSurf.Length < 0.5)
                continue;

            // Find the point on prevRight with the closest (Y, Z) and matching outward surface normal.
            ContourSamplePoint? bestRp = null;
            double bestDistSq = double.PositiveInfinity;
            foreach (var rp in prevRight.Points)
            {
                Vec3D rSurf = rp.SurfaceNormal.Normalized();
                if (rSurf.Length < 0.5 || Vec3D.Dot(lSurf, rSurf) < 0.90)
                    continue;

                double dy = rp.PositionMm.Y - lp.PositionMm.Y;
                double dz = rp.PositionMm.Z - lp.PositionMm.Z;
                double d2 = (dy * dy) + (dz * dz);
                if (d2 < bestDistSq)
                {
                    bestDistSq = d2;
                    bestRp = rp;
                }
            }

            if (bestRp is null)
                continue;

            Vec3D rCut = bestRp.CutFaceNormal.Normalized();
            if (rCut.Length < 0.5)
                continue;

            compared++;
            double normalDot = Vec3D.Dot(rCut, lCut);
            if (normalDot <= CommonCutOpposingNormalCosLimit)
            {
                // Canonical bevel angles must also match when both are explicitly populated.
                double rBevel = CanonicalBevelDeg(bestRp);
                double lBevel = CanonicalBevelDeg(lp);
                if (Math.Abs(rBevel - lBevel) <= CommonCutBevelDiffLimitDeg)
                    compatible++;
            }
        }

        if (compared == 0)
            return true;

        return ((double)compatible / compared) >= 0.85;
    }

    private static double CanonicalBevelDeg(ContourSamplePoint pt)
    {
        if (Math.Abs(pt.BevelAngleDeg) > 1e-6)
            return pt.BevelAngleDeg;

        return TubeKinematicsSolver.ComputeMachineBevelDeg(pt.CutFaceNormal, pt.SurfaceNormal);
    }

    private static (double MinY, double MaxY, double MinZ, double MaxZ) ComputeYzBounds(
        ImmutableArray<ContourSamplePoint> points)
    {
        double minY = double.PositiveInfinity, maxY = double.NegativeInfinity;
        double minZ = double.PositiveInfinity, maxZ = double.NegativeInfinity;
        foreach (var pt in points)
        {
            if (!pt.PositionMm.IsFinite)
                continue;
            if (pt.PositionMm.Y < minY) minY = pt.PositionMm.Y;
            if (pt.PositionMm.Y > maxY) maxY = pt.PositionMm.Y;
            if (pt.PositionMm.Z < minZ) minZ = pt.PositionMm.Z;
            if (pt.PositionMm.Z > maxZ) maxZ = pt.PositionMm.Z;
        }

        return (minY, maxY, minZ, maxZ);
    }

    private static ImmutableArray<ExtractedContour> SynthesizeHeadTrimContours(
        double trimX,
        ExtractedPartContours? referencePart)
    {
        string family = referencePart?.ProfileFamily ?? "RectangularTube";
        double width = referencePart is { SectionWidthMm: > 0.0 } ? referencePart.SectionWidthMm : 40.0;
        double height = referencePart is { SectionHeightMm: > 0.0 } ? referencePart.SectionHeightMm : 40.0;
        double wall = referencePart is { WallThicknessMm: > 0.0 } ? referencePart.WallThicknessMm : 2.0;

        // If the first part has outer contours whose Y/Z spans clearly show a 90° rolled section,
        // align width (Y) and height (Z) to match the bar's actual orientation.
        if (referencePart is not null && !referencePart.Contours.IsDefaultOrEmpty)
        {
            TryInferYzExtentsFromOuterContours(referencePart, ref width, ref height);
        }

        string famLower = family.Trim().ToLowerInvariant();
        bool isRound = famLower.Contains("round", StringComparison.Ordinal)
            || famLower.Contains("pipe", StringComparison.Ordinal);
        bool isChannel = famLower.Contains("channel", StringComparison.Ordinal)
            || famLower.Contains("unp", StringComparison.Ordinal)
            || famLower is "u" or "c";
        bool isAngle = famLower.Contains("angle", StringComparison.Ordinal)
            || famLower is "l";
        bool isIBeam = !isRound
            && (famLower.Contains("ibeam", StringComparison.Ordinal)
                || famLower.Contains("i-beam", StringComparison.Ordinal)
                || famLower.Contains("hbeam", StringComparison.Ordinal)
                || famLower.Contains("h-beam", StringComparison.Ordinal)
                || famLower.StartsWith("hea", StringComparison.Ordinal)
                || famLower.StartsWith("heb", StringComparison.Ordinal)
                || famLower.StartsWith("hem", StringComparison.Ordinal)
                || famLower.StartsWith("ipe", StringComparison.Ordinal)
                || famLower.StartsWith("inp", StringComparison.Ordinal)
                || famLower is "i" or "h");

        if (isIBeam)
        {
            return BuildIBeamHeadTrimContours(trimX, width, height, wall, referencePart);
        }

        ImmutableArray<ContourSamplePoint> points;
        bool isClosed;

        if (isRound)
        {
            points = BuildRoundLoop(trimX, 0.5 * Math.Max(width, height));
            isClosed = true;
        }
        else if (isChannel)
        {
            points = BuildChannelOpenLoop(trimX, width, height, referencePart);
            isClosed = false;
        }
        else if (isAngle)
        {
            points = BuildAngleOpenLoop(trimX, width, height, referencePart);
            isClosed = false;
        }
        else
        {
            points = BuildRectangularLoop(trimX, width, height, wall);
            isClosed = true;
        }

        double perimeter = ComputePolylineLength(points, isClosed);
        return ImmutableArray.Create(new ExtractedContour(
            ContourId: HeadTrimContourId,
            Kind: ContourKind.Cutoff,
            IsClosed: isClosed,
            Points: points,
            MinXMm: trimX,
            MaxXMm: trimX,
            PerimeterMm: perimeter,
            IsOuterContour: true));
    }

    private static void TryInferYzExtentsFromOuterContours(
        ExtractedPartContours part,
        ref double yWidth,
        ref double zHeight)
    {
        double minY = double.PositiveInfinity, maxY = double.NegativeInfinity;
        double minZ = double.PositiveInfinity, maxZ = double.NegativeInfinity;
        bool any = false;

        foreach (var contour in part.Contours)
        {
            if (!contour.IsOuterContour || contour.Points.IsDefaultOrEmpty)
                continue;

            foreach (var pt in contour.Points)
            {
                if (!pt.PositionMm.IsFinite)
                    continue;

                if (pt.PositionMm.Y < minY) minY = pt.PositionMm.Y;
                if (pt.PositionMm.Y > maxY) maxY = pt.PositionMm.Y;
                if (pt.PositionMm.Z < minZ) minZ = pt.PositionMm.Z;
                if (pt.PositionMm.Z > maxZ) maxZ = pt.PositionMm.Z;
                any = true;
            }
        }

        if (!any)
            return;

        double spanY = maxY - minY;
        double spanZ = maxZ - minZ;
        if (spanY <= 1.0 || spanZ <= 1.0)
            return;

        // Swap if observed outer extents match (height, width) significantly closer than (width, height).
        double directErr = Math.Abs(spanY - yWidth) + Math.Abs(spanZ - zHeight);
        double swappedErr = Math.Abs(spanY - zHeight) + Math.Abs(spanZ - yWidth);
        if (swappedErr + 1.0 < directErr)
        {
            (yWidth, zHeight) = (zHeight, yWidth);
        }
    }

    private static ImmutableArray<ContourSamplePoint> BuildRoundLoop(double x, double radius)
    {
        const int segments = 36;
        var cutFaceNormal = new Vec3D(-1.0, 0.0, 0.0);
        var builder = ImmutableArray.CreateBuilder<ContourSamplePoint>(segments);

        for (int i = 0; i < segments; i++)
        {
            double angle = (2.0 * Math.PI * i) / segments;
            double ny = Math.Sin(angle);
            double nz = Math.Cos(angle);
            builder.Add(new ContourSamplePoint(
                PositionMm: new Vec3D(x, radius * ny, radius * nz),
                SurfaceNormal: new Vec3D(0.0, ny, nz),
                CutFaceNormal: cutFaceNormal,
                BevelAngleDeg: 0.0));
        }

        return builder.ToImmutable();
    }

    private static ImmutableArray<ContourSamplePoint> BuildRectangularLoop(
        double x,
        double widthY,
        double heightZ,
        double wallThickness)
    {
        double halfY = 0.5 * widthY;
        double halfZ = 0.5 * heightZ;
        double maxR = 0.2 * Math.Min(halfY, halfZ);
        double r = Math.Clamp(wallThickness > 0.0 ? wallThickness : maxR, 0.0, maxR);
        var cutFaceNormal = new Vec3D(-1.0, 0.0, 0.0);
        var builder = ImmutableArray.CreateBuilder<ContourSamplePoint>(24);

        // Start at top midpoint (0, +halfZ) moving clockwise in (Y, Z) from +Z -> +Y -> -Z -> -Y -> +Z.
        // Top wall midpoint + end before top-right corner
        builder.Add(Pt(x, 0.0, halfZ, 0.0, 1.0, cutFaceNormal));
        AddCornerArc(builder, x, halfY - r, halfZ - r, r, 0.0, Math.PI * 0.5, cutFaceNormal);
        // Right wall midpoint
        builder.Add(Pt(x, halfY, 0.0, 1.0, 0.0, cutFaceNormal));
        AddCornerArc(builder, x, halfY - r, -halfZ + r, r, Math.PI * 0.5, Math.PI, cutFaceNormal);
        // Bottom wall midpoint
        builder.Add(Pt(x, 0.0, -halfZ, 0.0, -1.0, cutFaceNormal));
        AddCornerArc(builder, x, -halfY + r, -halfZ + r, r, Math.PI, Math.PI * 1.5, cutFaceNormal);
        // Left wall midpoint
        builder.Add(Pt(x, -halfY, 0.0, -1.0, 0.0, cutFaceNormal));
        AddCornerArc(builder, x, -halfY + r, halfZ - r, r, Math.PI * 1.5, Math.PI * 2.0, cutFaceNormal);

        return builder.ToImmutable();
    }

    private static void AddCornerArc(
        ImmutableArray<ContourSamplePoint>.Builder builder,
        double x,
        double cy,
        double cz,
        double r,
        double startRad,
        double endRad,
        Vec3D cutFaceNormal)
    {
        const int steps = 4;
        for (int i = 0; i <= steps; i++)
        {
            double a = startRad + ((endRad - startRad) * i) / steps;
            double ny = Math.Sin(a);
            double nz = Math.Cos(a);
            builder.Add(Pt(x, cy + (r * ny), cz + (r * nz), ny, nz, cutFaceNormal));
        }
    }

    private static ImmutableArray<ContourSamplePoint> BuildChannelOpenLoop(
        double x,
        double widthY,
        double heightZ,
        ExtractedPartContours? referencePart)
    {
        // Canonical Argent Channel framing (OpenProfileFacingRule):
        // web at +Z (UP), flanges at -Y and +Y, open mouth at -Z (DOWN).
        // If referencePart's real open outer contours show a rolled channel (3 orthogonal walls,
        // 1 missing mouth side), rotate to align with the observed web normal.
        (bool hasPosY, bool hasNegY, bool hasPosZ, bool hasNegZ) = DetectOpenOuterCardinalWalls(referencePart);
        int wallCount = (hasPosY ? 1 : 0) + (hasNegY ? 1 : 0) + (hasPosZ ? 1 : 0) + (hasNegZ ? 1 : 0);

        // Determine web direction (opposite the single missing mouth side); default is +Z.
        (double WebY, double WebZ) webDir = (0.0, 1.0);
        if (wallCount == 3)
        {
            if (!hasNegZ) webDir = (0.0, 1.0);       // mouth -Z -> web +Z (canonical)
            else if (!hasPosZ) webDir = (0.0, -1.0); // mouth +Z -> web -Z (rolled 180°)
            else if (!hasNegY) webDir = (1.0, 0.0);  // mouth -Y -> web +Y (rolled +90°)
            else if (!hasPosY) webDir = (-1.0, 0.0); // mouth +Y -> web -Y (rolled -90°)
        }

        // Tangent axis perpendicular to webDir in YZ: flgDir = (webZ, -webY) so (flgDir, webDir) is right-handed.
        double flgY = webDir.WebZ;
        double flgZ = -webDir.WebY;

        double halfY = 0.5 * widthY;
        double halfZ = 0.5 * heightZ;
        double halfWebSpan = Math.Abs(flgY) > 0.5 ? halfY : halfZ;
        double halfFlangeSpan = Math.Abs(webDir.WebZ) > 0.5 ? halfZ : halfY;

        var cutFaceNormal = new Vec3D(-1.0, 0.0, 0.0);
        var builder = ImmutableArray.CreateBuilder<ContourSamplePoint>(11);

        ContourSamplePoint LocalPt(double alongWeb, double alongNormal, double nAlongWeb, double nAlongNormal)
        {
            double py = (alongWeb * flgY) + (alongNormal * webDir.WebY);
            double pz = (alongWeb * flgZ) + (alongNormal * webDir.WebZ);
            double ny = (nAlongWeb * flgY) + (nAlongNormal * webDir.WebY);
            double nz = (nAlongWeb * flgZ) + (nAlongNormal * webDir.WebZ);
            return Pt(x, py, pz, ny, nz, cutFaceNormal);
        }

        double s = Math.Sqrt(0.5);
        // Flange 1 (-flgDir) from mouth tip -> corner 1 -> web (+webDir) -> corner 2 -> Flange 2 (+flgDir) to mouth tip.
        builder.Add(LocalPt(-halfWebSpan, -halfFlangeSpan, -1.0, 0.0));
        builder.Add(LocalPt(-halfWebSpan, 0.0, -1.0, 0.0));
        builder.Add(LocalPt(-halfWebSpan, halfFlangeSpan, -1.0, 0.0));
        builder.Add(LocalPt(-halfWebSpan, halfFlangeSpan, -s, s));
        builder.Add(LocalPt(-halfWebSpan, halfFlangeSpan, 0.0, 1.0));
        builder.Add(LocalPt(0.0, halfFlangeSpan, 0.0, 1.0));
        builder.Add(LocalPt(halfWebSpan, halfFlangeSpan, 0.0, 1.0));
        builder.Add(LocalPt(halfWebSpan, halfFlangeSpan, s, s));
        builder.Add(LocalPt(halfWebSpan, halfFlangeSpan, 1.0, 0.0));
        builder.Add(LocalPt(halfWebSpan, 0.0, 1.0, 0.0));
        builder.Add(LocalPt(halfWebSpan, -halfFlangeSpan, 1.0, 0.0));

        return builder.ToImmutable();
    }

    private static ImmutableArray<ContourSamplePoint> BuildAngleOpenLoop(
        double x,
        double widthY,
        double heightZ,
        ExtractedPartContours? referencePart)
    {
        // Canonical Argent Angle framing (OpenProfileFacingRule):
        // flat bottom leg at -Z, vertical leg at +Y (legs [+Y, -Z], open corner at -Y/+Z).
        // If referencePart's real open outer contours show a different adjacent leg pair
        // (e.g. [-Y, -Z] handedness or 90/180/270° rolled), align strictly to those 2 walls.
        (bool hasPosY, bool hasNegY, bool hasPosZ, bool hasNegZ) = DetectOpenOuterCardinalWalls(referencePart);
        int wallCount = (hasPosY ? 1 : 0) + (hasNegY ? 1 : 0) + (hasPosZ ? 1 : 0) + (hasNegZ ? 1 : 0);

        double legYSign = 1.0;  // +Y default
        double legZSign = -1.0; // -Z default
        if (wallCount == 2 && (hasPosY ^ hasNegY) && (hasPosZ ^ hasNegZ))
        {
            legYSign = hasPosY ? 1.0 : -1.0;
            legZSign = hasPosZ ? 1.0 : -1.0;
        }

        double halfY = 0.5 * widthY;
        double halfZ = 0.5 * heightZ;
        double cornerY = legYSign * halfY;
        double cornerZ = legZSign * halfZ;
        double s = Math.Sqrt(0.5);
        var cutFaceNormal = new Vec3D(-1.0, 0.0, 0.0);
        var builder = ImmutableArray.CreateBuilder<ContourSamplePoint>(7);

        // Trace vertical leg (Y = cornerY, normal = (legYSign, 0)) from free tip -> outer corner ->
        // smooth 45° corner transition -> horizontal leg (Z = cornerZ, normal = (0, legZSign)) to free tip.
        builder.Add(Pt(x, cornerY, -cornerZ, legYSign, 0.0, cutFaceNormal));
        builder.Add(Pt(x, cornerY, 0.0, legYSign, 0.0, cutFaceNormal));
        builder.Add(Pt(x, cornerY, cornerZ, legYSign, 0.0, cutFaceNormal));
        builder.Add(Pt(x, cornerY, cornerZ, legYSign * s, legZSign * s, cutFaceNormal));
        builder.Add(Pt(x, cornerY, cornerZ, 0.0, legZSign, cutFaceNormal));
        builder.Add(Pt(x, 0.0, cornerZ, 0.0, legZSign, cutFaceNormal));
        builder.Add(Pt(x, -cornerY, cornerZ, 0.0, legZSign, cutFaceNormal));

        return builder.ToImmutable();
    }

    private static ImmutableArray<ExtractedContour> BuildIBeamHeadTrimContours(
        double x,
        double widthY,
        double heightZ,
        double wallThickness,
        ExtractedPartContours? referencePart)
    {
        // Canonical Argent I-Beam framing (OpenProfileFacingRule):
        // horizontal flanges at +Z and -Z, central vertical web approached from +Y.
        // Detect if referencePart is rolled 90° (flanges at ±Y, web approached from ±Z).
        bool rolledFlangesOnY = false;
        double webNormalSign = 1.0;
        double webCoordOffset = 0.0;
        double? inferredWebHalfSpan = null;

        if (referencePart is not null && !referencePart.Contours.IsDefaultOrEmpty)
        {
            (bool hasPosY, bool hasNegY, bool hasPosZ, bool hasNegZ) = DetectOpenOuterCardinalWalls(referencePart);
            int wallCount = (hasPosY ? 1 : 0) + (hasNegY ? 1 : 0) + (hasPosZ ? 1 : 0) + (hasNegZ ? 1 : 0);
            if (wallCount == 3 && hasPosY && hasNegY && (hasPosZ ^ hasNegZ))
            {
                rolledFlangesOnY = true;
                webNormalSign = hasPosZ ? 1.0 : -1.0;
            }
            else if (wallCount == 3 && hasPosZ && hasNegZ && (hasPosY ^ hasNegY))
            {
                rolledFlangesOnY = false;
                webNormalSign = hasPosY ? 1.0 : -1.0;
            }

            // Infer actual web offset & clear inner-web height from referencePart's open web contour if available.
            foreach (var contour in referencePart.Contours)
            {
                if (!contour.IsOuterContour || contour.IsClosed || contour.Points.IsDefaultOrEmpty)
                    continue;

                bool allWebNormal = true;
                double minWebT = double.PositiveInfinity, maxWebT = double.NegativeInfinity;
                double offsetSum = 0.0;
                int count = 0;

                foreach (var pt in contour.Points)
                {
                    if (!pt.PositionMm.IsFinite || !pt.SurfaceNormal.IsFinite)
                        continue;

                    double dotWeb = rolledFlangesOnY
                        ? pt.SurfaceNormal.Z * webNormalSign
                        : pt.SurfaceNormal.Y * webNormalSign;
                    if (dotWeb < 0.90)
                    {
                        allWebNormal = false;
                        break;
                    }

                    double t = rolledFlangesOnY ? pt.PositionMm.Y : pt.PositionMm.Z;
                    double off = rolledFlangesOnY ? pt.PositionMm.Z : pt.PositionMm.Y;
                    if (t < minWebT) minWebT = t;
                    if (t > maxWebT) maxWebT = t;
                    offsetSum += off;
                    count++;
                }

                if (allWebNormal && count >= 2 && double.IsFinite(minWebT) && double.IsFinite(maxWebT) && maxWebT > minWebT + 1.0)
                {
                    webCoordOffset = offsetSum / count;
                    inferredWebHalfSpan = 0.5 * (maxWebT - minWebT);
                    break;
                }
            }
        }

        double halfY = 0.5 * widthY;
        double halfZ = 0.5 * heightZ;
        double flangeHalfSpan = rolledFlangesOnY ? halfZ : halfY;
        double flangeDist = rolledFlangesOnY ? halfY : halfZ;
        double defaultWebHalf = wallThickness > 0.0 && wallThickness < flangeDist
            ? Math.Max(1.0, flangeDist - wallThickness)
            : Math.Max(1.0, 0.85 * flangeDist);
        double webHalfSpan = inferredWebHalfSpan.HasValue
            ? Math.Clamp(inferredWebHalfSpan.Value, 1.0, flangeDist)
            : defaultWebHalf;

        var cutFaceNormal = new Vec3D(-1.0, 0.0, 0.0);

        ExtractedContour MakePass(string id, ImmutableArray<ContourSamplePoint> pts) =>
            new(
                ContourId: id,
                Kind: ContourKind.Cutoff,
                IsClosed: false,
                Points: pts,
                MinXMm: x,
                MaxXMm: x,
                PerimeterMm: ComputePolylineLength(pts, isClosed: false),
                IsOuterContour: true);

        if (!rolledFlangesOnY)
        {
            // Pass 1: Top flange (+Z) — single clean open sweep without backtracking.
            var topFlange = ImmutableArray.Create(
                Pt(x, -flangeHalfSpan, flangeDist, 0.0, 1.0, cutFaceNormal),
                Pt(x, 0.0, flangeDist, 0.0, 1.0, cutFaceNormal),
                Pt(x, flangeHalfSpan, flangeDist, 0.0, 1.0, cutFaceNormal));

            // Pass 2: Central web (+Y or -Y) — separate pass with safe Z retract before/after rotary index.
            var webPass = ImmutableArray.Create(
                Pt(x, webCoordOffset, webHalfSpan, webNormalSign, 0.0, cutFaceNormal),
                Pt(x, webCoordOffset, 0.0, webNormalSign, 0.0, cutFaceNormal),
                Pt(x, webCoordOffset, -webHalfSpan, webNormalSign, 0.0, cutFaceNormal));

            // Pass 3: Bottom flange (-Z) — single clean open sweep without backtracking.
            var bottomFlange = ImmutableArray.Create(
                Pt(x, -flangeHalfSpan, -flangeDist, 0.0, -1.0, cutFaceNormal),
                Pt(x, 0.0, -flangeDist, 0.0, -1.0, cutFaceNormal),
                Pt(x, flangeHalfSpan, -flangeDist, 0.0, -1.0, cutFaceNormal));

            return ImmutableArray.Create(
                MakePass($"{HeadTrimContourId}-1", topFlange),
                MakePass($"{HeadTrimContourId}-2", webPass),
                MakePass($"{HeadTrimContourId}-3", bottomFlange));
        }
        else
        {
            // Rolled 90° I-beam: flanges at +Y and -Y, web along Y approached from +Z or -Z.
            var rightFlange = ImmutableArray.Create(
                Pt(x, flangeDist, -flangeHalfSpan, 1.0, 0.0, cutFaceNormal),
                Pt(x, flangeDist, 0.0, 1.0, 0.0, cutFaceNormal),
                Pt(x, flangeDist, flangeHalfSpan, 1.0, 0.0, cutFaceNormal));

            var webPass = ImmutableArray.Create(
                Pt(x, webHalfSpan, webCoordOffset, 0.0, webNormalSign, cutFaceNormal),
                Pt(x, 0.0, webCoordOffset, 0.0, webNormalSign, cutFaceNormal),
                Pt(x, -webHalfSpan, webCoordOffset, 0.0, webNormalSign, cutFaceNormal));

            var leftFlange = ImmutableArray.Create(
                Pt(x, -flangeDist, -flangeHalfSpan, -1.0, 0.0, cutFaceNormal),
                Pt(x, -flangeDist, 0.0, -1.0, 0.0, cutFaceNormal),
                Pt(x, -flangeDist, flangeHalfSpan, -1.0, 0.0, cutFaceNormal));

            return ImmutableArray.Create(
                MakePass($"{HeadTrimContourId}-1", rightFlange),
                MakePass($"{HeadTrimContourId}-2", webPass),
                MakePass($"{HeadTrimContourId}-3", leftFlange));
        }
    }

    private static (bool HasPosY, bool HasNegY, bool HasPosZ, bool HasNegZ) DetectOpenOuterCardinalWalls(
        ExtractedPartContours? referencePart)
    {
        bool hasPosY = false, hasNegY = false, hasPosZ = false, hasNegZ = false;
        if (referencePart is null || referencePart.Contours.IsDefaultOrEmpty)
            return (false, false, false, false);

        foreach (var contour in referencePart.Contours)
        {
            // Only inspect real open outer end contours so closed synthetic stubs do not mislead orientation.
            if (!contour.IsOuterContour || contour.IsClosed || contour.Points.IsDefaultOrEmpty)
                continue;

            foreach (var pt in contour.Points)
            {
                if (!pt.SurfaceNormal.IsFinite)
                    continue;

                if (pt.SurfaceNormal.Y > 0.90) hasPosY = true;
                else if (pt.SurfaceNormal.Y < -0.90) hasNegY = true;
                else if (pt.SurfaceNormal.Z > 0.90) hasPosZ = true;
                else if (pt.SurfaceNormal.Z < -0.90) hasNegZ = true;
            }
        }

        return (hasPosY, hasNegY, hasPosZ, hasNegZ);
    }

    private static ContourSamplePoint Pt(double x, double y, double z, double ny, double nz, Vec3D cutFaceNormal) =>
        new(
            PositionMm: new Vec3D(x, y, z),
            SurfaceNormal: new Vec3D(0.0, ny, nz).Normalized(),
            CutFaceNormal: cutFaceNormal,
            BevelAngleDeg: 0.0);

    private static double ComputePolylineLength(ImmutableArray<ContourSamplePoint> points, bool isClosed)
    {
        if (points.Length < 2)
            return 0.0;

        double total = 0.0;
        for (int i = 1; i < points.Length; i++)
            total += points[i - 1].PositionMm.DistanceTo(points[i].PositionMm);

        if (isClosed)
            total += points[^1].PositionMm.DistanceTo(points[0].PositionMm);

        return total;
    }

    private sealed class WorkingContour(ExtractedContour contour)
    {
        public ExtractedContour Contour { get; } = contour;
        public bool IsSharedCommonCut { get; set; }
        public string? CommonCutPartnerId { get; set; }
    }
}
