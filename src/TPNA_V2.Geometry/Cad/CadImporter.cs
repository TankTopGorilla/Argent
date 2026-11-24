using OcctSharp;
using OcctSharp.RepairWorkspaces;
using TPNA_V2.Geometry.Diagnostics;

namespace TPNA_V2.Geometry.Cad;

/// <summary>
/// A single recovered solid plus how it was obtained (review evidence).
/// <para><b>Ownership (OcctSharp).</b> <see cref="OcctSharp.Shape"/> is <see cref="IDisposable"/>
/// and a subshape must not outlive its root. This type therefore owns BOTH handles - the
/// returned <see cref="Shape"/> and, when it is a subshape of the reader's own shape, that
/// root - and releases each exactly once.</para>
/// </summary>
public sealed class ImportedSolid : IDisposable
{
    private readonly Shape? _root;
    private int _disposed;

    /// <summary>The recovered solid. Valid only while this instance is undisposed.</summary>
    public Shape Shape { get; }

    /// <summary>How the solid was obtained: <c>direct-solid</c> or <c>sewn@TOLERANCE</c>.</summary>
    public string Recovery { get; }

    internal ImportedSolid(Shape shape, string recovery, Shape? root = null)
    {
        Shape = shape;
        Recovery = recovery;
        _root = ReferenceEquals(root, shape) ? null : root;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try
        {
            Shape.Dispose();
        }
        finally
        {
            _root?.Dispose();
        }
    }
}

/// <summary>
/// STEP/IGES import and conservative solid recovery on OcctSharp 8.0.1.
///
/// <para><b>Reader sequence.</b> STEP goes through <see cref="StepReadSession"/> (read status +
/// candidate-root count + file units, so "not parsed" and "parsed, no solid" stay distinct);
/// IGES goes through <see cref="ShapeExchange.ReadIges"/>, which yields a compound of FREE
/// FACES (0 solids, not closed) and therefore always needs the sewing ladder.</para>
///
/// <para><b>Sewing ladder (P0-verified).</b> <c>Sew(faces, tol)</c> then exactly one closed,
/// valid shell, then <c>RepairDiagnostics.SolidFromShell</c>, tolerances 2e-4, 5e-4, 1e-3, and
/// the result is accepted only when it is <c>closed &amp;&amp; valid &amp;&amp; |V| &gt; 1</c>.
/// 1e-4 silently produces a 0-volume invalid solid and 1e-6/1e-5 leave 2-4 unclosed shells,
/// which is why neither appears here.</para>
/// </summary>
public static class CadImporter
{
    /// <summary>Volume gate of the sewing ladder (mm3): below this the "solid" is degenerate.</summary>
    private const double MinimumRecoveredVolumeMm3 = 1.0;

    /// <summary>The verified sewing ladder, in order. Do not add 1e-4/1e-6 here (see the type remarks).</summary>
    private static readonly double[] SewTolerances = { 2e-4, 5e-4, 1e-3 };

