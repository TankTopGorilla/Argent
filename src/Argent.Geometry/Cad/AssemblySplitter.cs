using System.Collections.Immutable;
using System.Text;
using OcctSharp;
using OcctSharp.RepairWorkspaces;

namespace Argent.Geometry.Cad;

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

        var solids = new List<Shape>();
        var lifetimeOwners = new List<IDisposable>();
        try
        {
            Shape[] directSolids = imported.GetSubShapes(ShapeKind.Solid);
            if (directSolids.Length > 0)
            {
                solids.AddRange(directSolids);
            }
            else if (isIges)
            {
                if (!TryRecoverIgesSolids(sourcePath, imported, lifetimeOwners, solids, out string? igesFailure))
                    return Fail(igesFailure ?? "no solids found in IGES assembly file");
            }

            if (solids.Count == 0)
                return Fail("no solids found in assembly file");

            var fingerprints = new List<SolidFingerprint>(solids.Count);
            for (int i = 0; i < solids.Count; i++)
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
                TotalSolids: solids.Count,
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
            for (int i = lifetimeOwners.Count - 1; i >= 0; i--)
                lifetimeOwners[i].Dispose();
            imported.Dispose();
        }
    }

    /// <summary>
    /// Recovers individual closed valid solids from a surface-only IGES assembly (e.g. SolidWorks
    /// default Type 144 Trimmed Parametric Surfaces, which carry 0 direct B-Rep solids).
    ///
    /// <para><b>Why isolated per-component / per-layer sewing matters.</b> Sewing all free faces
    /// of a weldment together fuses touching tubes along shared miter/T-joint edges into broken
    /// non-manifold shells. SolidWorks and other CAD exporters place each body on its own IGES
    /// layer (<c>Level 0..N</c>) or XDE assembly occurrence; reading through
    /// <see cref="XdeDocument.ReadIges(string)"/> isolates each body's faces before sewing so
    /// neighbouring tubes never interact. Fail-closed: every group must sew cleanly with zero
    /// unsewn faces and every shell closed, valid, and positive-volume.</para>
    /// </summary>
    private static bool TryRecoverIgesSolids(
        string sourcePath,
        Shape imported,
        List<IDisposable> lifetimeOwners,
        List<Shape> solids,
        out string? failure)
    {
        failure = null;
        var faceGroups = new List<(string Label, List<Shape> Faces)>();
        bool usedXde = false;

        try
        {
            XdeDocument doc = XdeDocument.ReadIges(sourcePath);
            lifetimeOwners.Add(doc);
            usedXde = true;

            XdeLabel[] freeShapes = doc.GetFreeShapes();
            bool hasAssembly = freeShapes.Any(l => l.IsAssembly);

            if (hasAssembly)
            {
                foreach (XdeLabel root in freeShapes)
                {
                    if (root.IsAssembly)
                    {
                        IReadOnlyList<XdeOccurrence> occurrences = root.GetOccurrences(recursive: true);
                        try
                        {
                            for (int i = 0; i < occurrences.Count; i++)
                            {
                                if (occurrences[i].IsAssembly)
                                    continue;

                                Shape? located = occurrences[i].GetLocatedShape();
                                if (located is null || located.IsNull)
                                {
                                    located?.Dispose();
                                    continue;
                                }

                                lifetimeOwners.Add(located);
                                string label = string.IsNullOrWhiteSpace(occurrences[i].ReferredLabel.Name)
                                    ? $"occurrence #{i + 1}"
                                    : occurrences[i].ReferredLabel.Name!;
                                CollectSolidsOrFaces(located, label, solids, faceGroups, lifetimeOwners);
                            }
                        }
                        finally
                        {
                            foreach (XdeOccurrence occ in occurrences)
                                occ.Dispose();
                        }
                    }
                    else
                    {
                        Shape? shape = root.Shape;
                        if (shape is null || shape.IsNull)
                        {
                            shape?.Dispose();
                            continue;
                        }

                        lifetimeOwners.Add(shape);
                        string label = string.IsNullOrWhiteSpace(root.Name) ? root.Entry : root.Name!;
                        CollectSolidsOrFaces(shape, label, solids, faceGroups, lifetimeOwners);
                    }
                }
            }
            else
            {
                // Preserve deterministic first-seen layer order (SolidWorks puts body 1 on Level 0
                // = empty Layers, body 2 on Level 1 = "1", ..., body N on Level N-1).
                var layerIndex = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (XdeLabel label in freeShapes)
                {
                    Shape? shape = label.Shape;
                    if (shape is null || shape.IsNull)
                    {
                        shape?.Dispose();
                        continue;
                    }

                    lifetimeOwners.Add(shape);
                    Shape[] shapeSolids = shape.GetSubShapes(ShapeKind.Solid);
                    if (shapeSolids.Length > 0)
                    {
                        solids.AddRange(shapeSolids);
                        continue;
                    }

                    Shape[] shapeFaces = shape.GetSubShapes(ShapeKind.Face);
                    if (shapeFaces.Length == 0)
                        continue;

                    foreach (Shape f in shapeFaces)
                        lifetimeOwners.Add(f);

                    string layerKey = label.Layers.Count > 0
                        ? string.Join("|", label.Layers.OrderBy(x => x, StringComparer.Ordinal))
                        : string.Empty;

                    if (!layerIndex.TryGetValue(layerKey, out int idx))
                    {
                        idx = faceGroups.Count;
                        layerIndex[layerKey] = idx;
                        faceGroups.Add((layerKey, new List<Shape>()));
                    }

                    faceGroups[idx].Faces.AddRange(shapeFaces);
                }
            }
        }
        catch (NativeEnvironmentException)
        {
            throw;
        }
        catch (Exception ex) when (CadImporter.IsNativeEnvironment(ex))
        {
            throw;
        }
        catch (Exception)
        {
            // Fall through to flat-face sewing on the ShapeExchange.ReadIges result below.
            usedXde = false;
            faceGroups.Clear();
        }

        if (!usedXde || (solids.Count == 0 && faceGroups.Count == 0))
        {
            Shape[] allFaces = imported.GetSubShapes(ShapeKind.Face);
            if (allFaces.Length > 0)
            {
                foreach (Shape f in allFaces)
                    lifetimeOwners.Add(f);
                faceGroups.Add((string.Empty, new List<Shape>(allFaces)));
            }
        }

        if (solids.Count == 0 && faceGroups.Count == 0)
        {
            failure = "no solids or surfaces found in IGES assembly file";
            return false;
        }

        foreach ((string groupLabel, List<Shape> groupFaces) in faceGroups)
        {
            if (groupFaces.Count == 0)
                continue;

            if (!TryRecoverSolidsFromFaces(groupFaces, lifetimeOwners, out List<Shape> groupSolids, out string? groupError))
            {
                if (faceGroups.Count == 1 && string.IsNullOrEmpty(groupLabel))
                {
                    failure =
                        $"IGES contains free surfaces with no per-body layer separation that could not be sewn into closed solids ({groupError}; touching bodies may have merged). Export as STEP, or export IGES as Manifold Solid (Type 186) / separate layers per body.";
                }
                else
                {
                    string displayLabel = string.IsNullOrEmpty(groupLabel) ? "0 (default)" : groupLabel;
                    failure =
                        $"IGES group/layer '{displayLabel}' ({groupFaces.Count} faces) could not be sewn into closed solid(s): {groupError}. Export as STEP or IGES Manifold Solid (Type 186).";
                }

                return false;
            }

            solids.AddRange(groupSolids);
        }

        if (solids.Count == 0)
        {
            failure = "no closed valid solids could be recovered from IGES assembly file";
            return false;
        }

        return true;
    }

    private static void CollectSolidsOrFaces(
        Shape shape,
        string label,
        List<Shape> solids,
        List<(string Label, List<Shape> Faces)> faceGroups,
        List<IDisposable> lifetimeOwners)
    {
        Shape[] shapeSolids = shape.GetSubShapes(ShapeKind.Solid);
        if (shapeSolids.Length > 0)
        {
            solids.AddRange(shapeSolids);
            return;
        }

        Shape[] shapeFaces = shape.GetSubShapes(ShapeKind.Face);
        if (shapeFaces.Length == 0)
            return;

        foreach (Shape f in shapeFaces)
            lifetimeOwners.Add(f);
        faceGroups.Add((label, new List<Shape>(shapeFaces)));
    }

    /// <summary>
    /// Fail-closed multi-shell sewing recovery over one isolated face group using the same
    /// P0-verified tolerance ladder as <see cref="CadImporter"/>. Accepts a tolerance rung only
    /// when every input face joins a shell (zero unsewn free faces) and every resulting shell
    /// is closed, valid, and produces a closed valid solid with volume &gt; 1 mm³.
    /// </summary>
    private static bool TryRecoverSolidsFromFaces(
        List<Shape> faces,
        List<IDisposable> lifetimeOwners,
        out List<Shape> solids,
        out string? failure)
    {
        solids = new List<Shape>();
        failure = null;
        if (faces.Count == 0)
        {
            failure = "no faces to sew";
            return false;
        }

        Shape[] faceArray = faces.ToArray();
        string? lastError = null;

        foreach (double tol in CadImporter.SewTolerances)
        {
            Shape sewed = ShapeFactory.Sew(faceArray, tol);
            if (sewed.IsNull)
            {
                sewed.Dispose();
                lastError = FormattableString.Invariant($"sew produced null shape at tol={tol:E1}");
                continue;
            }

            Shape[] shells = sewed.GetSubShapes(ShapeKind.Shell);
            if (shells.Length == 0)
            {
                sewed.Dispose();
                lastError = FormattableString.Invariant($"sew produced 0 shells at tol={tol:E1}");
                continue;
            }

            int facesInShells = 0;
            foreach (Shape sh in shells)
                facesInShells += sh.CountSubShapes(ShapeKind.Face);

            if (facesInShells != faceArray.Length)
            {
                foreach (Shape sh in shells) sh.Dispose();
                sewed.Dispose();
                lastError = FormattableString.Invariant(
                    $"only {facesInShells} of {faceArray.Length} faces joined shells at tol={tol:E1}");
                continue;
            }

            var builtSolids = new List<Shape>(shells.Length);
            var rungTempHandles = new List<Shape>();
            bool allOk = true;

            foreach (Shape shell in shells)
            {
                ShapeTopologySummary shellSummary = shell.GetTopologySummary();
                if (!shellSummary.IsClosed || !shell.IsValid)
                {
                    allOk = false;
                    lastError = FormattableString.Invariant(
                        $"unclosed/invalid shell (closed={shellSummary.IsClosed}, valid={shell.IsValid}, faces={shell.CountSubShapes(ShapeKind.Face)}) at tol={tol:E1}");
                    break;
                }

                Shape solid = RepairDiagnostics.SolidFromShell(shell);
                if (solid.IsNull)
                {
                    allOk = false;
                    lastError = FormattableString.Invariant($"SolidFromShell returned null at tol={tol:E1}");
                    break;
                }

                ShapeTopologySummary solidSummary = solid.GetTopologySummary();
                double volume = CadImporter.VolumeOf(solid);
                if (!solidSummary.IsClosed || !solid.IsValid ||
                    !double.IsFinite(volume) || Math.Abs(volume) <= CadImporter.MinimumRecoveredVolumeMm3)
                {
                    solid.Dispose();
                    allOk = false;
                    lastError = FormattableString.Invariant(
                        $"solid failed closure/validity/volume check (closed={solidSummary.IsClosed}, valid={solid.IsValid}, vol={volume:F3} mm³) at tol={tol:E1}");
                    break;
                }

                if (volume < 0)
                {
                    Shape reversed = solid.Reversed();
                    double flippedVolume = CadImporter.VolumeOf(reversed);
                    if (!double.IsFinite(flippedVolume) || flippedVolume <= CadImporter.MinimumRecoveredVolumeMm3)
                    {
                        reversed.Dispose();
                        solid.Dispose();
                        allOk = false;
                        lastError = FormattableString.Invariant(
                            $"solid had non-positive volume after orientation flip at tol={tol:E1}");
                        break;
                    }

                    rungTempHandles.Add(solid);
                    builtSolids.Add(reversed);
                }
                else
                {
                    builtSolids.Add(solid);
                }
            }

            if (allOk)
            {
                // Keep sewn compound, shells, and any pre-flip handles alive until Split finishes.
                lifetimeOwners.Add(sewed);
                foreach (Shape sh in shells) lifetimeOwners.Add(sh);
                foreach (Shape tmp in rungTempHandles) lifetimeOwners.Add(tmp);
                solids = builtSolids;
                return true;
            }

            foreach (Shape s in builtSolids) s.Dispose();
            foreach (Shape tmp in rungTempHandles) tmp.Dispose();
            foreach (Shape sh in shells) sh.Dispose();
            sewed.Dispose();
        }

        failure = lastError ?? "conservative sewing recovery failed";
        return false;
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
