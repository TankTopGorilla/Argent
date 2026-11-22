using OcctSharp;
using TPNA_V2.Geometry.Cad;
using TPNA_V2.Geometry.Recognition;
using TPNA_V2.Recognition.Isolation.Export;

namespace TPNA_V2.Geometry.Export;

/// <summary>
/// Tessellates ONE SOURCE part — a file that has not been placed on any stock — into the desktop's
/// display mesh. This is the only tessellation path in the product that does not start from an
/// <see cref="ExportPartOutcome"/>, because the import dialog has to draw a part before a nest exists.
///
/// <para><b>Why it does not reuse <see cref="PartExporter"/>'s framing.</b> That framing needs a
/// measured <c>SectionObservation.ProfileAngleDeg</c> to orient the section, and for a channel or an
/// angle that angle only exists after the contour reader has cut the solid (~116 ms measured) or the
/// 360-ray classifier has scanned it. Making a preview depend on recognition would refuse to draw a
/// part whose geometry is perfectly meshable — the U fixture's IGES twins are exactly that case — and
/// preview's job is "draw this file", not "bless this part". So the orientation here comes from the
/// axis alone, and the roll is settled from the mesh itself.</para>
///
/// <para><b>Frame: the PART frame, not a stock frame.</b> See <see cref="PreviewMeshFormat.PartFrame"/>.
/// The part axis maps to <c>+X</c>, the THIN cross-section extent maps to <c>+Z</c> (wide face
/// horizontal, the product's own placement rule), and the body is translated so it spans
/// <c>-length/2 .. +length/2</c> with <c>Y = Z = 0</c> at its centre. There is no stock, no station, no
/// start clearance and no remnant in these numbers, and a view that drew a capacity track from them
/// would describe a bar that does not exist.</para>
///
/// <para><b>Fail-closed.</b> A part that cannot be meshed returns a NAMED reason and no body. An empty
/// mesh is never produced: an operator shown a blank panel reads it as "this part is fine", which is
/// the one impression a preview must never create.</para>
/// </summary>
public static class PartPreviewMesher
{
    /// <summary>
    /// Linear deflection of the display mesh, mm. Deliberately the SAME constants the export preview
    /// uses (<see cref="PartExporter.PreviewDeflectionMm"/>): a part must not look one way in the
    /// import dialog and another way after it is nested, and one pair of numbers is one thing to tune.
    /// </summary>
    public const double DeflectionMm = PartExporter.PreviewDeflectionMm;

    /// <summary>Angular deflection of the display mesh, radians. See <see cref="DeflectionMm"/>.</summary>
    public const double AngularDeflectionRad = PartExporter.PreviewAngularDeflectionRad;

    /// <summary>
    /// One preview attempt: <see cref="Body"/> exactly when <see cref="Failure"/> is null, plus the
    /// measured axial length the body actually spans (0 when nothing was measured).
    /// </summary>
    public sealed record Result(PreviewBodyMesh? Body, double MeasuredLengthMm, string? Failure)
    {
        /// <summary>True exactly when there is geometry to draw.</summary>
        public bool IsAvailable => Body is not null && Failure is null;

        /// <summary>A named refusal; never an empty body dressed up as a successful preview.</summary>
        public static Result Refused(string reason, double measuredLengthMm = 0) =>
            new(null, measuredLengthMm, reason);
    }