    /// <summary>
    /// Imports one STEP/IGES file to exactly one valid solid, or returns null with a
    /// failure reason. <paramref name="parsedButNoSolid"/> distinguishes an environment/
    /// parse failure (false - LoadFailed) from content that parsed but could not be
    /// recovered to exactly one valid solid (true - NotSingleSolid; a geometry verdict).
    /// Throws <see cref="NativeEnvironmentException"/> when the native CAD runtime
    /// cannot load - that is an environment failure, never a geometry verdict.
    /// </summary>
    public static ImportedSolid? TryImport(string path, out string failure, out bool parsedButNoSolid)
    {
        Phase2ADiag.Mark("tryimport-enter");
        failure = string.Empty;
        parsedButNoSolid = false;

        if (!File.Exists(path))
        {
            failure = $"file not found: {path}";
            return null;
        }

        string ext = Path.GetExtension(path).ToLowerInvariant();
        bool isIges = ext is ".igs" or ".iges";
        bool isStep = ext is ".step" or ".stp";
        if (!isIges && !isStep)
        {
            failure = $"unsupported format '{ext}' (STEP/IGES only; native SolidWorks import is out of scope)";
            return null;
        }

        Shape? imported;
        try
        {
            long tPhase = Phase2ADiag.Ts();
            string? stepFailure = null;
            imported = isStep ? ReadStepShape(path, out stepFailure) : ShapeExchange.ReadIges(path);
            Phase2ADiag.Leaf(isStep ? "import.ReadStep" : "import.ReadIges", tPhase);
            if (imported is null)
            {
                failure = stepFailure ?? "reader produced no shape";
                return null;
            }

            if (imported.IsNull)
            {
                failure = "reader produced no shape";
                return null;
            }
        }
        catch (NativeEnvironmentException)
        {
            throw;
        }
        catch (Exception ex) when (IsNativeEnvironment(ex))
        {
            throw new NativeEnvironmentException(
                "the OcctSharp native runtime could not be loaded: " + ex.Message, ex);
        }
        catch (Exception ex)
        {
            // OcctSharp is exception-based for every parse failure, including junk input and
            // header-only files - never a null shape and never a native AV (unlike 7.9).
            failure = $"import threw {ex.GetType().Name}: {ex.Message}";
            return null;
        }

        // Never accept a merely valid compound of faces as a solid: exactly one positive-
        // volume solid is the acceptance criterion.
        Phase2ADiagGeometry.DescribeShape("imported", imported);
        long tCount = Phase2ADiag.Ts();
        Shape[] solids = imported.GetSubShapes(ShapeKind.Solid);
        Phase2ADiag.Leaf("import.countSolids", tCount);
        Phase2ADiag.Count("import.solids", solids.Length);

        // A part file holds one part. More than one solid is an assembly or a multi-body export;
        // picking a body would be a silent wrong part, and sewing cannot merge disjoint solids.
        if (solids.Length > 1)
        {
            failure = FormattableString.Invariant(
                $"{solids.Length} solids in the file — one part per file is expected; split the file or export a single body");
            parsedButNoSolid = true;
            imported.Dispose();
            return null;
        }

        if (solids.Length == 1)
        {
            long tVol = Phase2ADiag.Ts();
            Shape? positive = PositiveVolumeOrReversed(solids[0]);
            Phase2ADiag.Leaf("import.directVolume", tVol);
            if (positive is not null)
                return new ImportedSolid(positive, "direct-solid", imported);
        }

        long tRecover = Phase2ADiag.Ts();
        Shape? recovered = RecoverSolid(imported, out double usedTol);
        Phase2ADiag.Sub("import.RecoverSolid(total of rung leaves)", tRecover);
        if (recovered is not null)
        {
            Phase2ADiagGeometry.DescribeShape("recovered solid", recovered);
            return new ImportedSolid(recovered, FormattableString.Invariant($"sewn@{usedTol:E1}"), imported);
        }

        failure = $"no single valid solid ({solids.Length} solid(s) in import; conservative sewing recovery failed)";
        parsedButNoSolid = true;
        imported.Dispose();
        return null;
    }

    /// <summary>
    /// STEP read through <see cref="StepReadSession"/>: the session reports whether the file
    /// parsed at all (<see cref="StepReadStatus"/>) and how many roots the transfer offers,
    /// which is exactly the "not parsed" vs "parsed but empty" distinction the caller needs.
    /// </summary>
    internal static Shape? ReadStepShape(string path, out string? failure)
    {
        failure = null;
        using StepReadSession session = StepReadSession.Open(path);

        StepReadSessionInfo info = session.Info;
        Phase2ADiag.Count("import.roots", info.CandidateRootCount);
        Phase2ADiag.Note($"step: status={info.ReadStatus} roots={info.CandidateRootCount} " +
                         $"systemUnit={info.SystemLengthUnit} fileUnits={info.FileUnits}");

        if (info.ReadStatus != StepReadStatus.Done)
        {
            failure = $"STEP reader status {info.ReadStatus} (empty or unparseable content)";
            return null;
        }

        if (info.CandidateRootCount <= 0)
        {
            failure = "reader transferred 0 roots (empty or unparseable content)";
            return null;
        }

        if (info.CandidateRootCount == 1)
            return session.TransferRoot(0);

        Shape[] roots = session.TransferRoots();
        if (roots.Length == 0)
        {
            failure = "reader transferred 0 roots (empty or unparseable content)";
            return null;
        }

        return roots.Length == 1 ? roots[0] : ShapeFactory.CreateCompound(roots);
    }

