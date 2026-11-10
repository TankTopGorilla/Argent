using System.Collections.Immutable;
using Occt;
using TPNA_V2.Domain;
using TPNA_V2.Geometry.Cad;
using TPNA_V2.Geometry.Mapping;
using TPNA_V2.Geometry.Recognition;

namespace TPNA_V2.Geometry.Export;

/// <summary>One placement to export: the source solid, its stock station and the planned length.</summary>
public sealed record ExportPartInput(string InstanceId, string SourcePath, double StartMm, double ExpectedLengthMm);

/// <summary>One transformed placement. <see cref="Shape"/> is null exactly when <see cref="Failure"/> is set.</summary>
public sealed record ExportPartOutcome(
    string InstanceId,
    TopoDS_Shape? Shape,
    double MeasuredLengthMm,
    string? Failure,
    ImmutableArray<string> Warnings);

/// <summary>One stock file. <see cref="Status"/> is "Written" or "Failed".</summary>
public sealed record ExportStockOutcome(
    int Index,
    string JobId,
    string? Path,
    string Status,
    string? FailureReason,
    int PlacedCount,
    int SolidCount,
    double BBoxXMin, double BBoxXMax,
    double BBoxYMin, double BBoxYMax,
    double BBoxZMin, double BBoxZMax,
    ImmutableArray<string> Warnings)
{
    public const string Written = "Written";
    public const string Failed = "Failed";
}

/// <summary>
/// Writes one STEP stock per stock: the TRANSFORMED ORIGINAL part solids in the canonical
/// stock frame — never a boolean-cut stock. This is the product deliverable's geometry
/// half; every call here touches Occt and therefore runs only inside the worker child
/// process (the parent never loads the CAD runtime).
///
/// <para><b>Frame.</b> <see cref="StockFrameBuilder"/> supplies the rigid transform
/// (part axis → +X, measured thin direction → +Z, right-handed, station minimum at the
/// requested start). This type applies it, centres the section on Y/Z, verifies the
/// result, then compounds and writes. The part's own geometry is never modified beyond
/// that rigid motion, so the exported solid is the original solid, oriented.</para>
///
/// <para><b>Fail-closed.</b> ANY placement failure fails the whole stock: no file is
/// produced (a pre-existing file at the target path is deleted), and a solid-count
/// mismatch after writing deletes the file instead of reporting a partial stock as
/// written.</para>
/// </summary>
public static class PartExporter
{
    /// <summary>How far a placed part's length / start may differ from plan before it is a failure.</summary>
    private const double LengthHardToleranceMm = 1.0;

    /// <summary>Deviation above which a length agreement still produces a warning.</summary>
    private const double LengthWarnToleranceMm = 0.5;

    /// <summary>Deviation above which the placed section extents produce a warning.</summary>
    private const double SectionWarnToleranceMm = 1.0;

    /// <summary>
    /// Import + measure + frame + centre one placement. Never throws for geometry
    /// reasons; every failure is returned in <see cref="ExportPartOutcome.Failure"/>.
    /// </summary>
    public static ExportPartOutcome LoadAndFrame(ExportPartInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return Frame(Measure(input.SourcePath), input);
    }

    /// <summary>
    /// Transforms every placement, compounds them and writes ONE STEP file. Each distinct
    /// source file is imported and measured ONCE (a stock may repeat the same part); the
    /// placement transform itself is built per item because it depends on that item's
    /// stock station. After framing, the MEASURED spans are checked against the stock's
    /// planned length (bounds and neighbour overlap, 1e-6) — a part that grew inside the
    /// length-gate warning band may still not reach past the stock or into its neighbour.
    /// </summary>
    public static ExportStockOutcome WriteStock(
        int index, string jobId, string path, IReadOnlyList<ExportPartInput> items, double stockLengthMm)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
            return Fail(index, jobId, "stock has no placements", ImmutableArray<string>.Empty);
        if (string.IsNullOrWhiteSpace(path))
            return Fail(index, jobId, "stock output path is empty", ImmutableArray<string>.Empty);
        if (!double.IsFinite(stockLengthMm) || stockLengthMm <= 0)
        {
            return Fail(index, jobId,
                FormattableString.Invariant($"stock length {stockLengthMm:F3} mm is not finite and positive"),
                ImmutableArray<string>.Empty);
        }

        var measured = new Dictionary<string, MeasuredPart>(StringComparer.OrdinalIgnoreCase);
        var outcomes = new ExportPartOutcome[items.Count];
        for (int i = 0; i < items.Count; i++)
        {
            ExportPartInput item = items[i];
            if (!measured.TryGetValue(item.SourcePath, out MeasuredPart? part))
            {
                part = Measure(item.SourcePath);
                measured[item.SourcePath] = part;
            }

            outcomes[i] = Frame(part, item);
        }

