using System.Collections.Immutable;
using System.Text.Json;
using TPNA_V2.Domain;
using TPNA_V2.Geometry;
using TPNA_V2.Geometry.Diagnostics;
using TPNA_V2.Geometry.Mapping;
using TPNA_V2.Recognition.Isolation.Protocol;

namespace TPNA_V2.Recognition.Worker;

/// <summary>
/// Child-process entry point for process-isolated CAD recognition. ALL OCCT/native work
/// happens inside this process — a native fault kills only this worker; the parent
/// (IsolatedPartRecognizer) survives and classifies the abnormal exit as WorkerCrashed,
/// never as a geometry verdict.
///
/// <para>Launch contract (the parent starts this executable WITHOUT a shell, arguments as
/// a list):</para>
/// <list type="bullet">
/// <item><c>--request &lt;file&gt; --response &lt;file&gt;</c> — both absolute paths.</item>
/// <item>Exit 0: a valid response file was written (within size limits).</item>
/// <item>Exit 2: the request was missing/unreadable/unparseable/out-of-contract, or the
/// response would exceed a size limit — NO response file written; the parent classifies
/// this as ProtocolFailed.</item>
/// <item>Any other exit code: abnormal fault (unhandled exception, native AV) — NO
/// response file; the parent classifies this as WorkerCrashed with the exit code and the
/// drained stderr tail.</item>
/// </list>
///
/// <para>Protocol data is written ONLY to the response file (never stdout), and the
/// response is published by writing a sibling temp file then renaming it into place, so
/// the parent never sees a half-written file under the final name. stdout/stderr are left
/// to the native runtime; the parent drains both continuously so native output can never
/// corrupt a response or deadlock anyone.</para>
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            Phase2ADiag.Begin(); // Phase 2A diagnosis only; no-op unless TPNA_PHASE2A_DIAG=1
            return Run(args);
        }
        catch (Exception ex)
        {
            // Unexpected worker fault: no response file; the parent reports the non-zero
            // exit together with this stderr text as WorkerCrashed diagnostics.
            Console.Error.WriteLine($"worker fatal: {ex}");
            return 1;
        }
    }

    private static int Run(string[] args)
    {
        Phase2ADiag.Mark("run-enter");

        // Export mode is a separate protocol on the same child-process discipline: the whole
        // OCCT-bearing path lives in ExportEntry.RunStocks, JITted only after Configure.
        string? exportPath = GetOption(args, "--export");
        if (exportPath is not null)
            return ExportEntry.Run(exportPath, GetOption(args, "--response") ?? string.Empty);

        // Preview mode: ONE un-placed source part, meshed for the import dialog. A third protocol on
        // the same discipline; the payload file IS the response (see PartPreviewEntry).
        string? previewPath = GetOption(args, "--preview");
        if (previewPath is not null)
            return PartPreviewEntry.Run(previewPath, GetOption(args, "--response") ?? string.Empty);

        // Assembly split mode: decompose a multi-body STEP/IGES assembly into deduplicated single-solid
        // STEP files on the same child-process isolation discipline.
        string? splitAssemblyPath = GetOption(args, "--split-assembly");
        if (splitAssemblyPath is not null)
            return AssemblySplitEntry.Run(splitAssemblyPath, GetOption(args, "--response") ?? string.Empty);

        long tReq = Phase2ADiag.Ts();
        string? requestPath = GetOption(args, "--request");
        string? responsePath = GetOption(args, "--response");
        if (string.IsNullOrEmpty(requestPath) || string.IsNullOrEmpty(responsePath))
        {
            Console.Error.WriteLine("usage: --request <file> --response <file>");
            return 2;
        }

        // ---- Read + parse the request (bounded; contract failures exit 2, no response).
        RecognitionRequest? request;
        try
        {
            var info = new FileInfo(requestPath);
            if (!info.Exists || info.Length == 0 || info.Length > RecognitionProtocol.MaxRequestBytes)
            {
                Console.Error.WriteLine("request file missing, empty, or over MaxRequestBytes");
                return 2;
            }

            request = JsonSerializer.Deserialize<RecognitionRequest>(
                File.ReadAllBytes(requestPath), RecognitionProtocol.SharedOptions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.Error.WriteLine($"request unreadable: {ex.GetType().Name}: {ex.Message}");
            return 2;
        }

        if (request is null
            || !string.Equals(request.ProtocolVersion, RecognitionProtocol.ProtocolVersion, StringComparison.Ordinal)
            || string.IsNullOrEmpty(request.CorrelationId)
            || request.Inputs is null
            || request.Inputs.Length == 0)
        {
            Console.Error.WriteLine("request failed contract check (version/correlation/inputs)");
            return 2;
        }

        var parts = new List<(PartDefinitionId Id, string Name, string Path)>(request.Inputs.Length);
        foreach (PartRequestInput input in request.Inputs)
        {
            if (input is null || string.IsNullOrEmpty(input.PartDefinitionId) || string.IsNullOrEmpty(input.SourcePath))
                return 2;

            try
            {
                parts.Add((new PartDefinitionId(input.PartDefinitionId),
                    string.IsNullOrEmpty(input.Name) ? input.PartDefinitionId : input.Name,
                    input.SourcePath));
            }
            catch (ArgumentException ex)
            {
                Console.Error.WriteLine($"invalid part-definition id: {ex.Message}");
                return 2;
            }
        }

        Phase2ADiag.Leaf("w.requestRead+parse+contract", tReq);
        Phase2ADiag.Mark("observebatch-call");
        long tObserve = Phase2ADiag.Ts();

        // ---- Measure: every OCCT touchpoint runs here, inside this child process.
        IReadOnlyList<PartObservation> observations;
        try
        {
            observations = PartRecognizer.ObserveBatch(parts);
        }
        catch (NativeEnvironmentException ex)
        {
            // The native runtime cannot load: report an ENVIRONMENT failure for every input.
            // An environment failure is never a geometry verdict and yields no definitions.
            string reason = $"native CAD runtime unavailable: {ex.Message}";
            observations = parts.ConvertAll(p => Failed(p.Path, RecognitionStatus.EnvironmentFailed, reason));
        }

        Phase2ADiag.Sub("w.ObserveBatch(total)", tObserve);
        Phase2ADiag.Mark("observebatch-returned");

        // ---- Build the response: one result per input, request order.
        long tBuild = Phase2ADiag.Ts();
        var results = new PartRecognitionResult[parts.Count];
        for (int i = 0; i < parts.Count; i++)
            results[i] = ToWireResult(request.Inputs[i], observations[i]);

        var response = new RecognitionResponse(
            RecognitionProtocol.ProtocolVersion, request.CorrelationId, results);
        Phase2ADiag.Leaf("w.responseBuild", tBuild);

        long tSerialize = Phase2ADiag.Ts();
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(response, RecognitionProtocol.SharedOptions);
        Phase2ADiag.Leaf("w.responseSerialize", tSerialize);
        if (payload.Length > RecognitionProtocol.MaxResponseBytes)
        {
            Console.Error.WriteLine(
                $"response of {payload.Length} bytes exceeds MaxResponseBytes {RecognitionProtocol.MaxResponseBytes}");
            return 2;
        }

        // ---- Publish atomically: temp file + rename, so a torn write never lands under
        // the final name (a kill mid-write leaves only the .part sibling, and the parent's
        // validation rejects anything missing/invalid regardless).
        long tWrite = Phase2ADiag.Ts();
        string tempPath = responsePath + ".part";
        File.WriteAllBytes(tempPath, payload);
        File.Move(tempPath, responsePath, overwrite: true);
        Phase2ADiag.Leaf("w.responseWrite+Move", tWrite);
        Phase2ADiag.Mark("response-published");
        Phase2ADiag.Count("w.responseBytes", payload.Length);
        Phase2ADiag.WriteReport(Environment.GetEnvironmentVariable(Phase2ADiag.EnvFile) ?? string.Empty);
        return 0;
    }

    private static string? GetOption(string[] args, string option)
    {
        for (int i = 0; i + 1 < args.Length; i++)
            if (string.Equals(args[i], option, StringComparison.Ordinal))
                return args[i + 1];
        return null;
    }

    private static PartObservation Failed(string path, RecognitionStatus status, string reason) =>
        new(path, FormatOf(path), status, reason, null, null, null, false, null, null,
            ImmutableArray<string>.Empty);

    private static string FormatOf(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".igs" or ".iges" ? "IGES" : "STEP";

    private static PartRecognitionResult ToWireResult(PartRequestInput input, PartObservation o) =>
        new(
            input.PartDefinitionId,
            input.Name,
            input.SourcePath,
            o.Status.ToString(),
            o.FailureReason,
            o.Format,
            o.LengthMm,
            o.Section is null ? null : ToWireSection(o.Section),
            o.EndA is null ? null : ToWireEnd(o.EndA),
            o.EndB is null ? null : ToWireEnd(o.EndB),
            o.ContourSampleValid,
            o.Evidence.IsDefault ? Array.Empty<string>() : o.Evidence.ToArray())
        {
            OpenSection = o.OpenSection is null ? null : ToWireOpenSection(o.OpenSection),
            LeftEndCleanSpanMm = o.LeftEndCleanSpanMm,
            RightEndCleanSpanMm = o.RightEndCleanSpanMm,
        };

    /// <summary>
    /// Wire projection of an open profile. The measured LOOP is flattened to x,y pairs and carried
    /// verbatim: it is the identity basis, and the parent mints the identity from exactly these
    /// coordinates (see <see cref="OpenSectionWireDto.LoopMm"/> for why the raw loop and not the 360
    /// resample). Absent (not measured) stays absent, never an empty ring standing in for one.
    /// </summary>
    private static OpenSectionWireDto ToWireOpenSection(OpenSectionObservation s) =>
        new(s.Family, s.HeightMm, s.WidthMm, s.WebThicknessMm, s.FlangeThicknessMm,
            s.TaperDeg, s.ClearSpanMm, s.OuterWidths, s.StationMm,
            LoopMm: Flatten(s.LoopMm));

    /// <summary>Points → flat <c>[x0, y0, x1, y1, …]</c>; an absent/empty loop stays null.</summary>
    private static double[]? Flatten(ImmutableArray<(double X, double Y)> loop)
    {
        if (loop.IsDefaultOrEmpty)
            return null;

        var flat = new double[loop.Length * 2];
        for (int i = 0; i < loop.Length; i++)
        {
            flat[2 * i] = loop[i].X;
            flat[2 * i + 1] = loop[i].Y;
        }

        return flat;
    }

    private static SectionWireDto ToWireSection(SectionObservation s) =>
        new(s.Family, s.D1Mm, s.D2Mm, s.Wall1Mm, s.Wall2Mm, s.ProfileAngleDeg,
            s.OuterWidths, s.InnerWidths, s.StationMm);

    private static EndWireDto ToWireEnd(EndObservation e)
    {
        CutFaceRegionWireDto[] regions = e.Regions.IsDefault
            ? Array.Empty<CutFaceRegionWireDto>()
            : e.Regions.Select(r => new CutFaceRegionWireDto(r.NormalAngleDeg, r.AreaMm2)).ToArray();
        // The profile is a plain double[] on the wire: 360 samples for a solved planar end,
        // an empty array for a constant/unmeasured one (an absent profile is never an error).
        double[] profile = e.ProfileMm.IsDefault ? Array.Empty<double>() : e.ProfileMm.ToArray();
        return new EndWireDto(e.Kind, e.NormalAngleDeg, regions, e.Note,
            e.PlaneNormalX, e.PlaneNormalY, e.PlaneNormalZ, e.PlaneOffsetMm,
            profile, e.ProfileKind);
    }
}