    /// <summary>
    /// Conservative free-face recovery ladder: sew at increasing tolerance, require exactly
    /// one CLOSED and VALID shell, build the solid, then require a usable volume.
    /// </summary>
    private static Shape? RecoverSolid(Shape imported, out double usedTol)
    {
        usedTol = 0;
        bool diag = Phase2ADiag.Enabled;

        Shape[] faces = imported.GetSubShapes(ShapeKind.Face);
        if (faces.Length == 0)
        {
            if (diag) Phase2ADiag.Note("recover: the import carries no faces");
            return null;
        }

        foreach (double tol in SewTolerances)
        {
            string rung = diag ? FormattableString.Invariant($"recover[{tol:E0}]") : string.Empty;

            long t = Phase2ADiag.Ts();
            Shape sewed = ShapeFactory.Sew(faces, tol);
            Phase2ADiag.Leaf(rung, ".sew", t);
            if (sewed.IsNull)
            {
                if (diag) Phase2ADiag.Note(rung + ": sewed shape is null -> next rung");
                continue;
            }

            t = Phase2ADiag.Ts();
            Shape[] shells = sewed.GetSubShapes(ShapeKind.Shell);
            Phase2ADiag.Leaf(rung, ".countShells", t);
            if (shells.Length != 1)
            {
                if (diag) Phase2ADiag.Note($"{rung}: shells={shells.Length} -> next rung");
                sewed.Dispose();
                continue;
            }

            Shape shell = shells[0];
            t = Phase2ADiag.Ts();
            ShapeTopologySummary shellSummary = shell.GetTopologySummary();
            Phase2ADiag.Leaf(rung, ".shellSummary", t);
            if (!shellSummary.IsClosed || !shell.IsValid)
            {
                if (diag) Phase2ADiag.Note($"{rung}: closed={shellSummary.IsClosed} valid={shell.IsValid} -> next rung");
                sewed.Dispose();
                continue;
            }

            t = Phase2ADiag.Ts();
            Shape solid = RepairDiagnostics.SolidFromShell(shell);
            Phase2ADiag.Leaf(rung, ".makeSolid", t);
            if (solid.IsNull)
            {
                sewed.Dispose();
                continue;
            }

            t = Phase2ADiag.Ts();
            ShapeTopologySummary solidSummary = solid.GetTopologySummary();
            bool closedAndValid = solidSummary.IsClosed && solid.IsValid;
            double volume = VolumeOf(solid);
            Phase2ADiag.Leaf(rung, ".positiveVolume", t);
            if (!closedAndValid || Math.Abs(volume) <= MinimumRecoveredVolumeMm3)
            {
                if (diag) Phase2ADiag.Note($"{rung}: closed={solidSummary.IsClosed} valid={solid.IsValid} " +
                                          FormattableString.Invariant($"volume={volume:F3} -> next rung"));
                solid.Dispose();
                sewed.Dispose();
                continue;
            }

            Shape? positive = PositiveVolumeOrReversed(solid);
            if (positive is null)
            {
                sewed.Dispose();
                continue;
            }

            if (diag) Phase2ADiag.Note(rung + ": accepted");
            usedTol = tol;
            // Deliberately NOT disposing `sewed`: `solid` was built from its shell and the
            // sewn compound stays its lifetime owner. One compound per import is bounded.
            return positive;
        }

        return null;
    }

    /// <summary>
    /// Keeps the solid or returns an orientation-reversed copy with a positive volume (sewn
    /// solids can come out inverted). Returns null when neither orientation has volume.
    /// The input is never disposed here - its root owns it.
    /// </summary>
    private static Shape? PositiveVolumeOrReversed(Shape solid)
    {
        double volume = VolumeOf(solid);
        if (double.IsFinite(volume) && volume > 0) return solid;

        Shape reversed = solid.Reversed();
        double flipped = VolumeOf(reversed);
        if (double.IsFinite(flipped) && flipped > 0) return reversed;

        reversed.Dispose();
        return null;
    }

    internal static double VolumeOf(Shape solid) =>
        solid.InspectProperties(InspectionPropertyKind.Volume).Mass;

    internal static int CountKind(Shape shape, ShapeKind kind) => shape.CountSubShapes(kind);

    /// <summary>True when the exception chain proves the native CAD runtime is missing (an
    /// environment failure), rather than being a geometry verdict.</summary>
    internal static bool IsNativeEnvironment(Exception ex)
    {
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            if (e is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException
                or TypeInitializationException)
                return true;
        }

        return false;
    }
}