    /// <summary>
    /// Imports <paramref name="sourcePath"/>, orients it into the part frame and tessellates it.
    ///
    /// <para>A <see cref="NativeEnvironmentException"/> is never folded into a refusal: the machine
    /// failing to load CAD says nothing about this part, and the caller reports it as its own kind of
    /// failure.</para>
    /// </summary>
    /// <param name="sourcePath">Absolute path to one STEP/IGES part file.</param>
    /// <param name="partId">Identity to stamp on the body (the file stem at the call site).</param>
    public static Result Mesh(string sourcePath, string partId)
    {
        ArgumentNullException.ThrowIfNull(sourcePath);
        ArgumentNullException.ThrowIfNull(partId);

        ImportedSolid? solid = CadImporter.TryImport(sourcePath, out string importFailure, out bool parsedButNoSolid);
        if (solid is null)
        {
            return Result.Refused("import failed: " + importFailure +
                                  (parsedButNoSolid ? " (parsed but no single solid)" : string.Empty));
        }

        using (solid)
        {
            Shape shape = solid.Shape;

            var axis = SolidMeasurement.DetectAxis(shape, out double axisWeight);
            var (tMin, tMax) = SolidMeasurement.Stations(shape, axis);
            double span = tMax - tMin;
            if (!double.IsFinite(span) || span <= 0)
            {
                return Result.Refused(FormattableString.Invariant(
                    $"measured axial extent is not positive/finite ({span:R} mm along ({axis.X:F5},{axis.Y:F5},{axis.Z:F5}), vote weight {axisWeight:E2}); there is no long direction to orient the preview by"));
            }

            var (u, v) = SolidMeasurement.SectionBasis(axis);

            MeshSnapshot snapshot;
            try
            {
                snapshot = shape.CreateMesh(DeflectionMm, AngularDeflectionRad);
            }
            catch (NativeEnvironmentException)
            {
                throw; // a statement about the machine, never about this part
            }
            catch (Exception ex)
            {
                return Result.Refused(
                    $"display mesh failed: {ex.GetType().Name}: {ex.Message}", span);
            }

            if (snapshot.TriangleCount <= 0 || snapshot.Vertices.Count == 0)
            {
                return Result.Refused(
                    $"tessellation produced no triangles ({snapshot.Vertices.Count} vertices)", span);
            }

            var vertices = new double[snapshot.Vertices.Count * 3];
            for (int i = 0; i < snapshot.Vertices.Count; i++)
            {
                MeshVertex vertex = snapshot.Vertices[i];
                vertices[(i * 3) + 0] = vertex.X;
                vertices[(i * 3) + 1] = vertex.Y;
                vertices[(i * 3) + 2] = vertex.Z;
            }

            var indices = new int[snapshot.Indices.Count];
            for (int i = 0; i < indices.Length; i++)
            {
                indices[i] = snapshot.Indices[i];
            }

            double[] framed = ToPartFrame(vertices, axis, u, v);

            var (minX, maxX) = AxisExtent(framed, 0);
            double meshedLength = maxX - minX;
            if (!double.IsFinite(meshedLength) || meshedLength <= 0)
            {
                return Result.Refused(FormattableString.Invariant(
                    $"the display mesh has no axial extent ({meshedLength:R} mm), so the part frame cannot be built"), span);
            }

            var body = new PreviewBodyMesh(
                InstanceId: partId,
                PartId: partId,
                ColourKey: PreviewPalette.ColourKeyFor(partId),
                StartMm: minX,
                LengthMm: meshedLength,
                Vertices: framed,
                Indices: indices);

            return new Result(body, span, null);
        }
    }