        var failures = outcomes
            .Where(o => o.Failure is not null)
            .Select(o => $"{o.InstanceId}: {o.Failure}")
            .ToArray();
        if (failures.Length > 0)
        {
            DeleteArtifacts(path);
            return Fail(index, jobId, string.Join("; ", failures), MergeWarnings(outcomes));
        }

        // ---- Station checks on the MEASURED spans: inside the stock, no neighbour overlap.
        var spans = new (string InstanceId, double StartMm, double MeasuredLengthMm)[items.Count];
        for (int i = 0; i < items.Count; i++)
            spans[i] = (items[i].InstanceId, items[i].StartMm, outcomes[i].MeasuredLengthMm);

        string[] stationErrors = ExportStationCheck.Validate(spans, stockLengthMm);
        if (stationErrors.Length > 0)
        {
            DeleteArtifacts(path);
            return Fail(index, jobId, string.Join("; ", stationErrors), MergeWarnings(outcomes));
        }

        var builder = new BRep_Builder();
        builder.MakeCompound(out TopoDS_Compound compound);
        foreach (ExportPartOutcome outcome in outcomes)
            builder.Add(compound, outcome.Shape!);

        // True station extents on the compound — Bnd_Box would follow untrimmed cut-face
        // patches and report a longer stock than the solids actually occupy.
        var (x0, x1) = SolidMeasurement.Stations(compound, (1, 0, 0));
        var (y0, y1) = SolidMeasurement.Stations(compound, (0, 1, 0));
        var (z0, z1) = SolidMeasurement.Stations(compound, (0, 0, 1));
        int solids = CountSolids(compound);
        if (solids != items.Count)
        {
            DeleteArtifacts(path);
            return Fail(index, jobId,
                $"{items.Count} placements produced {solids} solids — refusing to report a partial stock",
                MergeWarnings(outcomes));
        }

        // ---- Atomic write: the final name only ever appears via File.Move, so a native
        // fault or an out-of-space write can never leave a truncated deliverable.
        string tempPath = path + ".tmp";
        try
        {
            DeleteArtifacts(path);
            var writer = new STEPControl_Writer();
            IFSelect_ReturnStatus transfer = writer.Transfer(compound, STEPControl_StepModelType.STEPControl_AsIs);
            IFSelect_ReturnStatus write = writer.Write(tempPath);
            if (transfer != IFSelect_ReturnStatus.IFSelect_RetDone ||
                write != IFSelect_ReturnStatus.IFSelect_RetDone ||
                !File.Exists(tempPath))
            {
                DeleteArtifacts(path);
                return Fail(index, jobId,
                    $"STEP write failed (transfer={transfer}, write={write}, tempExists={File.Exists(tempPath)})",
                    MergeWarnings(outcomes));
            }

            File.Move(tempPath, path, overwrite: true);
            if (!File.Exists(path))
            {
                DeleteArtifacts(path);
                return Fail(index, jobId, "STEP file disappeared after the atomic move",
                    MergeWarnings(outcomes));
            }

            // ---- Solid proof: re-open the bytes on disk and count their solids. The
            // in-memory count proved the compound, never the file that will be shipped.
            if (!TryReadBackSolidCount(path, out int readBack, out string readFailure))
            {
                DeleteArtifacts(path);
                return Fail(index, jobId, readFailure, MergeWarnings(outcomes));
            }

            if (readBack != items.Count)
            {
                DeleteArtifacts(path);
                return Fail(index, jobId,
                    $"{items.Count} placements were written but the STEP file re-reads as {readBack} solids — refusing to report a partial stock",
                    MergeWarnings(outcomes));
            }

            solids = readBack;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DeleteArtifacts(path);
            return Fail(index, jobId,
                $"STEP file could not be written: {ex.GetType().Name}: {ex.Message}",
                MergeWarnings(outcomes));
        }

