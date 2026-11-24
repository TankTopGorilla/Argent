using System.Collections.Immutable;
using System.Text;
using OcctSharp;

namespace TPNA_V2.Geometry.Cad;

/// <summary>One unique part group extracted from a multi-body STEP/IGES assembly.</summary>
public sealed record SplitAssemblyPart(
    string Name,
    string OutputPath,
    int Quantity,
    double VolumeMm3,
    double SurfaceAreaMm2,
    double LengthApproxMm);

/// <summary>Result of splitting a multi-body STEP/IGES assembly into deduplicated single-solid STEP files.</summary>
public sealed record SplitAssemblyResult(
    bool Succeeded,
    int TotalSolids,
    ImmutableArray<SplitAssemblyPart> Parts,
    string? FailureReason);

/// <summary>
/// Splits a multi-body / weldment STEP or IGES assembly into deduplicated single-solid STEP files.
///
/// <para><b>Rotation-invariant grouping.</b> Each solid is fingerprinted by three rigid-motion
/// invariants: Volume (mm³), Surface Area (mm²), and Diameter (maximum pairwise distance across
/// vertices and sampled edge points, mm). Identical tubes/beams placed at arbitrary 3D positions
/// and orientations in a weldment collapse into one exported STEP file with <c>Quantity = count</c>.</para>
/// </summary>
public static class AssemblySplitter
{
    private const double RelativeVolumeTolerance = 0.01;
    private const double AbsoluteVolumeFloorMm3 = 1.0;
    private const double RelativeAreaTolerance = 0.01;
    private const double AbsoluteAreaFloorMm2 = 1e-3;
    private const double LinearDimensionToleranceMm = 0.5;
    private const int EdgeSampleDivisions = 8;
    private const int ExactPairwiseLimit = 1024;

    private readonly record struct SolidFingerprint(
        int SolidIndex,
        double VolumeMm3,
        double SurfaceAreaMm2,
        double DiameterMm);

    /// <summary>
    /// Reads a STEP/IGES assembly, extracts all solids, groups rigid-motion-equivalent solids,
    /// and writes one verified single-solid STEP file per unique group into <paramref name="outputDirectory"/>.
    /// </summary>
    public static SplitAssemblyResult Split(string sourcePath, string outputDirectory)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
            return Fail("source path is empty");
        if (!File.Exists(sourcePath))
            return Fail($"file not found: {sourcePath}");
        if (string.IsNullOrWhiteSpace(outputDirectory))
            return Fail("output directory is empty");

        string ext = Path.GetExtension(sourcePath).ToLowerInvariant();
        bool isStep = ext is ".step" or ".stp";
        bool isIges = ext is ".igs" or ".iges";
        if (!isStep && !isIges)
            return Fail($"unsupported format '{ext}' (STEP/IGES only)");

        Shape? imported;
        try
        {
            string? stepFailure = null;
            imported = isStep
                ? CadImporter.ReadStepShape(sourcePath, out stepFailure)
                : ShapeExchange.ReadIges(sourcePath);

            if (imported is null || imported.IsNull)
            {
                imported?.Dispose();
                return Fail(stepFailure ?? "reader produced no shape");
            }
        }
        catch (NativeEnvironmentException)
        {
            throw;
        }
        catch (Exception ex) when (CadImporter.IsNativeEnvironment(ex))
        {
            throw new NativeEnvironmentException(
                "the OcctSharp native runtime could not be loaded: " + ex.Message, ex);
        }
        catch (Exception ex)
        {
            return Fail($"import threw {ex.GetType().Name}: {ex.Message}");
        }

