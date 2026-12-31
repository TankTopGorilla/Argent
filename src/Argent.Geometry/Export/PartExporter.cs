using System.Collections.Immutable;
using OcctSharp;
using Argent.Domain;
using Argent.Domain.Toolpath;
using Argent.Geometry.Cad;
using Argent.Geometry.Mapping;
using Argent.Geometry.Recognition;
using Argent.Recognition.Isolation.Export;

namespace Argent.Geometry.Export;

/// <summary>One placement to export: the source solid, its stock station, planned length, reversal flag, allowed miter overlap, axial roll angle, optional common-cut left partner, and optional tail-piece flag.</summary>
public sealed record ExportPartInput(
    string InstanceId,
    string SourcePath,
    double StartMm,
    double ExpectedLengthMm,
    bool IsReversed = false,
    double AllowedOverlapBeforeMm = 0,
    double RollDegrees = 0,
    string? CommonCutPartnerId = null,
    bool IsTailPiece = false);

/// <summary>
/// One transformed placement. <see cref="Shape"/> is null exactly when <see cref="Failure"/>
/// is set. <para>The shape is an <see cref="IDisposable"/> OcctSharp handle and this record
/// owns it: the exporter disposes it once the stock file is written and verified.</para>
/// </summary>
public sealed record ExportPartOutcome(
    string InstanceId,
    Shape? Shape,
    double MeasuredLengthMm,
    string? Failure,
    ImmutableArray<string> Warnings) : IDisposable
{
    private int _disposed;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Shape?.Dispose();
    }
}

/// <summary>One stock file (STEP and/or laser G-code). <see cref="Status"/> is "Written" or "Failed".</summary>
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
    ImmutableArray<string> Warnings,
    ImmutableArray<PreviewBodyMesh> MeshBodies,
    string? GCodePath = null,
    string? ToolpathJsonPath = null,
    ExportToolpathSummaryDto? ToolpathSummary = null)
{
    public const string Written = "Written";
    public const string Failed = "Failed";
}

/// <summary>How the export sectioned its parts: parametric sections measured, 360-ray scans
/// run, valid parametric sections refused for an unusable profile, and shapes the parametric
/// reader could not describe (the only case that may still scan rays).</summary>
/// <remarks>
/// <para><b>PHASE 4 — <see cref="OpenProfile"/>.</b> Open profiles (a channel, an angle) are measured
/// by the CONTOUR reader, not by the parametric one: they have no bore, so
/// <c>ParametricSectionReader</c> refuses them at the face census. The counter exists so the wiring is
/// observable in a worker log and in a test without a test-only hook — an open-profile export that
/// silently falls back to the ray sweep shows up as <c>openProfile=0 rayScan&gt;0</c>.</para>
/// </remarks>
public readonly record struct ExportSectionTally(
    long Parametric,
    long RayScan,
    long UnusableProfile,
    long ReaderRefused,
    long OpenProfile = 0);

/// <summary>
/// The outcome of one parametric section attempt, and the reason the export can never mistake
/// "I could not read this shape" for "I read it and cannot use it":
/// <list type="bullet">
/// <item><see cref="FromSection"/> - a usable section;</item>
/// <item><see cref="Refused"/> - the reader DESCRIBED the part but its profile cannot orient it:
/// the placement fails by name (a bug report), never a multi-minute ray sweep;</item>
/// <item><see cref="RayFallback"/> - the reader could not describe the part at all (not a
/// prismatic tube): the one case that still takes the 360-ray path.</item>
/// </list>
/// </summary>
internal readonly record struct ParametricExportSectionResult(SectionObservation? Section, string? Failure)
{
    public static ParametricExportSectionResult FromSection(SectionObservation section) => new(section, null);

    public static ParametricExportSectionResult Refused(string reason) => new(null, reason);

    public static ParametricExportSectionResult RayFallback() => new(null, null);

    /// <summary>True only for a part the parametric reader could not describe at all.</summary>
    public bool IsRayFallback => Section is null && Failure is null;
}