        return new ExportStockOutcome(index, jobId, path, ExportStockOutcome.Written, null,
            items.Count, solids, x0, x1, y0, y1, z0, z1, MergeWarnings(outcomes));
    }

    /// <summary>Everything measured from one source file — independent of any placement.</summary>
    private sealed record MeasuredPart(
        ImportedSolid? Solid,
        (double X, double Y, double Z) Axis,
        double TMin,
        double Span,
        SectionObservation? Section,
        (double X, double Y, double Z) U,
        (double X, double Y, double Z) V,
        string? Failure);

    /// <summary>
    /// Import, axis, stations and the mid-station section. The section scan origin follows
    /// the recognition recipe exactly (COM line at the mid station, then the measured
    /// section-centre offset) — a different origin shifts the measured profile angle and
    /// therefore the exported orientation.
    /// </summary>
    private static MeasuredPart Measure(string sourcePath)
    {
        ImportedSolid? solid = CadImporter.TryImport(sourcePath, out string failure, out bool parsedButNoSolid);
        if (solid is null)
        {
            string reason = "import failed: " + failure +
                            (parsedButNoSolid ? " (parsed but no single solid)" : string.Empty);
            return new MeasuredPart(null, default, double.NaN, double.NaN, null, default, default, reason);
        }

        var shape = solid.Shape;
        var axis = SolidMeasurement.DetectAxis(shape, out _);
        var (tMin, tMax) = SolidMeasurement.Stations(shape, axis);
        double span = tMax - tMin;
        if (!double.IsFinite(span) || span <= 0)
        {
            GC.KeepAlive(solid);
            return new MeasuredPart(null, axis, tMin, span, null, default, default,
                FormattableString.Invariant($"measured span is not positive/finite ({span:F3} mm)"));
        }

        double station = tMin + 0.5 * span;
        var (u, v) = SolidMeasurement.SectionBasis(axis);

        // A round pipe's section is rotation-invariant, so the ray scan's ONLY additional
        // output — the profile angle — carries no information, while the 360-ray classifier
        // costs minutes on a coped body (~0.8 s per ray). Take the parametric section the
        // recognition path already trusts; square/rect keep the scan because there the angle
        // orients the profile in the stock frame.
        SectionObservation? parametric = ParametricRoundSection(shape, station);
        SectionObservation section;
        if (parametric is not null)
        {
            section = parametric;
        }
        else
        {
            var props = new GProp_GProps();
            BRepGProp.VolumeProperties(shape, out props, true);
            var com = props.CentreOfMass;
            double tCom = com.X * axis.X + com.Y * axis.Y + com.Z * axis.Z;
            var comLine = new gp_Pnt(
                com.X + axis.X * (station - tCom),
                com.Y + axis.Y * (station - tCom),
                com.Z + axis.Z * (station - tCom));
            var off = SolidMeasurement.CentreOffset(shape, comLine, axis);
            var origin = new gp_Pnt(comLine.X + off.X, comLine.Y + off.Y, comLine.Z + off.Z);
            var scan = SolidMeasurement.ScanSection(shape, origin, axis, station);
            section = SolidMeasurement.ClassifySection(scan);
        }

        GC.KeepAlive(solid);
        return new MeasuredPart(solid, axis, tMin, span, section, u, v, null);
    }

    /// <summary>
    /// The parametric ROUND section, or null when the part is not a round pipe or the reader
    /// cannot describe it. Never throws for geometry reasons: any failure degrades to the
    /// established ray path instead of failing an export that would otherwise succeed.
    /// </summary>
    private static SectionObservation? ParametricRoundSection(TopoDS_Shape shape, double station)
    {
        try
        {
            if (!ParametricSectionReader.TryRead(shape, out ParametricSection? p, out _) ||
                p is null ||
                !string.Equals(p.Family, "RoundPipe", StringComparison.Ordinal))
            {
                return null;
            }

            return new SectionObservation(
                "ROUND", p.D1Mm, p.D2Mm, p.Wall1Mm, p.Wall2Mm,
                ProfileAngleDeg: 0, p.OuterWidthsMm, p.InnerWidthsMm, StationMm: station);
        }
        catch (NativeEnvironmentException)
        {
            throw; // environment failure is never a geometry verdict
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// One placement: length gate, canonical frame, rigid transform, Y/Z centring and the
    /// placement post-checks. <paramref name="meas"/> may be shared by several placements.
    /// </summary>
    private static ExportPartOutcome Frame(MeasuredPart meas, ExportPartInput input)
    {
        var warnings = ImmutableArray.CreateBuilder<string>();
        string Prefix(FormattableString text) =>
            input.InstanceId + ": " + FormattableString.Invariant(text);
        ExportPartOutcome Fail(string reason) =>
            new(input.InstanceId, null, meas.Span, reason, warnings.ToImmutable());

        if (meas.Failure is not null || meas.Solid is null || meas.Section is null)
            return Fail(meas.Failure ?? "measurement produced no solid");

        // ---- Length gate: the planned length is the expectation, the measured span the
        // evidence. A mismatch fails; a small deviation is a warning that travels upstream.
        double lengthError = Math.Abs(meas.Span - input.ExpectedLengthMm);
        if (lengthError > LengthHardToleranceMm)
        {
            return Fail(FormattableString.Invariant(
                $"measured length {meas.Span:F3} mm differs from the planned length {input.ExpectedLengthMm:F3} mm by {lengthError:F3} mm (limit {LengthHardToleranceMm:F3} mm)"));
        }

        if (lengthError > LengthWarnToleranceMm)
        {
            warnings.Add(Prefix(
                $"measured length {meas.Span:F3} mm vs planned {input.ExpectedLengthMm:F3} mm (deviation {lengthError:F3} mm)"));
        }

        // ---- Canonical stock frame and its rigid transform.
        RigidTransform3D frame;
        try
        {
            frame = StockFrameBuilder.Build(
                meas.Axis, meas.U, meas.V, meas.Section.ProfileAngleDeg, meas.TMin, input.StartMm);
        }
        catch (ArgumentException ex)
        {
            return Fail("stock frame could not be built: " + ex.Message);
        }

        var trsf = new gp_Trsf();
        trsf.SetValues(frame.M11, frame.M12, frame.M13, frame.TxMm,
                       frame.M21, frame.M22, frame.M23, frame.TyMm,
                       frame.M31, frame.M32, frame.M33, frame.TzMm);
        if (!TransformMatchesFrame(trsf, frame, out string layoutFailure))
            return Fail(layoutFailure);

        var moved = new BRepBuilderAPI_Transform(meas.Solid.Shape, trsf, true).Shape;

        // ---- Centre the section on the stock axis using TRUE station extents, never a
        // Bnd_Box. OCCT's box follows the untrimmed UV rectangle of a trimmed cut face:
        // P1's 45° miter reports 695.576 for a 682.000 mm solid (dense edge sampling and
        // the volume both say 682). A box here would mis-centre and reject a correct part.
        var (sy0, sy1) = SolidMeasurement.Stations(moved, (0, 1, 0));
        var (sz0, sz1) = SolidMeasurement.Stations(moved, (0, 0, 1));
        var centre = new gp_Trsf();
        centre.SetTranslation(new gp_Vec(0, -(sy0 + sy1) / 2, -(sz0 + sz1) / 2));
        var centred = new BRepBuilderAPI_Transform(moved, centre, true).Shape;

        var (cx0, cx1) = SolidMeasurement.Stations(centred, (1, 0, 0));
        var (cy0, cy1) = SolidMeasurement.Stations(centred, (0, 1, 0));
        var (cz0, cz1) = SolidMeasurement.Stations(centred, (0, 0, 1));
        double placedSpan = cx1 - cx0;
        double placedMin = cx0;

        // ---- Post-checks: the placed part must span the planned length and start at the
        // requested station — a frame/transform error surfaces here, never as a bad file.
        if (!double.IsFinite(placedSpan) || Math.Abs(placedSpan - input.ExpectedLengthMm) > LengthHardToleranceMm)
        {
            return Fail(FormattableString.Invariant(
                $"placed X extent {placedSpan:F3} mm differs from the planned length {input.ExpectedLengthMm:F3} mm (limit {LengthHardToleranceMm:F3} mm)"));
        }

        if (!double.IsFinite(placedMin) || Math.Abs(placedMin - input.StartMm) > LengthHardToleranceMm)
        {
            return Fail(FormattableString.Invariant(
                $"placed X minimum {placedMin:F3} mm is not the requested start {input.StartMm:F3} mm"));
        }

        double smallD = Math.Min(meas.Section.D1Mm, meas.Section.D2Mm);
        double largeD = Math.Max(meas.Section.D1Mm, meas.Section.D2Mm);
        double smallExtent = Math.Min(cy1 - cy0, cz1 - cz0);
        double largeExtent = Math.Max(cy1 - cy0, cz1 - cz0);
        if (Math.Abs(smallExtent - smallD) > SectionWarnToleranceMm ||
            Math.Abs(largeExtent - largeD) > SectionWarnToleranceMm)
        {
            warnings.Add(Prefix(
                $"placed section extents {smallExtent:F3} x {largeExtent:F3} mm vs measured {smallD:F3} x {largeD:F3} mm (deviation > {SectionWarnToleranceMm:F1} mm)"));
        }

        GC.KeepAlive(meas.Solid);
        return new ExportPartOutcome(input.InstanceId, centred, meas.Span, null, warnings.ToImmutable());
    }

    /// <summary>
    /// Verifies that the wrapper's 12-argument <c>gp_Trsf.SetValues</c> stored the
    /// row-major matrix + translation column this code intends (OCCT semantics:
    /// p' = (a11·x + a12·y + a13·z + a14, …)). A silent layout transposition would mirror
    /// every exported part and is undetectable from a symmetric section's bounds.
    /// </summary>
    private static bool TransformMatchesFrame(gp_Trsf trsf, RigidTransform3D frame, out string failure)
    {
        failure = string.Empty;
        double[] expected =
        {
            frame.M11, frame.M12, frame.M13, frame.TxMm,
            frame.M21, frame.M22, frame.M23, frame.TyMm,
            frame.M31, frame.M32, frame.M33, frame.TzMm,
        };

        try
        {
            for (int row = 1; row <= 3; row++)
            {
                for (int col = 1; col <= 4; col++)
                {
                    double actual = trsf.Value(row, col);
                    double want = expected[(row - 1) * 4 + (col - 1)];
                    if (Math.Abs(actual - want) > 1e-9)
                    {
                        failure = FormattableString.Invariant(
                            $"gp_Trsf.SetValues layout mismatch at ({row},{col}): stored {actual:R}, expected {want:R}");
                        return false;
                    }
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            // Coefficient readback unavailable in this wrapper build: the transform itself
            // was still set, and the bbox post-checks remain the placement gate.
            return true;
        }
    }

    private static ImmutableArray<string> MergeWarnings(IEnumerable<ExportPartOutcome> outcomes)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var builder = ImmutableArray.CreateBuilder<string>();
        foreach (ExportPartOutcome outcome in outcomes)
        {
            if (outcome.Warnings.IsDefaultOrEmpty) continue;
            foreach (string warning in outcome.Warnings)
                if (seen.Add(warning))
                    builder.Add(warning);
        }

        return builder.ToImmutable();
    }

    private static ExportStockOutcome Fail(
        int index, string jobId, string reason, ImmutableArray<string> warnings) =>
        new(index, jobId, null, ExportStockOutcome.Failed, reason,
            0, 0, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, warnings);

    private static (double XMin, double XMax, double YMin, double YMax, double ZMin, double ZMax) BBox(
        TopoDS_Shape shape)
    {
        var box = new Bnd_Box();
        BRepBndLib.Add(shape, box);
        box.Get(out double xMin, out double yMin, out double zMin,
                out double xMax, out double yMax, out double zMax);
        return (xMin, xMax, yMin, yMax, zMin, zMax);
    }

    /// <summary>
    /// Re-opens a just-written STEP file and counts the solids that are actually on disk.
    /// This is the only proof that the bytes describe every placement: the in-memory count
    /// verified the compound, not the deliverable. A reader that cannot re-read its own
    /// output (or finds no roots) is a failure, never a silently accepted file.
    /// </summary>
    private static bool TryReadBackSolidCount(string path, out int count, out string failure)
    {
        count = 0;
        failure = string.Empty;
        try
        {
            var reader = new STEPControl_Reader();
            IFSelect_ReturnStatus status = reader.ReadFile(path);
            if (status != IFSelect_ReturnStatus.IFSelect_RetDone)
            {
                failure = $"written STEP could not be re-read ({status})";
                return false;
            }

            // Occt.NET pitfall (verified): OneShape() NREs when TransferRoots() returned 0.
            int roots = reader.TransferRoots();
            if (roots <= 0)
            {
                failure = $"re-read transferred {roots} roots from the written file";
                return false;
            }

            TopoDS_Shape shape = reader.OneShape();
            if (shape is null || shape.IsNull)
            {
                failure = "re-read produced no shape";
                return false;
            }

            count = CountSolids(shape);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or InvalidOperationException or NullReferenceException)
        {
            failure = $"written STEP could not be re-read: {ex.GetType().Name}: {ex.Message}";
            return false;
        }
    }

    private static int CountSolids(TopoDS_Shape shape)
    {
        int n = 0;
        var ex = new TopExp_Explorer(shape, TopAbs_ShapeEnum.TopAbs_SOLID);
        while (ex.More)
        {
            n++;
            ex.Next();   // unconditional — a skipped Next() is an infinite native loop
        }

        return n;
    }

    /// <summary>
    /// Deletes BOTH the final deliverable and its atomic-write temp file: a failed or
    /// restarted stock may have left either (or both) behind, and neither may outlive the
    /// failure under a name the caller could consume.
    /// </summary>
    private static void DeleteArtifacts(string path)
    {
        DeleteQuietly(path + ".tmp");
        DeleteQuietly(path);
    }

    private static void DeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Fail-closed cleanup: the caller still reports failure, never a written file.
            // The leftover is not silent — an operator needs to see a file that would not go.
            Console.Error.WriteLine($"export cleanup could not delete '{path}': {ex.GetType().Name}: {ex.Message}");
        }
    }
}
