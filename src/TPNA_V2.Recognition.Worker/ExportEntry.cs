using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using TPNA_V2.Geometry;
using TPNA_V2.Geometry.Export;
using TPNA_V2.Recognition.Isolation.Export;
using TPNA_V2.Recognition.Isolation.Protocol;

namespace TPNA_V2.Recognition.Worker;

/// <summary>
/// Child-process entry point for the isolated STEP export. All OCCT work — import, measure,
/// transform, compound, STEP write — happens in this process; a native fault kills only this
/// worker and the parent's <c>IsolatedExporter</c> reports a failed exchange.
///
/// <para><b>Launch contract</b> (the parent starts this executable WITHOUT a shell, arguments
/// as a list):</para>
/// <list type="bullet">
/// <item><c>--export &lt;request.json&gt; --response &lt;response.json&gt;</c> — absolute paths.</item>
/// <item>Exit 0: a validated response file was published atomically.</item>
/// <item>Exit 2: the request was missing/unreadable/out-of-contract, or the response would
/// exceed its size limit — NO response file, so the parent fails the whole batch.</item>
/// <item>Any other exit: abnormal fault — NO response file.</item>
/// </list>
///
/// <para><b>JIT-order rule.</b> <see cref="Run"/> itself touches no Occt type: it parses,
/// validates, calls <see cref="NativeLoader.Configure"/>, and only then calls
/// <see cref="RunStocks"/>, whose body is the first thing in this call path that references
/// Occt-bearing code. Loading the mixed-mode Occt.NET assembly resolves its native
/// dependencies against the process DLL search path, which Configure registers.</para>
/// </summary>
internal static class ExportEntry
{
    public static int Run(string requestPath, string responsePath)
    {
        if (string.IsNullOrEmpty(requestPath) || string.IsNullOrEmpty(responsePath))
        {
            Console.Error.WriteLine("usage: --export <request.json> --response <response.json>");
            return 2;
        }

        ExportRequest? request;
        try
        {
            var info = new FileInfo(requestPath);
            if (!info.Exists || info.Length == 0 || info.Length > ExportProtocol.MaxRequestBytes)
            {
                Console.Error.WriteLine("export request file missing, empty, or over MaxRequestBytes");
                return 2;
            }

            request = JsonSerializer.Deserialize<ExportRequest>(
                File.ReadAllBytes(requestPath), RecognitionProtocol.SharedOptions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.Error.WriteLine($"export request unreadable: {ex.GetType().Name}: {ex.Message}");
            return 2;
        }

        ImmutableArray<string> violations = ExportValidator.Validate(request);
        if (!violations.IsEmpty)
        {
            Console.Error.WriteLine("export request failed contract validation: " +
                                    string.Join("; ", violations));
            return 2;
        }

        // Native runtime registration MUST precede the first JIT of any method whose body
        // touches Occt types — RunStocks below is that method (never inline OCCT work here).
        NativeLoader.Configure();

        ExportResponse response = RunStocks(request!);

        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(response, RecognitionProtocol.SharedOptions);
        if (payload.Length > ExportProtocol.MaxResponseBytes)
        {
            Console.Error.WriteLine(
                $"export response of {payload.Length} bytes exceeds MaxResponseBytes " +
                $"({ExportProtocol.MaxResponseBytes})");
            return 2;
        }

        // Publish atomically: a torn write never lands under the final name.
        string tempPath = responsePath + ".tmp";
        File.WriteAllBytes(tempPath, payload);
        File.Move(tempPath, responsePath, overwrite: true);
        return 0;
    }

    /// <summary>The OCCT-bearing half: one stock file per requested stock, fail-closed per stock.</summary>
    private static ExportResponse RunStocks(ExportRequest request)
    {
        Directory.CreateDirectory(request.OutputDirectory);

        var results = new ExportStockResultDto[request.Stocks.Length];
        for (int s = 0; s < request.Stocks.Length; s++)
        {
            ExportStockDto stock = request.Stocks[s];
            string fileName = $"{Sanitize(stock.JobId)}_{stock.Index:000}.step";
            string path = Path.Combine(request.OutputDirectory, fileName);

            try
            {
                var items = new List<ExportPartInput>(stock.Items.Length);
                foreach (ExportItemDto item in stock.Items)
                    items.Add(new ExportPartInput(item.InstanceId, item.SourcePath, item.StartMm, item.ExpectedLengthMm));

                ExportStockOutcome outcome = PartExporter.WriteStock(
                    stock.Index, stock.JobId, path, items, stock.StockLengthMm);
                results[s] = ToWire(outcome);
            }
            catch (Exception ex)
            {
                // Managed failure inside one stock must not lose the rest of the batch — but
                // it must also never leave a plausible-looking file behind.
                DeleteQuietly(path);
                results[s] = new ExportStockResultDto(
                    stock.Index, stock.JobId, ExportProtocol.FailedStatus,
                    $"export threw {ex.GetType().Name}: {ex.Message}", null,
                    0, 0, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN,
                    Array.Empty<string>());
            }
        }

        return new ExportResponse(ExportProtocol.ProtocolVersion, request.CorrelationId, results);
    }

    private static ExportStockResultDto ToWire(ExportStockOutcome outcome) =>
        new(
            outcome.Index,
            outcome.JobId,
            outcome.Status,
            outcome.FailureReason,
            outcome.Path,
            outcome.PlacedCount,
            outcome.SolidCount,
            outcome.BBoxXMin, outcome.BBoxXMax,
            outcome.BBoxYMin, outcome.BBoxYMax,
            outcome.BBoxZMin, outcome.BBoxZMax,
            outcome.Warnings.IsDefault ? Array.Empty<string>() : outcome.Warnings.ToArray());

    /// <summary>
    /// File-name component safe on every Windows target: <c>[A-Za-z0-9._-]</c> only, runs of
    /// replaced characters collapsed to a single underscore. An all-replaced job id falls back
    /// to <c>job</c> so the file name is never empty.
    /// </summary>
    internal static string Sanitize(string jobId)
    {
        var builder = new StringBuilder(jobId.Length);
        bool lastReplaced = false;
        foreach (char c in jobId)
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
        return sanitized.Length == 0 ? "job" : sanitized;
    }

    private static void DeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup; the stock is reported failed either way.
        }
    }
}