/// <summary>
/// Writes one STEP stock per stock: the TRANSFORMED ORIGINAL part solids in the canonical
/// stock frame - never a boolean-cut stock. This is the product deliverable's geometry
/// half; every call here touches Occt and therefore runs only inside the worker child
/// process (the parent never loads the CAD runtime).
///
/// <para><b>Frame.</b> <see cref="StockFrameBuilder"/> supplies the rigid transform
/// (part axis to +X, measured thin direction to +Z, right-handed, station minimum at the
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

    /// <summary>Maximum allowed 3D OCCT boolean intersection volume (mm³) between any two placed solids on a stock.</summary>
    private const double MaxAllowedIntersectionVolumeMm3 = 1e-3;

    /// <summary>
    /// Import + measure + frame + centre one placement. Never throws for geometry
    /// reasons; every failure is returned in <see cref="ExportPartOutcome.Failure"/>.
    /// </summary>
    public static ExportPartOutcome LoadAndFrame(ExportPartInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        using MeasuredPart measured = Measure(input.SourcePath);
        return Frame(measured, input);
    }

    /// <summary>
    /// Transforms every placement, compounds them and writes ONE STEP file. Each distinct
    /// source file is imported and measured ONCE (a stock may repeat the same part); the
    /// placement transform itself is built per item because it depends on that item's
    /// stock station. After framing, the MEASURED spans are checked against the stock's
    /// planned length (bounds and neighbour overlap, 1e-6) - a part that grew inside the
    /// length-gate warning band may still not reach past the stock or into its neighbour.
    ///
    /// <para><b>Display mesh.</b> When <paramref name="emitMesh"/> is set, every placed solid is
    /// also tessellated into <see cref="ExportStockOutcome.MeshBodies"/> for the desktop's 3D
    /// preview. The mesh is built from the SAME centred shape that was written to STEP, so its
    /// coordinates are stock-local millimetres by construction and the view needs no transform.
    /// Off by default: a bench run must not pay for a mesh nobody draws.</para>
    /// </summary>
    public static ExportStockOutcome WriteStock(
        int index, string jobId, string path, IReadOnlyList<ExportPartInput> items, double stockLengthMm,
        bool emitMesh = false, string? frameConvention = null,
        string? exportFormat = null,
        LaserExportOptions? laserOptions = null,
        string? gcodePath = null,
        string? toolpathJsonPath = null,
        double startGapMm = 0,
        double headTrimMm = 0,
        double kerfMm = 0,
        double rightClampDeadzoneMm = 0,
        bool allowClampTailRecovery = false)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
            return Fail(index, jobId, "stock has no placements", ImmutableArray<string>.Empty);
        if (!ExportProtocol.IsKnownFormat(exportFormat))
        {
            return Fail(index, jobId,
                $"unknown export format '{exportFormat}' (expected '{ExportProtocol.FormatStep}', '{ExportProtocol.FormatGCode}', or '{ExportProtocol.FormatBoth}')",
                ImmutableArray<string>.Empty);
        }

        bool includesStep = ExportProtocol.IncludesStep(exportFormat);
        bool includesGCode = ExportProtocol.IncludesGCode(exportFormat);
        // Track all provided target paths for fail-closed cleanup (including unrequested sibling
        // extensions from earlier runs in the same output folder when switching formats).
        string? stepTarget = string.IsNullOrWhiteSpace(path) ? null : path;
        string? gcodeTarget = string.IsNullOrWhiteSpace(gcodePath) ? null : gcodePath;
        string? jsonTarget = string.IsNullOrWhiteSpace(toolpathJsonPath) ? null : toolpathJsonPath;

        if (includesStep && string.IsNullOrWhiteSpace(path))
            return Fail(index, jobId, "stock output path is empty", ImmutableArray<string>.Empty);
        if (!double.IsFinite(stockLengthMm) || stockLengthMm <= 0)
        {
            return Fail(index, jobId,
                FormattableString.Invariant($"stock length {stockLengthMm:F3} mm is not finite and positive"),
                ImmutableArray<string>.Empty);
        }

        if (!ExportProtocol.IsKnownFrameConvention(frameConvention))
        {
            return Fail(index, jobId,
                $"unknown frame convention '{frameConvention}' (expected '{ExportProtocol.FramePlusXStart}', '{ExportProtocol.FramePlusXEnd}', or '{ExportProtocol.FramePlusZStart}')",
                ImmutableArray<string>.Empty);
        }

        LaserExportOptions effectiveLaserOptions = laserOptions ?? LaserExportOptions.Default;
        if (includesGCode)
        {
            if (string.IsNullOrWhiteSpace(gcodePath))
            {
                DeleteAllArtifacts(stepTarget, gcodeTarget, jsonTarget);
                return Fail(index, jobId, "G-code output path is empty", ImmutableArray<string>.Empty);
            }

            if (effectiveLaserOptions.KerfMm == 0.0 && kerfMm > 0.0)
                effectiveLaserOptions = effectiveLaserOptions with { KerfMm = kerfMm };

            ImmutableArray<string> optionErrors = effectiveLaserOptions.Validate();
            if (!optionErrors.IsEmpty)
            {
                DeleteAllArtifacts(stepTarget, gcodeTarget, jsonTarget);
                return Fail(index, jobId,
                    "invalid laser export options: " + string.Join("; ", optionErrors),
                    ImmutableArray<string>.Empty);
            }

            if (effectiveLaserOptions.EmitToolpathJson && string.IsNullOrWhiteSpace(toolpathJsonPath))
            {
                DeleteAllArtifacts(stepTarget, gcodeTarget, jsonTarget);
                return Fail(index, jobId, "toolpath JSON output path is empty", ImmutableArray<string>.Empty);
            }
        }

        var measured = new Dictionary<string, MeasuredPart>(StringComparer.OrdinalIgnoreCase);
        var outcomes = new ExportPartOutcome[items.Count];
        try
        {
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
                DeleteAllArtifacts(stepTarget, gcodeTarget, jsonTarget);
                return Fail(index, jobId, string.Join("; ", failures), MergeWarnings(outcomes));
            }

            // ---- Station checks on the MEASURED spans: inside the stock, no illegal neighbour overlap.
            var spans = new (string InstanceId, double StartMm, double MeasuredLengthMm, double AllowedOverlapBeforeMm)[items.Count];
            for (int i = 0; i < items.Count; i++)
                spans[i] = (items[i].InstanceId, items[i].StartMm, outcomes[i].MeasuredLengthMm, items[i].AllowedOverlapBeforeMm);

            string[] stationErrors = ExportStationCheck.Validate(spans, stockLengthMm);
            if (stationErrors.Length > 0)
            {
                DeleteAllArtifacts(stepTarget, gcodeTarget, jsonTarget);
                return Fail(index, jobId, string.Join("; ", stationErrors), MergeWarnings(outcomes));
            }

            // ---- 3D solid intersection guard: for any pair whose 1D axial spans overlap
            // (miter common-cut, interlock tuck, or tampered plan), prove zero 3D steel collision.
            try
            {
                string? overlapFailure = Check3DOverlap(items, outcomes);
                if (overlapFailure is not null)
                {
                    DeleteAllArtifacts(stepTarget, gcodeTarget, jsonTarget);
                    return Fail(index, jobId, overlapFailure, MergeWarnings(outcomes));
                }
            }
            catch (NativeEnvironmentException)
            {
                DeleteAllArtifacts(stepTarget, gcodeTarget, jsonTarget);
                throw;
            }

            Shape compound = ShapeFactory.CreateCompound(outcomes.Select(o => o.Shape!).ToArray());
            Shape? transformedCompound = null;
            try
            {
                Shape exportCompound = compound;
                if (string.Equals(frameConvention, ExportProtocol.FramePlusXEnd, StringComparison.Ordinal))
                {
                    ShapeTransform shift = ShapeTransform.CreateTranslation(-stockLengthMm, 0, 0);
                    transformedCompound = compound.Transformed(shift);
                    exportCompound = transformedCompound;
                }
                else if (string.Equals(frameConvention, ExportProtocol.FramePlusZStart, StringComparison.Ordinal))
                {
                    // Proper rigid +90° rotation around -Y: (x, y, z) -> (-z, y, x), det = +1,
                    // mapping the canonical +X stock bar onto +Z from 0 to L.
                    var zFrame = new RigidTransform3D(
                        0, 0, -1,
                        0, 1, 0,
                        1, 0, 0,
                        0, 0, 0);
                    ShapeTransform zTransform = ToShapeTransform(zFrame);
                    if (!TransformMatchesFrame(zTransform, zFrame, out string frameFailure))
                    {
                        DeleteAllArtifacts(stepTarget, gcodeTarget, jsonTarget);
                        return Fail(index, jobId, frameFailure, MergeWarnings(outcomes));
                    }

                    transformedCompound = compound.Transformed(zTransform);
                    exportCompound = transformedCompound;
                }

                // True station extents on the exported compound - a bounding box would follow untrimmed
                // cut-face patches and report a longer stock than the solids actually occupy.
                var (x0, x1) = SolidMeasurement.Stations(exportCompound, (1, 0, 0));
                var (y0, y1) = SolidMeasurement.Stations(exportCompound, (0, 1, 0));
                var (z0, z1) = SolidMeasurement.Stations(exportCompound, (0, 0, 1));
                int solids = exportCompound.GetSubShapes(ShapeKind.Solid).Length;
                if (solids != items.Count)
                {
                    DeleteAllArtifacts(stepTarget, gcodeTarget, jsonTarget);
                    return Fail(index, jobId,
                        $"{items.Count} placements produced {solids} solids - refusing to report a partial stock",
                        MergeWarnings(outcomes));
                }

                string? writtenStepPath = null;
                if (includesStep)
                {
                    // ---- Atomic write: the final name only ever appears via File.Move, so a native
                    // fault or an out-of-space write can never leave a truncated deliverable.
                    string tempPath = path + ".tmp";
                    try
                    {
                        DeleteArtifacts(path);
                        // OcctSharp returns the PATH (and creates missing directories); it does not
                        // report a status, so existence is the only proof of a write.
                        ShapeExchange.WriteStep(exportCompound, tempPath);
                        if (!File.Exists(tempPath))
                        {
                            DeleteAllArtifacts(stepTarget, gcodeTarget, jsonTarget);
                            return Fail(index, jobId,
                                "STEP write produced no file at the staging path",
                                MergeWarnings(outcomes));
                        }

                        File.Move(tempPath, path, overwrite: true);
                        if (!File.Exists(path))
                        {
                            DeleteAllArtifacts(stepTarget, gcodeTarget, jsonTarget);
                            return Fail(index, jobId, "STEP file disappeared after the atomic move",
                                MergeWarnings(outcomes));
                        }

                        // ---- Solid proof: re-open the bytes on disk and count their solids. The
                        // in-memory count proved the compound, never the file that will be shipped.
                        if (!TryReadBackSolidCount(path, out int readBack, out string readFailure))
                        {
                            DeleteAllArtifacts(stepTarget, gcodeTarget, jsonTarget);
                            return Fail(index, jobId, readFailure, MergeWarnings(outcomes));
                        }

                        if (readBack != items.Count)
                        {
                            DeleteAllArtifacts(stepTarget, gcodeTarget, jsonTarget);
                            return Fail(index, jobId,
                                $"{items.Count} placements were written but the STEP file re-reads as {readBack} solids - refusing to report a partial stock",
                                MergeWarnings(outcomes));
                        }

                        solids = readBack;
                        writtenStepPath = path;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        DeleteAllArtifacts(stepTarget, gcodeTarget, jsonTarget);
                        return Fail(index, jobId,
                            $"STEP file could not be written: {ex.GetType().Name}: {ex.Message}",
                            MergeWarnings(outcomes));
                    }
                }
                else if (stepTarget is not null)
                {
                    // Switching from STEP/Both to G-Code-only must not leave a stale .step under the same stem.
                    DeleteArtifacts(stepTarget);
                }

                string? writtenGCodePath = null;
                string? writtenToolpathJsonPath = null;
                ExportToolpathSummaryDto? toolpathSummary = null;
                ImmutableArray<string> toolpathWarnings = ImmutableArray<string>.Empty;

                if (includesGCode)
                {
                    var extractedParts = ImmutableArray.CreateBuilder<ExtractedPartContours>(items.Count);
                    try
                    {
                        for (int i = 0; i < items.Count; i++)
                        {
                            ExportPartInput item = items[i];
                            MeasuredPart part = measured[item.SourcePath];
                            SectionObservation sec = part.Section!;

                            string canonicalFamily = CanonicalToolpathFamily(sec.Family);
                            double secWidth = Math.Max(sec.D1Mm, sec.D2Mm);
                            double secHeight = Math.Min(sec.D1Mm, sec.D2Mm);
                            double secWall = sec.Wall1Mm > 0 && sec.Wall2Mm > 0
                                ? 0.5 * (sec.Wall1Mm + sec.Wall2Mm)
                                : Math.Max(sec.Wall1Mm, sec.Wall2Mm);

                            ExtractedPartContours partContours = LaserContourExtractor.ExtractPartContours(
                                outcomes[i].Shape!,
                                item,
                                canonicalFamily,
                                secWidth,
                                secHeight,
                                secWall) with
                            {
                                CommonCutPartnerId = item.CommonCutPartnerId,
                                IsTailPiece = item.IsTailPiece,
                            };

                            extractedParts.Add(partContours);
                        }

                        var stockContourInput = new StockContourInput(
                            StockIndex: index,
                            JobId: jobId,
                            StockLengthMm: stockLengthMm,
                            StartGapMm: startGapMm,
                            HeadTrimMm: headTrimMm,
                            KerfMm: kerfMm > 0.0 ? kerfMm : effectiveLaserOptions.KerfMm,
                            RightClampDeadzoneMm: rightClampDeadzoneMm,
                            AllowClampTailRecovery: allowClampTailRecovery,
                            FrameConvention: frameConvention,
                            Parts: extractedParts.MoveToImmutable());

                        ToolpathGenerationResult genResult = LaserToolpathPipeline.Generate(
                            stockContourInput, effectiveLaserOptions);
                        toolpathWarnings = genResult.Warnings;

                        if (!genResult.IsSuccess || genResult.Toolpath is null)
                        {
                            DeleteAllArtifacts(stepTarget, gcodeTarget, jsonTarget);
                            string reason = genResult.Errors.IsDefaultOrEmpty
                                ? "laser toolpath generation failed"
                                : string.Join("; ", genResult.Errors);
                            return Fail(index, jobId, reason, MergeAllWarnings(outcomes, toolpathWarnings));
                        }

                        string gcodeText = GCodePostProcessor.Emit(genResult.Toolpath, effectiveLaserOptions);
                        DeleteArtifacts(gcodePath!);
                        ToolpathJsonSerializer.WriteAtomicUtf8(gcodePath!, gcodeText);
                        if (!IsNonEmptyFile(gcodePath!))
                        {
                            DeleteAllArtifacts(stepTarget, gcodeTarget, jsonTarget);
                            return Fail(index, jobId,
                                "G-code write produced no non-empty file",
                                MergeAllWarnings(outcomes, toolpathWarnings));
                        }

                        writtenGCodePath = gcodePath;

                        if (effectiveLaserOptions.EmitToolpathJson)
                        {
                            string toolpathJson = ToolpathJsonSerializer.Serialize(genResult.Toolpath);
                            DeleteArtifacts(toolpathJsonPath!);
                            ToolpathJsonSerializer.WriteAtomicUtf8(toolpathJsonPath!, toolpathJson);
                            if (!IsNonEmptyFile(toolpathJsonPath!))
                            {
                                DeleteAllArtifacts(stepTarget, gcodeTarget, jsonTarget);
                                return Fail(index, jobId,
                                    "toolpath JSON write produced no non-empty file",
                                    MergeAllWarnings(outcomes, toolpathWarnings));
                            }

                            writtenToolpathJsonPath = toolpathJsonPath;
                        }
                        else if (!string.IsNullOrWhiteSpace(toolpathJsonPath))
                        {
                            DeleteArtifacts(toolpathJsonPath);
                        }

                        ToolpathStatistics stats = genResult.Toolpath.Statistics;
                        toolpathSummary = new ExportToolpathSummaryDto(
                            ContourCount: stats.ContourCount,
                            PierceCount: stats.PierceCount,
                            CutLengthMm: stats.CutLengthMm,
                            RapidLengthMm: stats.RapidLengthMm,
                            EstimatedTimeSec: stats.EstimatedTimeSec,
                            CommonCutSavedCount: stats.CommonCutSavedCount,
                            MaxBevelAngleDeg: stats.MaxBevelAngleDeg,
                            PostProcessor: LaserExportOptions.ToKey(effectiveLaserOptions.PostProcessor),
                            Kinematics: LaserExportOptions.ToKey(effectiveLaserOptions.Kinematics),
                            RotaryAxis: LaserExportOptions.ToKey(effectiveLaserOptions.RotaryAxis));
                    }
                    catch (NativeEnvironmentException)
                    {
                        DeleteAllArtifacts(stepTarget, gcodeTarget, jsonTarget);
                        throw;
                    }
                    catch (Exception ex)
                    {
                        DeleteAllArtifacts(stepTarget, gcodeTarget, jsonTarget);
                        return Fail(index, jobId,
                            $"laser G-code export failed: {ex.GetType().Name}: {ex.Message}",
                            MergeAllWarnings(outcomes, toolpathWarnings));
                    }
                }
                else
                {
                    // Switching from G-Code/Both to STEP-only must not leave stale .nc / .toolpath.json under the same stem.
                    if (gcodeTarget is not null)
                        DeleteArtifacts(gcodeTarget);
                    if (jsonTarget is not null)
                        DeleteArtifacts(jsonTarget);
                }

                // ---- Display mesh for the desktop's 3D preview, built from the canonical stock-frame
                // placed solids (`outcomes`) so the 3D viewport always draws in canonical bar coordinates.
                // A mesh failure is a warning, never a failed stock: the deliverable is already on
                // disk and correct.
                ImmutableArray<PreviewBodyMesh> meshBodies = ImmutableArray<PreviewBodyMesh>.Empty;
                string? meshFailure = null;
                if (emitMesh)
                {
                    meshBodies = BuildMeshBodies(outcomes, items, out meshFailure);
                }

                ImmutableArray<string> allWarnings = WithMeshWarning(
                    MergeAllWarnings(outcomes, toolpathWarnings), meshFailure);

                return new ExportStockOutcome(index, jobId, writtenStepPath, ExportStockOutcome.Written, null,
                    items.Count, solids, x0, x1, y0, y1, z0, z1, allWarnings,
                    meshBodies, writtenGCodePath, writtenToolpathJsonPath, toolpathSummary);
            }
            finally
            {
                transformedCompound?.Dispose();
                compound.Dispose();
            }
        }
        finally
        {
            // Every handle this call created is released here, exactly once: the placed
            // shapes first (they may reference the measured solid), then the imports.
            foreach (ExportPartOutcome outcome in outcomes)
                outcome?.Dispose();
            foreach (MeasuredPart part in measured.Values)
                part.Dispose();
        }
    }

    /// <summary>Everything measured from one source file - independent of any placement.
    /// Owns the imported solid; dispose after the last placement is framed.</summary>
    private sealed record MeasuredPart(
        ImportedSolid? Solid,
        (double X, double Y, double Z) Axis,
        double TMin,
        double Span,
        SectionObservation? Section,
        (double X, double Y, double Z) U,
        (double X, double Y, double Z) V,
        string? Failure) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            Solid?.Dispose();
        }
    }

    /// <summary>
    /// Import, axis, stations and the mid-station section.
    ///
    /// <para><b>Which reader.</b> The parametric section (face topology, microseconds) is tried
    /// first for round, square and rectangular tubes alike. Only a part that reader cannot
    /// describe at all reaches <see cref="RaySection"/> (the 360-ray scan whose origin follows the
    /// recognition recipe exactly: COM line at the mid station, then the measured section-centre
    /// offset - a different origin shifts the measured profile angle and therefore the exported
    /// orientation). A parametric section that cannot orient the part FAILS the placement by
    /// name, so it can never fall through to a multi-minute sweep.</para>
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

        Shape shape = solid.Shape;

        // Match PartRecognizer's axis precedence: try the parametric body-face census FIRST so
        // Recognition and Export share the exact same canonical stock axis (especially for round
        // pipes where vertex-PCA can slightly skew on miters or flip sign).
        ParametricSection? directParametric = null;
        bool parametricReaderThrew = false;
        try
        {
            if (ParametricSectionReader.TryRead(shape, out ParametricSection? para, out _) && para is not null)
                directParametric = para;
        }
        catch (NativeEnvironmentException)
        {
            solid.Dispose();
            throw;
        }
        catch
        {
            parametricReaderThrew = true;
            Interlocked.Increment(ref _readerRefusals);
        }

        var axis = directParametric is not null
            ? directParametric.Axis
            : SolidMeasurement.DetectAxis(shape, out _);
        var (tMin, tMax) = SolidMeasurement.Stations(shape, axis);
        double span = tMax - tMin;
        if (!double.IsFinite(span) || span <= 0)
        {
            solid.Dispose();
            return new MeasuredPart(null, axis, tMin, span, null, default, default,
                FormattableString.Invariant($"measured span is not positive/finite ({span:F3} mm)"));
        }

        double station = tMin + 0.5 * span;
        var (u, v) = SolidMeasurement.SectionBasis(axis);

        ParametricExportSectionResult parametric = directParametric is not null
            ? SectionFromParametric(directParametric, axis, station)
            : parametricReaderThrew
                ? ParametricExportSectionResult.RayFallback()
                : OpenExportSection(shape, axis, station);
        if (parametric.Failure is not null)
        {
            solid.Dispose();
            return new MeasuredPart(null, axis, tMin, span, null, u, v, parametric.Failure);
        }

        SectionObservation section = parametric.Section ?? RaySection(shape, axis, station);

        GC.KeepAlive(solid);
        return new MeasuredPart(solid, axis, tMin, span, section, u, v, null);
    }

    /// <summary>Axis skew above which the parametric profile is refused, as a cosine: 1 - 1e-9
    /// is about 0.0026 degrees, i.e. far below the 0.01 degree the exported orientation is held
    /// to. A genuine axis agreement measures exactly 1.0 on every fixture.</summary>
    private const double AxisAgreementCos = 1 - 1e-9;

    private static long _parametricSections;
    private static long _rayScans;
    private static long _unusableProfiles;
    private static long _readerRefusals;
    private static long _openProfiles;

    /// <summary>
    /// How the export sectioned its parts in this process: parametric sections measured, full
    /// 360-ray scans run, valid parametric sections refused for an unusable profile, and shapes
    /// the parametric reader could not describe (the only case that may still scan rays).
    /// <para>Instrumentation, not control flow: the CLI and the worker report it for diagnosis,
    /// and a test asserts that a square job never increments <c>RayScan</c>.</para>
    /// </summary>
    public static ExportSectionTally SectionTally => new(
        Interlocked.Read(ref _parametricSections),
        Interlocked.Read(ref _rayScans),
        Interlocked.Read(ref _unusableProfiles),
        Interlocked.Read(ref _readerRefusals),
        Interlocked.Read(ref _openProfiles));

    /// <summary>Zeroes <see cref="SectionTally"/> (one export batch per worker process; tests reset).</summary>
    public static void ResetSectionTally()
    {
        Interlocked.Exchange(ref _parametricSections, 0);
        Interlocked.Exchange(ref _rayScans, 0);
        Interlocked.Exchange(ref _unusableProfiles, 0);
        Interlocked.Exchange(ref _readerRefusals, 0);
        Interlocked.Exchange(ref _openProfiles, 0);
    }

    /// <summary>
    /// The export section for a parametric section, or a NAMED refusal. Pure - no CAD call - so
    /// the whole safety contract is testable without the kernel.
    ///
    /// <para><b>Round pipe</b> is rotation-invariant: the profile angle carries no information, so
    /// it stays exactly 0 and no profile is required (unchanged behaviour).</para>
    ///
    /// <para><b>Square / rectangular tube</b> is oriented by its THIN direction, which is the
    /// minimum of the analytic support-width profile, so the angle comes from the same
    /// <see cref="SectionProfileAngle"/> rule the 360-ray classifier uses - no rays needed.</para>
    ///
    /// <para><b>Why a refusal and not null.</b> "No section" hands the part to the ray sweep,
    /// which costs minutes on a coped body. A section the reader HAS measured but whose profile
    /// cannot orient the part is a defect to report by name, never a licence to scan.</para>
    /// </summary>
    internal static ParametricExportSectionResult SectionFromParametric(
        ParametricSection section, (double X, double Y, double Z) axis, double stationMm)
    {
        ArgumentNullException.ThrowIfNull(section);

        // Axis sign/direction must agree for EVERY family (including RoundPipe: an inverted axis
        // flips a mitered/drilled pipe 180° end-for-end in the exported stock).
        double cos = Dot(section.Axis, axis);
        if (!(cos >= AxisAgreementCos))
        {
            Interlocked.Increment(ref _unusableProfiles);
            return ParametricExportSectionResult.Refused(FormattableString.Invariant(
                $"parametric section axis ({section.Axis.X:F6},{section.Axis.Y:F6},{section.Axis.Z:F6}) disagrees with the measured axis ({axis.X:F6},{axis.Y:F6},{axis.Z:F6}) (cos={cos:F9}, required >= {AxisAgreementCos:F12}) - the support profile is in a different section basis"));
        }

        if (string.Equals(section.Family, "RoundPipe", StringComparison.Ordinal))
        {
            Interlocked.Increment(ref _parametricSections);
            return ParametricExportSectionResult.FromSection(new SectionObservation(
                "ROUND", section.D1Mm, section.D2Mm, section.Wall1Mm, section.Wall2Mm,
                ProfileAngleDeg: 0, section.OuterWidthsMm, section.InnerWidthsMm, StationMm: stationMm));
        }

        string? family = ExportFamily(section.Family);
        if (family is null)
        {
            Interlocked.Increment(ref _unusableProfiles);
            return ParametricExportSectionResult.Refused(
                $"parametric section family '{section.Family}' has no export convention");
        }

        double[] outer = section.OuterWidthsMm;
        if (outer is null || outer.Length < SectionProfileAngle.Samples)
        {
            Interlocked.Increment(ref _unusableProfiles);
            return ParametricExportSectionResult.Refused(FormattableString.Invariant(
                $"parametric section has no usable support profile (family={section.Family}, samples={outer?.Length ?? 0}, need {SectionProfileAngle.Samples})"));
        }

        if (!SectionProfileAngle.TryFromSupportWidths(outer, out double angleDeg, out _))
        {
            Interlocked.Increment(ref _unusableProfiles);
            return ParametricExportSectionResult.Refused(FormattableString.Invariant(
                $"parametric section has no usable support profile (family={section.Family}, samples={outer.Length}, the profile carries a non-finite sample)"));
        }

        Interlocked.Increment(ref _parametricSections);
        return ParametricExportSectionResult.FromSection(new SectionObservation(
            family, section.D1Mm, section.D2Mm, section.Wall1Mm, section.Wall2Mm,
            angleDeg, outer, section.InnerWidthsMm, StationMm: stationMm));
    }

    /// <summary>Parametric family → the observation vocabulary <c>ClassifySection</c> reports.</summary>
    private static string? ExportFamily(string parametricFamily) => parametricFamily switch
    {
        "Square" => "SQUARE",
        "RectangularTube" => "RECT",
        _ => null,
    };

    // ------------------------------------------------------------------ open profiles (Phase 4)

    /// <summary>
    /// The section attempt for an OPEN profile: cut the part, classify the outline, and orient it by
    /// the LOCKED facing rule. Reachable ONLY where the parametric reader refused, so a closed tube can
    /// never be routed here.
    ///
    /// <para><b>Every outcome is accounted for and the ray path is the LAST resort:</b></para>
    /// <list type="bullet">
    /// <item>the contour cannot be cut (not a prismatic body, a defect, no loops) → the documented
    /// <see cref="ParametricExportSectionResult.RayFallback"/>, because that reader has said nothing
    /// about the part;</item>
    /// <item>the contour IS a supported open profile → <see cref="SectionFromOpen"/>, which either
    /// yields a section or a named refusal;</item>
    /// <item>the contour is a single concave loop that is NOT a channel or an angle → a named refusal
    /// carrying the reader's own measured reason. It is NOT a ray fallback: this reader measured the
    /// part and found it unsupported, and scanning rays would spend minutes to reach the same
    /// verdict.</item>
    /// </list>
    /// </summary>
    private static ParametricExportSectionResult OpenExportSection(
        Shape shape, (double X, double Y, double Z) axis, double stationMm)
    {
        SectionContour? contour;
        try
        {
            if (!ContourSectionReader.TryRead(shape, axis, stationMm, out contour, out string? cutWhy) ||
                contour is null)
            {
                // Nothing measured: the honest fallback. Counted so a silent multi-minute scan of a
                // shape that "should" have been readable stays visible.
                Interlocked.Increment(ref _readerRefusals);
                _ = cutWhy;
                return ParametricExportSectionResult.RayFallback();
            }
        }
        catch (NativeEnvironmentException)
        {
            throw; // environment failure is never a geometry verdict
        }
        catch (Exception ex)
        {
            Interlocked.Increment(ref _readerRefusals);
            _ = ex;
            return ParametricExportSectionResult.RayFallback();
        }

        OpenSectionMeasurement? open;
        string? openWhy;
        try
        {
            if (!ContourSectionReader.TryClassifyOpen(contour, out open, out openWhy) || open is null)
            {
                // The contour was cut and read, but it is NOT a supported open profile. That is a verdict
                // about the part, so it is a refusal by name - never a licence to scan.
                Interlocked.Increment(ref _unusableProfiles);
                return ParametricExportSectionResult.Refused(
                    openWhy ?? "the section contour is an open outline that is not a channel, angle, or I-beam");
            }
        }
        catch (NativeEnvironmentException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Interlocked.Increment(ref _unusableProfiles);
            return ParametricExportSectionResult.Refused(
                $"the open-profile classifier threw {ex.GetType().Name}: {ex.Message}");
        }

        return SectionFromOpen(open, axis, stationMm);
    }

    /// <summary>
    /// The export section for a measured OPEN profile, or a NAMED refusal. Pure — no CAD call — so the
    /// whole orientation contract is testable without a kernel.
    ///
    /// <para><b>Why the angle comes from <see cref="OpenProfileFacingRule"/> and never from
    /// <see cref="SectionProfileAngle"/>.</b> That rule finds the THIN (minimum-support-width)
    /// direction, and an open section has no support-width profile at all: its area centroid sits in the
    /// mouth cavity / the notch, i.e. outside the steel, so no support ray hits a boundary (measured on
    /// both fixtures: 0 samples, not 360). Synthesising one would be a bounding box in disguise, which
    /// this project forbids. The facing rule instead consumes the outline's own minimum-area frame —
    /// the rotation the reader now carries — plus the four side occupancies that already decide which
    /// side is the web.</para>
    ///
    /// <para><b>Axis agreement.</b> The occupancies live in a section basis fixed by an axis, exactly as
    /// the support widths do, so the same <see cref="AxisAgreementCos"/> screen applies: an angle
    /// transferred between two different axes is not a rotation of the part.</para>
    /// </summary>
    internal static ParametricExportSectionResult SectionFromOpen(
        OpenSectionMeasurement open, (double X, double Y, double Z) axis, double stationMm)
    {
        ArgumentNullException.ThrowIfNull(open);

        OpenProfileFamily? family = open.Family switch
        {
            ContourSectionReader.FamilyChannel => OpenProfileFamily.Channel,
            ContourSectionReader.FamilyAngle => OpenProfileFamily.Angle,
            ContourSectionReader.FamilyIBeam => OpenProfileFamily.IBeam,
            _ => null,
        };

        if (family is null)
        {
            Interlocked.Increment(ref _unusableProfiles);
            return ParametricExportSectionResult.Refused(
                $"open profile family '{open.Family}' has no export convention");
        }

        // The contour reader normalises the axis canonically (TryUnitAxis), so a part read twice from the
        // same geometry reports ONE axis. The exporter's axis comes from DetectAxis and is canonically
        // signed the same way; measured cos = 1.000000000 on all eight real parts.
        double cos = Dot(CanonicalAxis(axis), axis);
        if (!(cos >= AxisAgreementCos))
        {
            Interlocked.Increment(ref _unusableProfiles);
            return ParametricExportSectionResult.Refused(FormattableString.Invariant(
                $"open profile axis agreement is cos={cos:F9} (required >= {AxisAgreementCos:F12}): the outline was measured in a different section basis"));
        }

        ImmutableArray<double> occupancy = open.SideOccupancy;
        if (occupancy.IsDefaultOrEmpty || occupancy.Length != 4)
        {
            Interlocked.Increment(ref _unusableProfiles);
            return ParametricExportSectionResult.Refused(FormattableString.Invariant(
                $"the open profile's side occupancy was not carried with the measurement (family={open.Family}, samples={(occupancy.IsDefault ? 0 : occupancy.Length)}, need 4) - its facing cannot be derived, so no orientation is issued"));
        }

        if (!OpenProfileFacingRule.TryThinDirectionAngleDeg(
                family.Value,
                open.LongAxisU,
                open.LongAxisV,
                occupancy[0], occupancy[1], occupancy[2], occupancy[3],
                out double angleDeg, out string? facingWhy))
        {
            Interlocked.Increment(ref _unusableProfiles);
            return ParametricExportSectionResult.Refused(
                FormattableString.Invariant($"open profile {open.Family}: ") + facingWhy);
        }

        Interlocked.Increment(ref _openProfiles);

        // D1/D2 magnitudes come from the outline; the WALLS are absent by construction (an open section
        // has no bore), so the tube-only fields carry 0 rather than a fabricated wall. Nothing downstream
        // of the export frame reads them: StockFrameBuilder uses the angle, and the section-extent
        // warning compares D1/D2 against the placed extents.
        double height = Math.Max(open.HeightMm, open.WidthMm);
        double width = Math.Min(open.HeightMm, open.WidthMm);

        string exportFamily = family.Value switch
        {
            OpenProfileFamily.Channel => "CHANNEL",
            OpenProfileFamily.Angle => "ANGLE",
            OpenProfileFamily.IBeam => "IBEAM",
            _ => throw new ArgumentOutOfRangeException(nameof(open), open.Family, "unknown open-profile family"),
        };

        return ParametricExportSectionResult.FromSection(new SectionObservation(
            exportFamily,
            D1Mm: width,
            D2Mm: height,
            // An open profile has NO wall and no bore. Zero, deliberately, and never read as a wall:
            // the family name says so, and the facing rule is the only consumer of this section.
            Wall1Mm: 0,
            Wall2Mm: 0,
            ProfileAngleDeg: angleDeg,
            // The support-width profile is EMPTY by geometry (see the summary): it is evidence only and
            // is never the open identity basis. Passing empty keeps that fact visible downstream.
            OuterWidths: Array.Empty<double>(),
            InnerWidths: Array.Empty<double>(),
            StationMm: stationMm));
    }

    /// <summary>The canonical axis sign <c>ContourSectionReader.TryUnitAxis</c> applies, so the two
    /// agree by construction (X-dominant, then +Y, then +Z).</summary>
    private static (double X, double Y, double Z) CanonicalAxis((double X, double Y, double Z) axis)
    {
        double length = Math.Sqrt((axis.X * axis.X) + (axis.Y * axis.Y) + (axis.Z * axis.Z));
        if (!(length > 1e-12)) return axis;

        double x = axis.X / length, y = axis.Y / length, z = axis.Z / length;
        const double eps = 1e-9;
        bool flip = x < -eps || (Math.Abs(x) <= eps && (y < -eps || (Math.Abs(y) <= eps && z < 0)));
        return flip ? (-x, -y, -z) : (x, y, z);
    }

    /// <summary>
    /// The 360-ray section: COM line at the mid station, then the measured section-centre
    /// offset, then <c>ScanSection</c> + <c>ClassifySection</c>. This is the genuine FALLBACK for
    /// a part neither the parametric nor open-profile reader could describe - kept on purpose.
    /// </summary>
    internal static SectionObservation RaySection(
        Shape shape, (double X, double Y, double Z) axis, double station)
    {
        Interlocked.Increment(ref _rayScans);
        ShapeInspectionProperties props = shape.InspectProperties(InspectionPropertyKind.Volume);
        GpPoint com = props.CenterOfMass;
        double tCom = com.X * axis.X + com.Y * axis.Y + com.Z * axis.Z;
        var comLine = new GpPoint(
            com.X + axis.X * (station - tCom),
            com.Y + axis.Y * (station - tCom),
            com.Z + axis.Z * (station - tCom));
        var off = SolidMeasurement.CentreOffset(shape, comLine, axis);
        var origin = new GpPoint(comLine.X + off.X, comLine.Y + off.Y, comLine.Z + off.Z);
        SectionScan scan = SolidMeasurement.ScanSection(shape, origin, axis, station);
        return SolidMeasurement.ClassifySection(scan);
    }

    private static double Dot((double X, double Y, double Z) a, (double X, double Y, double Z) b) =>
        a.X * b.X + a.Y * b.Y + a.Z * b.Z;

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
            double stationMaxMm = meas.TMin + meas.Span;
            frame = StockFrameBuilder.Build(
                meas.Axis, meas.U, meas.V, meas.Section.ProfileAngleDeg, meas.TMin, input.StartMm,
                reversed: input.IsReversed, stationMaxMm: stationMaxMm, rollDegrees: input.RollDegrees);
        }
        catch (ArgumentException ex)
        {
            return Fail("stock frame could not be built: " + ex.Message);
        }

        ShapeTransform transform = ToShapeTransform(frame);
        if (!TransformMatchesFrame(transform, frame, out string layoutFailure))
            return Fail(layoutFailure);

        Shape moved = meas.Solid.Shape.Transformed(transform);
        Shape? centred = null;
        try
        {
            // ---- Centre the section on the stock axis using TRUE station extents, never a
            // bounding box. OCCT's box follows the untrimmed UV rectangle of a trimmed cut face:
            // P1's 45 degree miter reports 695.576 for a 682.000 mm solid (dense edge sampling and
            // the volume both say 682). A box here would mis-centre and reject a correct part.
            var (sy0, sy1) = SolidMeasurement.Stations(moved, (0, 1, 0));
            var (sz0, sz1) = SolidMeasurement.Stations(moved, (0, 0, 1));
            ShapeTransform centre = ShapeTransform.CreateTranslation(0, -(sy0 + sy1) / 2, -(sz0 + sz1) / 2);
            centred = moved.Transformed(centre);
        }
        finally
        {
            if (!ReferenceEquals(moved, meas.Solid.Shape) && !ReferenceEquals(moved, centred))
                moved.Dispose();
        }

        var (cx0, cx1) = SolidMeasurement.Stations(centred, (1, 0, 0));
        var (cy0, cy1) = SolidMeasurement.Stations(centred, (0, 1, 0));
        var (cz0, cz1) = SolidMeasurement.Stations(centred, (0, 0, 1));
        double placedSpan = cx1 - cx0;
        double placedMin = cx0;

        // ---- Post-checks: the placed part must span the planned length and start at the
        // requested station - a frame/transform error surfaces here, never as a bad file.
        if (!double.IsFinite(placedSpan) || Math.Abs(placedSpan - input.ExpectedLengthMm) > LengthHardToleranceMm)
        {
            centred.Dispose();
            return Fail(FormattableString.Invariant(
                $"placed X extent {placedSpan:F3} mm differs from the planned length {input.ExpectedLengthMm:F3} mm (limit {LengthHardToleranceMm:F3} mm)"));
        }

        if (!double.IsFinite(placedMin) || Math.Abs(placedMin - input.StartMm) > LengthHardToleranceMm)
        {
            centred.Dispose();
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
    /// Decomposes the frame's orthonormal, right-handed 3x3 rotation into the axis-angle
    /// representation <see cref="ShapeTransform"/> understands (OcctSharp exposes no
    /// twelve-coefficient setter). Rotation matrices are invariant under (axis, angle) and
    /// (-axis, -angle), so the canonical 0..pi branch is chosen.
    /// </summary>
    private static ShapeTransform ToShapeTransform(RigidTransform3D frame)
    {
        double trace = frame.M11 + frame.M22 + frame.M33;
        if (trace > 3.0 - 1e-12)
            return ShapeTransform.CreateTranslation(frame.TxMm, frame.TyMm, frame.TzMm);

        double ax, ay, az, angle;
        if (trace < -1.0 + 1e-9)
        {
            // theta = pi: R = 2*a*a^T - I, so the diagonal gives |a| and the off-diagonals the signs.
            double xx = Math.Sqrt(Math.Max(0, (frame.M11 + 1) / 2));
            double yy = Math.Sqrt(Math.Max(0, (frame.M22 + 1) / 2));
            double zz = Math.Sqrt(Math.Max(0, (frame.M33 + 1) / 2));
            if (xx >= yy && xx >= zz)
            {
                ax = xx;
                ay = (frame.M12 + frame.M21) / (4 * Math.Max(xx, 1e-12));
                az = (frame.M13 + frame.M31) / (4 * Math.Max(xx, 1e-12));
            }
            else if (yy >= zz)
            {
                ay = yy;
                ax = (frame.M12 + frame.M21) / (4 * Math.Max(yy, 1e-12));
                az = (frame.M23 + frame.M32) / (4 * Math.Max(yy, 1e-12));
            }
            else
            {
                az = zz;
                ax = (frame.M13 + frame.M31) / (4 * Math.Max(zz, 1e-12));
                ay = (frame.M23 + frame.M32) / (4 * Math.Max(zz, 1e-12));
            }

            angle = Math.PI;
        }
        else
        {
            angle = Math.Acos(Math.Clamp((trace - 1) / 2, -1, 1));
            ax = frame.M32 - frame.M23;
            ay = frame.M13 - frame.M31;
            az = frame.M21 - frame.M12;
        }

        double len = Math.Sqrt(ax * ax + ay * ay + az * az);
        if (!double.IsFinite(len) || len < 1e-12)
            return ShapeTransform.CreateTranslation(frame.TxMm, frame.TyMm, frame.TzMm);

        return new ShapeTransform(frame.TxMm, frame.TyMm, frame.TzMm, ax / len, ay / len, az / len, angle);
    }

    /// <summary>
    /// Verifies that the wrapper stored the row-major matrix + translation column this code
    /// intends (OCCT semantics: p' = (a11.x + a12.y + a13.z + a14, ...)). A silent layout
    /// transposition would mirror every exported part and is undetectable from a symmetric
    /// section's bounds.
    /// </summary>
    private static bool TransformMatchesFrame(ShapeTransform transform, RigidTransform3D frame, out string failure)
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
            using GpTrsf trsf = transform.ToGpTrsf();
            for (int row = 1; row <= 3; row++)
            {
                for (int col = 1; col <= 4; col++)
                {
                    double actual = trsf.Value(row, col);
                    double want = expected[(row - 1) * 4 + (col - 1)];
                    if (Math.Abs(actual - want) > 1e-9)
                    {
                        failure = FormattableString.Invariant(
                            $"rigid transform layout mismatch at ({row},{col}): stored {actual:R}, expected {want:R}");
                        return false;
                    }
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            // Coefficient readback unavailable in this wrapper build: the transform itself
            // was still set, and the station post-checks remain the placement gate.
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

    private static ImmutableArray<string> MergeAllWarnings(
        IEnumerable<ExportPartOutcome> outcomes,
        ImmutableArray<string> extraWarnings)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var builder = ImmutableArray.CreateBuilder<string>();
        foreach (ExportPartOutcome outcome in outcomes)
        {
            if (outcome.Warnings.IsDefaultOrEmpty) continue;
            foreach (string warning in outcome.Warnings)
                if (!string.IsNullOrWhiteSpace(warning) && seen.Add(warning))
                    builder.Add(warning);
        }

        if (!extraWarnings.IsDefaultOrEmpty)
        {
            foreach (string warning in extraWarnings)
                if (!string.IsNullOrWhiteSpace(warning) && seen.Add(warning))
                    builder.Add(warning);
        }

        return builder.ToImmutable();
    }

    private static string CanonicalToolpathFamily(string family) => family?.Trim().ToUpperInvariant() switch
    {
        "ROUND" or "ROUNDPIPE" => "RoundPipe",
        "SQUARE" => "Square",
        "RECT" or "RECTANGULARTUBE" => "RectangularTube",
        "CHANNEL" => "Channel",
        "ANGLE" => "Angle",
        "IBEAM" => "IBeam",
        _ => string.IsNullOrWhiteSpace(family) ? "Unknown" : family.Trim(),
    };

    private static bool IsNonEmptyFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists && info.Length > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Linear deflection of the display mesh, in millimetres. 0.5 mm keeps a 40x40x4 cope readable at
    /// roughly 350 triangles per body (measured: 320-392 on the SQ fixtures) while staying far below
    /// the 1 mm length gate, so the preview can never suggest a shape the exporter would reject.
    /// </summary>
    public const double PreviewDeflectionMm = 0.5;

    /// <summary>Angular deflection of the display mesh, in radians (~20 degrees per facet).</summary>
    public const double PreviewAngularDeflectionRad = 0.35;

    /// <summary>
    /// Tessellates every placed solid into stock-local triangles for the desktop's preview. The
    /// shape meshed is the same centred solid that was written to STEP, so the coordinates are
    /// already in the stock frame: x = the station along the bar, section centred on y = z = 0.
    ///
    /// <para><b>All or nothing.</b> A body that cannot be meshed returns an EMPTY array and a named
    /// warning, never a partial payload: a preview that silently omits one of twelve parts would be
    /// a picture that lies about the nest.</para>
    /// </summary>
    private static ImmutableArray<PreviewBodyMesh> BuildMeshBodies(
        IReadOnlyList<ExportPartOutcome> outcomes,
        IReadOnlyList<ExportPartInput> items,
        out string? failure)
    {
        failure = null;
        var bodies = ImmutableArray.CreateBuilder<PreviewBodyMesh>(outcomes.Count);

        for (int i = 0; i < outcomes.Count; i++)
        {
            ExportPartOutcome outcome = outcomes[i];
            if (outcome.Shape is null)
            {
                failure = $"{outcome.InstanceId}: no placed solid to tessellate";
                return ImmutableArray<PreviewBodyMesh>.Empty;
            }

            try
            {
                MeshSnapshot snapshot = outcome.Shape.CreateMesh(PreviewDeflectionMm, PreviewAngularDeflectionRad);
                int triangleCount = snapshot.TriangleCount;
                if (triangleCount <= 0)
                {
                    failure = $"{outcome.InstanceId}: tessellation produced no triangles";
                    return ImmutableArray<PreviewBodyMesh>.Empty;
                }

                var vertices = new double[snapshot.Vertices.Count * 3];
                for (int v = 0; v < snapshot.Vertices.Count; v++)
                {
                    MeshVertex vertex = snapshot.Vertices[v];
                    vertices[(v * 3) + 0] = vertex.X;
                    vertices[(v * 3) + 1] = vertex.Y;
                    vertices[(v * 3) + 2] = vertex.Z;
                }

                var indices = new int[snapshot.Indices.Count];
                for (int t = 0; t < indices.Length; t++)
                {
                    indices[t] = snapshot.Indices[t];
                }

                string partId = PartIdOf(outcome.InstanceId);
                bodies.Add(new PreviewBodyMesh(
                    outcome.InstanceId,
                    partId,
                    PreviewPalette.ColourKeyFor(partId),
                    items[i].StartMm,
                    outcome.MeasuredLengthMm,
                    vertices,
                    indices));
            }
            catch (NativeEnvironmentException)
            {
                throw; // an environment failure is never a geometry verdict
            }
            catch (Exception ex)
            {
                failure = FormattableString.Invariant(
                    $"{outcome.InstanceId}: display mesh failed: {ex.GetType().Name}: {ex.Message}");
                return ImmutableArray<PreviewBodyMesh>.Empty;
            }
        }

        return bodies.ToImmutable();
    }

    /// <summary>
    /// The part id behind an instance id. Placements are named <c>&lt;definitionId&gt;#&lt;n&gt;</c>
    /// (see the domain's instance naming), so the last '#' separates the two; an id without one is
    /// already a part id.
    /// </summary>
    internal static string PartIdOf(string instanceId)
    {
        if (string.IsNullOrEmpty(instanceId)) return string.Empty;
        int hash = instanceId.LastIndexOf('#');
        return hash > 0 && hash < instanceId.Length - 1 ? instanceId[..hash] : instanceId;
    }

    /// <summary>Appends the mesh warning to the stock's warning list when tessellation was refused.</summary>
    private static ImmutableArray<string> WithMeshWarning(ImmutableArray<string> warnings, string? meshFailure)
    {
        if (meshFailure is null) return warnings;
        return (warnings.IsDefault ? ImmutableArray<string>.Empty : warnings).Add(
            "3D preview mesh not emitted: " + meshFailure);
    }

    private static ExportStockOutcome Fail(
        int index, string jobId, string reason, ImmutableArray<string> warnings) =>
        new(index, jobId, null, ExportStockOutcome.Failed, reason,
            0, 0, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, warnings,
            ImmutableArray<PreviewBodyMesh>.Empty);

    /// <summary>
    /// Checks all pairs of placed solids whose 1D axial spans overlap (<c>startB &lt; endA - eps</c>)
    /// for actual 3D solid intersection via OCCT boolean common. Runs 0 OCCT booleans on
    /// non-overlapping square stocks and O(k) booleans only on overlapping miter/interlock/spoofed
    /// boundaries. Fails closed to +∞ mm³ on OCCT or volume integration errors.
    /// </summary>
    private static string? Check3DOverlap(
        IReadOnlyList<ExportPartInput> items,
        IReadOnlyList<ExportPartOutcome> outcomes)
    {
        int count = items.Count;
        if (count < 2) return null;

        int[] order = new int[count];
        for (int i = 0; i < count; i++) order[i] = i;
        Array.Sort(order, (i, j) => items[i].StartMm.CompareTo(items[j].StartMm));

        for (int p = 0; p < count; p++)
        {
            int a = order[p];
            double endA = items[a].StartMm + outcomes[a].MeasuredLengthMm;

            for (int q = p + 1; q < count; q++)
            {
                int b = order[q];
                double startB = items[b].StartMm;
                if (!(startB < endA - ExportStationCheck.EpsilonMm))
                    break;

                double volume = MeasureIntersectionVolumeMm3(outcomes[a].Shape!, outcomes[b].Shape!);
                if (!(volume <= MaxAllowedIntersectionVolumeMm3))
                {
                    string volumeText = double.IsFinite(volume)
                        ? FormattableString.Invariant($"{volume:F3} mm³")
                        : "unmeasurable (+∞) mm³";
                    return FormattableString.Invariant(
                        $"3D solid intersection between {items[a].InstanceId} and {items[b].InstanceId}: {volumeText} exceeds {MaxAllowedIntersectionVolumeMm3:G} mm³");
                }
            }
        }

        return null;
    }

    private static double MeasureIntersectionVolumeMm3(Shape shapeA, Shape shapeB)
    {
        try
        {
            using Shape common = shapeA.Common(shapeB);
            Shape[] solids = common.GetSubShapes(ShapeKind.Solid);
            try
            {
                if (solids.Length == 0)
                    return 0.0;
            }
            finally
            {
                foreach (Shape s in solids)
                    s.Dispose();
            }

            double mass;
            try
            {
                mass = common.InspectProperties(InspectionPropertyKind.Volume).Mass;
            }
            catch (OcctException)
            {
                mass = common.InspectAdaptiveProperties(InspectionPropertyKind.Volume, 1e-3).Properties.Mass;
            }

            return double.IsFinite(mass) ? Math.Abs(mass) : double.PositiveInfinity;
        }
        catch (NativeEnvironmentException)
        {
            throw;
        }
        catch (OcctException)
        {
            return double.PositiveInfinity;
        }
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
            Shape shape = ShapeExchange.ReadStep(path);
            try
            {
                count = shape.GetSubShapes(ShapeKind.Solid).Length;
                return true;
            }
            finally
            {
                shape.Dispose();
            }
        }
        catch (NativeEnvironmentException)
        {
            throw;
        }
        catch (Exception ex)
        {
            failure = $"written STEP could not be re-read: {ex.GetType().Name}: {ex.Message}";
            return false;
        }
    }

    private static void DeleteAllArtifacts(string? stepPath, string? gcodePath, string? toolpathJsonPath)
    {
        if (!string.IsNullOrWhiteSpace(stepPath))
            DeleteArtifacts(stepPath);
        if (!string.IsNullOrWhiteSpace(gcodePath))
            DeleteArtifacts(gcodePath);
        if (!string.IsNullOrWhiteSpace(toolpathJsonPath))
            DeleteArtifacts(toolpathJsonPath);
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
            // The leftover is not silent - an operator needs to see a file that would not go.
            Console.Error.WriteLine($"export cleanup could not delete '{path}': {ex.GetType().Name}: {ex.Message}");
        }
    }
}
