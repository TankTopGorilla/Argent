using System.Reflection;
using Occt;
using TPNA_V2.Geometry.Cad;

namespace TPNA_V2.Geometry.Diagnostics;

/// <summary>
/// PHASE 2A DIAGNOSIS ONLY. Occt-touching diagnostic helpers, kept out of
/// <see cref="Phase2ADiag"/> so the worker's Main/Run path never references Occt types
/// before <c>NativeLoader.Configure()</c> (same JIT-order rule as PartRecognizer).
/// Everything here is a no-op unless <c>TPNA_PHASE2A_DIAG=1</c>; its own cost is recorded
/// under the "diag." leaf so it can be excluded from the measured workload.
/// </summary>
internal static class Phase2ADiagGeometry
{
    private static readonly string[] SurfaceClasses =
    {
        "Geom_Plane", "Geom_CylindricalSurface", "Geom_ConicalSurface", "Geom_SphericalSurface",
        "Geom_ToroidalSurface", "Geom_SurfaceOfRevolution", "Geom_SurfaceOfLinearExtrusion",
        "Geom_BezierSurface", "Geom_BSplineSurface", "Geom_RectangularTrimmedSurface",
    };

    /// <summary>Topology counts and a face-surface-kind histogram (bounded note lines).</summary>
    public static void DescribeShape(string label, TopoDS_Shape? shape)
    {
        if (!Phase2ADiag.Enabled || shape is null) return;
        long t = Phase2ADiag.Ts();
        try
        {
            int compounds = CadImporter.CountKind(shape, TopAbs_ShapeEnum.TopAbs_COMPOUND);
            int solids = CadImporter.CountKind(shape, TopAbs_ShapeEnum.TopAbs_SOLID);
            int shells = CadImporter.CountKind(shape, TopAbs_ShapeEnum.TopAbs_SHELL);
            int faces = CadImporter.CountKind(shape, TopAbs_ShapeEnum.TopAbs_FACE);
            int edges = CadImporter.CountKind(shape, TopAbs_ShapeEnum.TopAbs_EDGE);
            int vertices = CadImporter.CountKind(shape, TopAbs_ShapeEnum.TopAbs_VERTEX);
            Phase2ADiag.Note($"topology[{label}]: compounds={compounds} solids={solids} shells={shells} " +
                             $"faces={faces} edgeOccurrences={edges} vertexOccurrences={vertices}");
            Phase2ADiag.Note($"surfaces[{label}]: {SurfaceKinds(shape)}");
        }
        catch (Exception ex)
        {
            Phase2ADiag.Note($"describe[{label}] failed: {ex.GetType().Name}: {ex.Message}");
        }

        Phase2ADiag.Leaf("diag.describeShape(instrumentation-only)", t);
    }

    private static string SurfaceKinds(TopoDS_Shape shape)
    {
        // Occt.NET returns base-typed managed surface objects, so subclass identity needs the
        // per-class DownCast(IntPtr) (same API the planarity test uses for Geom_Plane). The
        // other classes are probed by reflection so that an absent wrapper class cannot break
        // the build or the run - it only reduces what this note can say.
        Assembly asm = typeof(Geom_Plane).Assembly;
        var casts = new List<(string Name, MethodInfo? Cast, PropertyInfo? IsNull)>();
        foreach (string name in SurfaceClasses)
        {
            Type? type = asm.GetType("Occt." + name);
            MethodInfo? cast = type?.GetMethod("DownCast", BindingFlags.Public | BindingFlags.Static,
                null, new[] { typeof(IntPtr) }, null);
            casts.Add((name, cast, type?.GetProperty("IsNULL")));
        }

        var histogram = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var ex = new TopExp_Explorer(shape, TopAbs_ShapeEnum.TopAbs_FACE);
        while (ex.More)
        {
            string kind = "other";
            try
            {
                var surf = BRep_Tool.Surface((TopoDS_Face)ex.Current);
                if (surf is null)
                {
                    kind = "null";
                }
                else
                {
                    foreach (var c in casts)
                    {
                        if (c.Cast is null) continue;
                        try
                        {
                            object? o = c.Cast.Invoke(null, new object[] { surf.NativeInstancePtr });
                            bool isNull = o is null || (c.IsNull is not null && c.IsNull.GetValue(o) is bool b && b);
                            if (!isNull)
                            {
                                kind = c.Name;
                                break;
                            }
                        }
                        catch (Exception)
                        {
                            // this class's DownCast is unusable for this face - try the next
                        }
                    }
                }
            }
            catch (Exception)
            {
                kind = "error";
            }

            histogram[kind] = histogram.GetValueOrDefault(kind) + 1;
            ex.Next(); // unconditional
        }

        return string.Join(' ', histogram.Select(kv => $"{kv.Key}={kv.Value}"));
    }
}
