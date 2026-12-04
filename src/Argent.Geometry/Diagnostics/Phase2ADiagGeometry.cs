using OcctSharp;
using Argent.Geometry.Cad;

namespace Argent.Geometry.Diagnostics;

/// <summary>
/// PHASE 2A DIAGNOSIS ONLY. Occt-touching diagnostic helpers, kept out of
/// <see cref="Phase2ADiag"/> so the worker's Main/Run path never references a native CAD
/// type. Everything here is a no-op unless <c>ARGENT_PHASE2A_DIAG=1</c>; its own cost is
/// recorded under the "diag." leaf so it can be excluded from the measured workload.
/// </summary>
internal static class Phase2ADiagGeometry
{
    /// <summary>Topology counts and a face-surface-kind histogram (bounded note lines).</summary>
    public static void DescribeShape(string label, Shape? shape)
    {
        if (!Phase2ADiag.Enabled || shape is null) return;
        long t = Phase2ADiag.Ts();
        try
        {
            ShapeTopologySummary summary = shape.GetTopologySummary();
            TopologyCounts unique = summary.UniqueCounts;
            TopologyCounts occurring = summary.OccurrenceCounts;
            Phase2ADiag.Note($"topology[{label}]: compounds={unique.CompoundCount} solids={unique.SolidCount} " +
                             $"shells={unique.ShellCount} faces={unique.FaceCount} " +
                             $"edgeOccurrences={occurring.EdgeCount} vertexOccurrences={occurring.VertexCount} " +
                             $"closed={summary.IsClosed} valid={summary.IsValid}");
            Phase2ADiag.Note($"surfaces[{label}]: {SurfaceKinds(shape)}");
        }
        catch (Exception ex)
        {
            Phase2ADiag.Note($"describe[{label}] failed: {ex.GetType().Name}: {ex.Message}");
        }

        Phase2ADiag.Leaf("diag.describeShape(instrumentation-only)", t);
    }

    /// <summary>
    /// Face-surface histogram straight from the face's own surface snapshot - the wrapper
    /// names the surface type itself, so no DownCast-by-reflection is needed (the 7.9
    /// version had to probe every Geom_* subclass).
    /// </summary>
    private static string SurfaceKinds(Shape shape)
    {
        var histogram = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (Shape face in shape.GetFaces())
        {
            string kind;
            try
            {
                kind = face.GetFaceSurfaceSnapshot().SurfaceType.ToString();
            }
            catch (Exception)
            {
                kind = "error";
            }

            histogram[kind] = histogram.GetValueOrDefault(kind) + 1;
        }

        return string.Join(' ', histogram.Select(kv => $"{kv.Key}={kv.Value}"));
    }
}