        Shape[] solids = Array.Empty<Shape>();
        try
        {
            solids = imported.GetSubShapes(ShapeKind.Solid);
            if (solids.Length == 0)
                return Fail("no solids found in assembly file");

            var fingerprints = new List<SolidFingerprint>(solids.Length);
            for (int i = 0; i < solids.Length; i++)
            {
                SolidFingerprint fp = MeasureFingerprint(solids[i], i);
                if (!double.IsFinite(fp.VolumeMm3) || fp.VolumeMm3 <= 0 ||
                    !double.IsFinite(fp.SurfaceAreaMm2) || fp.SurfaceAreaMm2 <= 0 ||
                    !double.IsFinite(fp.DiameterMm) || fp.DiameterMm <= 0)
                {
                    return Fail(FormattableString.Invariant(
                        $"solid #{i + 1} has degenerate geometry (volume={fp.VolumeMm3:F3} mm³, area={fp.SurfaceAreaMm2:F3} mm², diameter={fp.DiameterMm:F3} mm)"));
                }

                fingerprints.Add(fp);
            }

            // Group equivalent solids in deterministic first-seen order.
            var groups = new List<(SolidFingerprint Representative, int Count)>();
            foreach (SolidFingerprint fp in fingerprints)
            {
                int matchIndex = -1;
                for (int g = 0; g < groups.Count; g++)
                {
                    if (Matches(groups[g].Representative, fp))
                    {
                        matchIndex = g;
                        break;
                    }
                }

                if (matchIndex >= 0)
                {
                    groups[matchIndex] = (groups[matchIndex].Representative, groups[matchIndex].Count + 1);
                }
                else
                {
                    groups.Add((fp, 1));
                }
            }

            Directory.CreateDirectory(outputDirectory);
            string stem = SanitizeStem(Path.GetFileNameWithoutExtension(sourcePath));

            var parts = ImmutableArray.CreateBuilder<SplitAssemblyPart>(groups.Count);
            for (int g = 0; g < groups.Count; g++)
            {
                (SolidFingerprint rep, int quantity) = groups[g];
                string partName = FormattableString.Invariant($"{stem}_Part_{g + 1:000}");
                string outPath = Path.Combine(outputDirectory, partName + ".step");

                if (!TryWriteAndVerifySolid(solids[rep.SolidIndex], outPath, out string? writeError))
                {
                    return Fail($"failed writing '{partName}': {writeError}");
                }

                parts.Add(new SplitAssemblyPart(
                    Name: partName,
                    OutputPath: outPath,
                    Quantity: quantity,
                    VolumeMm3: rep.VolumeMm3,
                    SurfaceAreaMm2: rep.SurfaceAreaMm2,
                    LengthApproxMm: rep.DiameterMm));
            }

            return new SplitAssemblyResult(
                Succeeded: true,
                TotalSolids: solids.Length,
                Parts: parts.MoveToImmutable(),
                FailureReason: null);
        }
        catch (NativeEnvironmentException)
        {
            throw;
        }
        catch (Exception ex) when (CadImporter.IsNativeEnvironment(ex))
        {
            throw new NativeEnvironmentException(
                "the OcctSharp native runtime could not be loaded: " + ex.Message, ex);
        }
        catch (Exception ex)
        {
            return Fail($"assembly split failed: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            foreach (Shape s in solids)
                s.Dispose();
            imported.Dispose();
        }
    }

    internal static bool Matches(
        double volA, double areaA, double dimA,
        double volB, double areaB, double dimB)
    {
        double volLimit = Math.Max(AbsoluteVolumeFloorMm3, RelativeVolumeTolerance * Math.Max(volA, volB));
        if (Math.Abs(volA - volB) > volLimit)
            return false;

        double areaLimit = Math.Max(AbsoluteAreaFloorMm2, RelativeAreaTolerance * Math.Max(areaA, areaB));
        if (Math.Abs(areaA - areaB) > areaLimit)
            return false;

        return Math.Abs(dimA - dimB) <= LinearDimensionToleranceMm;
    }

    private static bool Matches(SolidFingerprint a, SolidFingerprint b) =>
        Matches(a.VolumeMm3, a.SurfaceAreaMm2, a.DiameterMm, b.VolumeMm3, b.SurfaceAreaMm2, b.DiameterMm);

    private static SolidFingerprint MeasureFingerprint(Shape solid, int index)
    {
        double volume = Math.Abs(CadImporter.VolumeOf(solid));
        double surfaceArea = ComputeSurfaceArea(solid);
        double diameter = ComputeDiameter(solid);
        return new SolidFingerprint(index, volume, surfaceArea, diameter);
    }

    /// <summary>
    /// Computes total surface area by summing face areas. In OcctSharp 8.0.1,
    /// <c>InspectProperties(Area)</c> accepts faces/shells and rejects solids directly.
    /// </summary>
    private static double ComputeSurfaceArea(Shape solid)
    {
        Shape[] faces = solid.GetSubShapes(ShapeKind.Face);
        double total = 0;
        try
        {
            foreach (Shape face in faces)
            {
                double area = face.InspectProperties(InspectionPropertyKind.Area).Mass;
                if (double.IsFinite(area))
                    total += Math.Abs(area);
            }
        }
        finally
        {
            foreach (Shape face in faces)
                face.Dispose();
        }

        return total;
    }

