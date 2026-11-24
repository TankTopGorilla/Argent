using System.Text.Json;
using TPNA_V2.Geometry;
using TPNA_V2.Geometry.Cad;
using TPNA_V2.Recognition.Isolation.Export;
using TPNA_V2.Recognition.Isolation.Protocol;

namespace TPNA_V2.Recognition.Worker;

/// <summary>
/// Child-process entry point for the isolated multi-body / weldment assembly splitter.
/// All OCCT work happens inside this child process; a native fault kills only this worker.
///
/// <para>Launch contract: <c>--split-assembly &lt;request.json&gt; --response &lt;response.json&gt;</c>.
/// Exit 0 = response published atomically; exit 2 = request contract error or response over
/// size limit (no response file written); any other exit = abnormal fault.</para>
/// </summary>
internal static class AssemblySplitEntry
{
    public static int Run(string requestPath, string responsePath)
    {
        if (string.IsNullOrEmpty(requestPath) || string.IsNullOrEmpty(responsePath))
        {
            Console.Error.WriteLine("usage: --split-assembly <request.json> --response <response.json>");
            return 2;
        }

        AssemblySplitRequest? request;
        try
        {
            var info = new FileInfo(requestPath);
            if (!info.Exists || info.Length == 0 || info.Length > AssemblySplitProtocol.MaxRequestBytes)
            {
                Console.Error.WriteLine("assembly split request file missing, empty, or over MaxRequestBytes");
                return 2;
            }

            request = JsonSerializer.Deserialize<AssemblySplitRequest>(
                File.ReadAllBytes(requestPath), RecognitionProtocol.SharedOptions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.Error.WriteLine($"assembly split request unreadable: {ex.GetType().Name}: {ex.Message}");
            return 2;
        }

        if (request is null
            || request.ProtocolVersion != AssemblySplitProtocol.ProtocolVersion
            || string.IsNullOrWhiteSpace(request.CorrelationId)
            || string.IsNullOrWhiteSpace(request.SourcePath)
            || string.IsNullOrWhiteSpace(request.OutputDirectory))
        {
            Console.Error.WriteLine("assembly split request failed contract check (version/correlation/paths)");
            return 2;
        }

        AssemblySplitResponse response = ExecuteSplit(request);

        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(response, RecognitionProtocol.SharedOptions);
        if (payload.Length > AssemblySplitProtocol.MaxResponseBytes)
        {
            Console.Error.WriteLine(
                $"assembly split response of {payload.Length} bytes exceeds MaxResponseBytes ({AssemblySplitProtocol.MaxResponseBytes})");
            return 2;
        }

        string tempPath = responsePath + ".tmp";
        File.WriteAllBytes(tempPath, payload);
        File.Move(tempPath, responsePath, overwrite: true);
        return 0;
    }

    private static AssemblySplitResponse ExecuteSplit(AssemblySplitRequest request)
    {
        try
        {
            SplitAssemblyResult result = AssemblySplitter.Split(request.SourcePath, request.OutputDirectory);
            SplitPartDto[] parts = result.Parts.IsDefaultOrEmpty
                ? Array.Empty<SplitPartDto>()
                : result.Parts.Select(p => new SplitPartDto(
                    p.Name, p.OutputPath, p.Quantity, p.VolumeMm3, p.SurfaceAreaMm2, p.LengthApproxMm)).ToArray();

            return new AssemblySplitResponse(
                AssemblySplitProtocol.ProtocolVersion,
                request.CorrelationId,
                result.Succeeded,
                result.TotalSolids,
                parts,
                result.FailureReason);
        }
        catch (NativeEnvironmentException ex)
        {
            return new AssemblySplitResponse(
                AssemblySplitProtocol.ProtocolVersion,
                request.CorrelationId,
                Succeeded: false,
                TotalSolids: 0,
                Parts: Array.Empty<SplitPartDto>(),
                FailureReason: $"native CAD runtime unavailable: {ex.Message}");
        }
    }
}
