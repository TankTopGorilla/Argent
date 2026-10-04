using Occt;

namespace TPNA_V2.Geometry.Cad;

/// <summary>A single recovered solid plus how it was obtained (review evidence).</summary>
public sealed class ImportedSolid
{
    public TopoDS_Shape Shape { get; }
    public string Recovery { get; }

    internal ImportedSolid(TopoDS_Shape shape, string recovery)
    {
        Shape = shape;
        Recovery = recovery;
    }
}

/// <summary>
/// STEP/IGES import and conservative solid recovery. Ported from the validated
/// Phase-0/0.1 pipeline only where suitable for product code (spike evidence code is not
/// copied wholesale): the reader sequence (Spike.cs ImportReport), the sewing recovery
/// ladder (Spike.GeomRec RecoverSolid, 26/26 fixtures recovered), and the occurrence-based
/// free-edge closure test (Spike.Iges FreeEdgeCount). Narrow on purpose: no export, no
/// benchmarking, no file dialogs. Native-loader detail stays here — out of Domain.
/// </summary>
public static class CadImporter
{
    /// <summary>
    /// Imports one STEP/IGES file to exactly one valid solid, or returns null with a
    /// failure reason. <paramref name="parsedButNoSolid"/> distinguishes an environment/
    /// parse failure (false — LoadFailed) from content that parsed but could not be
    /// recovered to exactly one valid solid (true — NotSingleSolid; a geometry verdict).
    /// Throws <see cref="NativeEnvironmentException"/> when the native CAD runtime
    /// cannot load — that is an environment failure, never a geometry verdict.
    /// </summary>
    public static ImportedSolid? TryImport(string path, out string failure, out bool parsedButNoSolid)
    {
        NativeLoader.Configure();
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

        TopoDS_Shape imported;
        try
        {
            XSControl_Reader reader = isIges ? new IGESControl_Reader() : new STEPControl_Reader();
            reader.ReadFile(path);
            int roots = reader.TransferRoots();
            // Occt.NET pitfall (verified): OneShape() throws NRE when TransferRoots()
            // returned 0, and the IGES reader reports RetDone on garbage files — empty
            // results are always treated as failure.
            if (roots <= 0)
            {
                failure = "reader transferred 0 roots (empty or unparseable content)";
                return null;
            }

            imported = reader.OneShape();
            if (imported is null || imported.IsNull)
            {
                failure = "reader produced no shape";
                return null;
            }
        }
        catch (Exception ex)
        {
            failure = $"import threw {ex.GetType().Name}: {ex.Message}";
            return null;
        }

        // Never accept a merely valid compound of faces as a solid: exactly one positive-
        // volume solid is the acceptance criterion.
        int solids = CountKind(imported, TopAbs_ShapeEnum.TopAbs_SOLID);
        if (solids == 1)
        {
            var solid = FirstOf(imported, TopAbs_ShapeEnum.TopAbs_SOLID);
            if (PositiveVolumeOrFlipped(solid))
                return new ImportedSolid(solid, "direct-solid");
        }

        var recovered = RecoverSolid(imported, out double usedTol);
        if (recovered is not null)
            return new ImportedSolid(recovered, FormattableString.Invariant($"sewn@{usedTol:E1}"));

        failure = $"no single valid solid ({solids} solid(s) in import; conservative sewing recovery failed)";
        parsedButNoSolid = true;
        GC.KeepAlive(imported);
        return null;
    }

    /// <summary>
    /// Conservative free-face recovery ladder (validated 26/26 on the approved fixtures):
    /// sew at increasing tolerance, require exactly one shell with zero free edges, build
    /// the solid, require positive volume (sewn solids can come out inverted).
    /// </summary>
    private static TopoDS_Shape? RecoverSolid(TopoDS_Shape imported, out double usedTol)
    {
        usedTol = 0;
        foreach (double tol in new[] { 1e-6, 1e-5, 1e-4, 1e-3 })
        {
            var sewing = new BRepBuilderAPI_Sewing(tol);
            sewing.Add(imported);
            sewing.Perform();
            var res = sewing.SewedShape;
            if (res.IsNull) continue;
            int nShells = CountKind(res, TopAbs_ShapeEnum.TopAbs_SHELL);
            if (nShells != 1) continue;
            var shell = FirstOf(res, TopAbs_ShapeEnum.TopAbs_SHELL);
            if (shell is null) continue;
            if (FreeEdgeCount(shell) != 0) continue;
            var mk = new BRepBuilderAPI_MakeSolid((TopoDS_Shell)shell);
            var solid = mk.Solid;
            if (solid.IsNull) continue;
            if (!PositiveVolumeOrFlipped(solid)) continue;
            usedTol = tol;
            return solid;
        }

        return null;
    }

    private static bool PositiveVolumeOrFlipped(TopoDS_Shape solid)
    {
        var props = new GProp_GProps();
        BRepGProp.VolumeProperties(solid, out props, true);
        if (props.Mass < 0)
        {
            solid.Reverse();
            BRepGProp.VolumeProperties(solid, out props, true);
        }

        return props.Mass > 0;
    }

    /// <summary>
    /// Counts edges that appear fewer than twice across the shell's faces — genuine gaps.
    /// Occurrence-based (a cylinder seam edge appears twice in its own face and is NOT
    /// free); independent of the unreliable TopoDS Closed flag on sewn shells.
    /// </summary>
    internal static int FreeEdgeCount(TopoDS_Shape shell)
    {
        var edges = new List<TopoDS_Shape>();
        var exE = new TopExp_Explorer(shell, TopAbs_ShapeEnum.TopAbs_EDGE);
        while (exE.More)
        {
            var e = exE.Current;
            if (!edges.Any(x => x.IsPartner(e))) edges.Add(e);
            exE.Next();
        }

        int free = 0;
        foreach (var e in edges)
        {
            int occurrences = 0;
            var exF = new TopExp_Explorer(shell, TopAbs_ShapeEnum.TopAbs_FACE);
            while (exF.More)
            {
                var exFE = new TopExp_Explorer(exF.Current, TopAbs_ShapeEnum.TopAbs_EDGE);
                while (exFE.More)
                {
                    if (exFE.Current.IsPartner(e)) occurrences++;
                    exFE.Next();
                }

                if (occurrences >= 2) break;
                exF.Next();
            }

            if (occurrences < 2) free++;
        }

        return free;
    }

    internal static int CountKind(TopoDS_Shape shape, TopAbs_ShapeEnum kind)
    {
        int n = 0;
        var ex = new TopExp_Explorer(shape, kind);
        while (ex.More)
        {
            n++;
            ex.Next(); // unconditional — a skipped Next() is an infinite native loop
        }

        return n;
    }

    internal static TopoDS_Shape? FirstOf(TopoDS_Shape shape, TopAbs_ShapeEnum kind)
    {
        var ex = new TopExp_Explorer(shape, kind);
        return ex.More ? ex.Current : null;
    }
}