    /// <summary>
    /// Computes the rigid-rotation-invariant diameter (maximum pairwise Euclidean distance)
    /// over vertices and sampled edge points of the solid.
    /// </summary>
    private static double ComputeDiameter(Shape solid)
    {
        var points = new List<(double X, double Y, double Z)>();
        var seen = new HashSet<(long, long, long)>();

        void AddPoint(double x, double y, double z)
        {
            if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z))
                return;
            var key = (
                (long)Math.Round(x * 1000.0),
                (long)Math.Round(y * 1000.0),
                (long)Math.Round(z * 1000.0));
            if (seen.Add(key))
                points.Add((x, y, z));
        }

        Shape[] vertices = solid.GetSubShapes(ShapeKind.Vertex);
        try
        {
            foreach (Shape vertex in vertices)
            {
                BoundingBox3d box = vertex.GetBoundingBox();
                AddPoint(
                    0.5 * (box.Minimum.X + box.Maximum.X),
                    0.5 * (box.Minimum.Y + box.Maximum.Y),
                    0.5 * (box.Minimum.Z + box.Maximum.Z));
            }
        }
        finally
        {
            foreach (Shape vertex in vertices)
                vertex.Dispose();
        }

        Shape[] edges = solid.GetSubShapes(ShapeKind.Edge);
        try
        {
            foreach (Shape edge in edges)
            {
                try
                {
                    EdgeCurveSnapshot snap = edge.GetEdgeCurveSnapshot();
                    double t0 = snap.FirstParameter;
                    double t1 = snap.LastParameter;
                    if (!double.IsFinite(t0) || !double.IsFinite(t1) || Math.Abs(t1 - t0) <= 1e-12)
                        continue;

                    for (int k = 0; k <= EdgeSampleDivisions; k++)
                    {
                        double t = t0 + (t1 - t0) * k / EdgeSampleDivisions;
                        GpPoint p = edge.EvaluateEdge(t).Point;
                        AddPoint(p.X, p.Y, p.Z);
                    }
                }
                catch (Exception ex) when (ex is not NativeEnvironmentException)
                {
                    // Skip un-evaluable edge curves; vertices and remaining edges still bound the solid.
                }
            }
        }
        finally
        {
            foreach (Shape edge in edges)
                edge.Dispose();
        }

        if (points.Count < 2)
        {
            BoundingBox3d box = solid.GetBoundingBox();
            double dx = box.Maximum.X - box.Minimum.X;
            double dy = box.Maximum.Y - box.Minimum.Y;
            double dz = box.Maximum.Z - box.Minimum.Z;
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        if (points.Count <= ExactPairwiseLimit)
            return ExactMaxDistance(points);

        return FastApproxExactDiameter(points);
    }

    private static double ExactMaxDistance(List<(double X, double Y, double Z)> pts)
    {
        double bestSq = 0;
        int n = pts.Count;
        for (int i = 0; i < n; i++)
        {
            (double ix, double iy, double iz) = pts[i];
            for (int j = i + 1; j < n; j++)
            {
                double dx = ix - pts[j].X;
                double dy = iy - pts[j].Y;
                double dz = iz - pts[j].Z;
                double sq = dx * dx + dy * dy + dz * dz;
                if (sq > bestSq)
                    bestSq = sq;
            }
        }

        return Math.Sqrt(bestSq);
    }

    /// <summary>
    /// For very large point clouds (&gt; 1024 points), selects extremal points along 13 uniform
    /// 3D directions (min &amp; max = 26 candidates) plus iterative farthest-point sweeps and a
    /// strided sample, then takes exact pairwise max over the candidate hull.
    /// </summary>
    private static double FastApproxExactDiameter(List<(double X, double Y, double Z)> pts)
    {
        var candidateIndices = new HashSet<int>();

        (double X, double Y, double Z)[] dirs =
        {
            (1, 0, 0), (0, 1, 0), (0, 0, 1),
            (1, 1, 0), (1, -1, 0), (1, 0, 1), (1, 0, -1), (0, 1, 1), (0, 1, -1),
            (1, 1, 1), (1, 1, -1), (1, -1, 1), (-1, 1, 1),
        };

        foreach (var d in dirs)
        {
            int minIdx = 0, maxIdx = 0;
            double minDot = double.PositiveInfinity, maxDot = double.NegativeInfinity;
            for (int i = 0; i < pts.Count; i++)
            {
                double dot = pts[i].X * d.X + pts[i].Y * d.Y + pts[i].Z * d.Z;
                if (dot < minDot) { minDot = dot; minIdx = i; }
                if (dot > maxDot) { maxDot = dot; maxIdx = i; }
            }

            candidateIndices.Add(minIdx);
            candidateIndices.Add(maxIdx);
        }

        // Iterative farthest-point sweep from first extremal point.
        int seed = candidateIndices.First();
        for (int iter = 0; iter < 6; iter++)
        {
            int farIdx = seed;
            double farSq = -1;
            var s = pts[seed];
            for (int i = 0; i < pts.Count; i++)
            {
                double dx = pts[i].X - s.X;
                double dy = pts[i].Y - s.Y;
                double dz = pts[i].Z - s.Z;
                double sq = dx * dx + dy * dy + dz * dz;
                if (sq > farSq)
                {
                    farSq = sq;
                    farIdx = i;
                }
            }

            candidateIndices.Add(farIdx);
            if (farIdx == seed) break;
            seed = farIdx;
        }

        int stride = Math.Max(1, pts.Count / 256);
        for (int i = 0; i < pts.Count; i += stride)
            candidateIndices.Add(i);

        var reduced = new List<(double X, double Y, double Z)>(candidateIndices.Count);
        foreach (int idx in candidateIndices)
            reduced.Add(pts[idx]);

        return ExactMaxDistance(reduced);
    }

    private static bool TryWriteAndVerifySolid(Shape solid, string outPath, out string? error)
    {
        error = null;
        string tempPath = outPath + ".tmp";
        Shape? reversed = null;
        try
        {
            Shape toWrite = solid;
            double vol = CadImporter.VolumeOf(solid);
            if (double.IsFinite(vol) && vol < 0)
            {
                reversed = solid.Reversed();
                if (double.IsFinite(CadImporter.VolumeOf(reversed)) && CadImporter.VolumeOf(reversed) > 0)
                    toWrite = reversed;
            }

            DeleteQuietly(tempPath);
            DeleteQuietly(outPath);

            ShapeExchange.WriteStep(toWrite, tempPath);
            var info = new FileInfo(tempPath);
            if (!info.Exists || info.Length == 0)
            {
                DeleteQuietly(tempPath);
                error = "STEP write produced no file or an empty file";
                return false;
            }

            File.Move(tempPath, outPath, overwrite: true);

            using Shape readBack = ShapeExchange.ReadStep(outPath);
            Shape[] readSolids = readBack.GetSubShapes(ShapeKind.Solid);
            try
            {
                if (readSolids.Length != 1)
                {
                    DeleteQuietly(outPath);
                    error = FormattableString.Invariant(
                        $"written STEP re-read as {readSolids.Length} solids instead of 1");
                    return false;
                }
            }
            finally
            {
                foreach (Shape rs in readSolids)
                    rs.Dispose();
            }

            return true;
        }
        catch (NativeEnvironmentException)
        {
            throw;
        }
        catch (Exception ex)
        {
            DeleteQuietly(tempPath);
            DeleteQuietly(outPath);
            error = $"{ex.GetType().Name}: {ex.Message}";
            return false;
        }
        finally
        {
            reversed?.Dispose();
        }
    }

    internal static string SanitizeStem(string stem)
    {
        if (string.IsNullOrWhiteSpace(stem))
            return "assembly";

        var builder = new StringBuilder(stem.Length);
        bool lastReplaced = false;
        foreach (char c in stem)
        {
            bool allowed = c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9')
                           or '.' or '_' or '-';
            if (allowed)
            {
                builder.Append(c);
                lastReplaced = false;
            }
            else if (!lastReplaced)
            {
                builder.Append('_');
                lastReplaced = true;
            }
        }

        string sanitized = builder.ToString().Trim('_', '.');
        return sanitized.Length == 0 ? "assembly" : sanitized;
    }

    private static void DeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static SplitAssemblyResult Fail(string reason) =>
        new(Succeeded: false, TotalSolids: 0, Parts: ImmutableArray<SplitAssemblyPart>.Empty, FailureReason: reason);
}