    /// <summary>
    /// Maps a flat <c>x,y,z</c> triplet list from whatever frame the CAD file was authored in into the
    /// PART frame: the part axis becomes <c>+X</c>, the THIN cross-section extent becomes <c>+Z</c>,
    /// and the body is centred on the origin.
    ///
    /// <para><b>Why the vertices and not the solid.</b> A rigid rotation is exact either way, but
    /// doing it here means ONE <c>CreateMesh</c> and no <c>ShapeTransform</c> axis-angle
    /// decomposition to get wrong — the failure mode <see cref="PartExporter"/> carries a
    /// <c>TransformMatchesFrame</c> post-check for. Deflection is a length, so meshing before rotating
    /// gives the same triangles a rotated solid would.</para>
    ///
    /// <para><b>The roll is decided from the mesh, not from a section.</b> The rows
    /// <c>(axis, u, v)</c> are an orthonormal right-handed triple, so they are already a rotation; but
    /// <c>v</c> is whatever <see cref="SolidMeasurement.SectionBasis"/> happened to pick, which would
    /// let the same part read web-down in one file and web-up in the next. Comparing the two
    /// cross-section extents and rotating 90 degrees about X when the THIN one is on Y pins the
    /// product's own placement rule — <see cref="StockFrameBuilder"/>'s remarks: <i>the wide face
    /// points up/down, i.e. the THIN dimension is vertical</i> — without needing a profile angle. That
    /// matters because the dialog's preview must sit the same way round as the bar view a nested part
    /// appears in; a preview rolled 90 degrees from the deliverable would be a picture that disagrees
    /// with the export. For a square or round section the two extents are equal, so the test is a
    /// no-op and the roll stays whatever the file's own basis was.</para>
    /// </summary>
    /// <param name="vertices">Flat <c>x,y,z</c> triplets, in the authored frame. Not modified.</param>
    /// <param name="axis">Unit part axis, from <see cref="SolidMeasurement.DetectAxis"/>.</param>
    /// <param name="u">First section basis vector, unit and perpendicular to <paramref name="axis"/>.</param>
    /// <param name="v">Second section basis vector; <c>axis x u</c>.</param>
    public static double[] ToPartFrame(
        double[] vertices,
        (double X, double Y, double Z) axis,
        (double X, double Y, double Z) u,
        (double X, double Y, double Z) v)
    {
        ArgumentNullException.ThrowIfNull(vertices);
        if (vertices.Length % 3 != 0)
            throw new ArgumentException("Vertex coordinates must be x,y,z triplets.", nameof(vertices));

        var rotated = new double[vertices.Length];
        for (int i = 0; i < vertices.Length; i += 3)
        {
            double x = vertices[i], y = vertices[i + 1], z = vertices[i + 2];
            // Rows (axis, u, v) applied as dot products: p' components are the projections.
            rotated[i] = (axis.X * x) + (axis.Y * y) + (axis.Z * z);
            rotated[i + 1] = (u.X * x) + (u.Y * y) + (u.Z * z);
            rotated[i + 2] = (v.X * x) + (v.Y * y) + (v.Z * z);
        }

        var (minY, maxY) = AxisExtent(rotated, 1);
        var (minZ, maxZ) = AxisExtent(rotated, 2);

        // The THIN cross-section extent goes to Z (wide face horizontal), matching
        // StockFrameBuilder. (x, y, z) -> (x, -z, y) is a +90 degree rotation about X: determinant
        // +1, so the frame stays right-handed and the mesh is not mirrored.
        if ((maxY - minY) < (maxZ - minZ))
        {
            for (int i = 0; i < rotated.Length; i += 3)
            {
                double y = rotated[i + 1];
                rotated[i + 1] = -rotated[i + 2];
                rotated[i + 2] = y;
            }

            // The swap moved every point, so both extents must be re-measured rather than mapped.
            (minY, maxY) = AxisExtent(rotated, 1);
            (minZ, maxZ) = AxisExtent(rotated, 2);
        }

        var (minX, maxX) = AxisExtent(rotated, 0);

        // Centre on the origin: X on its own midpoint, Y and Z on theirs. A part authored tens of
        // metres from the CAD origin then needs no special camera handling downstream.
        double dx = -(minX + maxX) / 2;
        double dy = -(minY + maxY) / 2;
        double dz = -(minZ + maxZ) / 2;
        for (int i = 0; i < rotated.Length; i += 3)
        {
            rotated[i] += dx;
            rotated[i + 1] += dy;
            rotated[i + 2] += dz;
        }

        return rotated;
    }

    /// <summary>Min/max of one coordinate of a flat <c>x,y,z</c> triplet list.</summary>
    internal static (double Min, double Max) AxisExtent(double[] vertices, int component)
    {
        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        for (int i = component; i < vertices.Length; i += 3)
        {
            min = Math.Min(min, vertices[i]);
            max = Math.Max(max, vertices[i]);
        }

        return (min, max);
    }
}
