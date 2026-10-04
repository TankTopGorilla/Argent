using System.Text.Json;
using TPNA_V2.Recognition.Isolation.Protocol;

namespace TPNA_V2.TestWorker;

/// <summary>
/// CONTROLLED synthetic worker for parent/protocol tests — a stand-in for the production
/// TPNA_V2.Recognition.Worker with NO OCCT and no CAD files. Same CLI and exit-code
/// contract as the production worker; misbehavior is driven by directive tokens carried in
/// each input's <c>Name</c> field (semicolon-separated). This executable is test-only and
/// is never a substitute for the real-worker test suite.
///
/// <para>Directives:</para>
/// <list type="bullet">
/// <item><c>exit:N</c> — exit with code N before writing any response (synthetic crash).</item>
/// <item><c>then-exit:N</c> — write the response FIRST (valid/garbage/torn), then exit with
/// code N (response-then-abnormal-exit scenarios).</item>
/// <item><c>hang</c> — block forever until the parent's timeout/cancel kills the process.</item>
/// <item><c>garbage</c> — write a non-JSON response file, exit normally.</item>
/// <item><c>truncated</c> — write only the first third of a valid response, exit normally.</item>
/// <item><c>noresponse</c> — exit normally without writing any response file.</item>
/// <item><c>newline-free</c> — emit 5 MB on stdout with no newline before responding.</item>
/// <item><c>huge-dims</c> — respond with 1e30 section dimensions (passes structural
/// validation, overflows domain decimal conversion).</item>
/// <item><c>badversion</c> — respond with a wrong protocol version.</item>
/// <item><c>badrequestid</c> — respond with a wrong correlation id.</item>
/// <item><c>drop</c> — omit the result for the input carrying this token (missing id).</item>
/// <item><c>extra</c> — append a result for an id that was never requested.</item>
/// <item><c>stderr-flood</c> — emit 20k stderr lines before responding (drain/deadlock test).</item>
/// <item>no directive / anything else — respond successfully with a synthetic Observed part.</item>
/// </list>
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        string? requestPath = Opt(args, "--request");
        string? responsePath = Opt(args, "--response");
        if (string.IsNullOrEmpty(requestPath) || string.IsNullOrEmpty(responsePath))
            return 2;

        RecognitionRequest? request;
        try
        {
            var info = new FileInfo(requestPath);
            if (!info.Exists || info.Length == 0 || info.Length > RecognitionProtocol.MaxRequestBytes)
                return 2;
            request = JsonSerializer.Deserialize<RecognitionRequest>(
                File.ReadAllBytes(requestPath), RecognitionProtocol.SharedOptions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return 2;
        }

        if (request is null
            || !string.Equals(request.ProtocolVersion, RecognitionProtocol.ProtocolVersion, StringComparison.Ordinal)
            || string.IsNullOrEmpty(request.CorrelationId)
            || request.Inputs is null
            || request.Inputs.Length == 0)
            return 2;

        string[] tokens = request.Inputs
            .SelectMany(i => Tokenize(i.Name))
            .ToArray();

        // Deferred abnormal exit: applied AFTER the response file is fully written
        // (valid, garbage or torn — see the write sites below).
        int thenExit = 0;
        foreach (string token in tokens)
        {
            if (token.StartsWith("then-exit:", StringComparison.Ordinal) &&
                int.TryParse(token.AsSpan("then-exit:".Length), out int exitCode) && exitCode != 0)
            {
                thenExit = exitCode;
                break;
            }
        }

        bool hugeDims = tokens.Contains("huge-dims", StringComparer.Ordinal);

        // ---- Abnormal exit: no response, non-zero code (parent must classify, survive).
        foreach (string token in tokens)
        {
            if (token.StartsWith("exit:", StringComparison.Ordinal) &&
                int.TryParse(token.AsSpan("exit:".Length), out int code) &&
                code != 0)
            {
                Console.Error.WriteLine($"test-worker: simulated crash with exit code {code}");
                return code;
            }
        }

        // ---- Hang: block until killed by timeout or cancellation.
        if (tokens.Contains("hang", StringComparer.Ordinal))
            Thread.Sleep(Timeout.Infinite);

        // ---- Stderr flood BEFORE responding: a non-drained parent would block the pipe
        // here (the request would never be answered and the test would end in timeout).
        if (tokens.Contains("stderr-flood", StringComparer.Ordinal))
        {
            for (int i = 0; i < 20000; i++)
                Console.Error.WriteLine($"flood line {i}: the quick brown fox jumps over the lazy dog");
        }

        // ---- Substantial output with NO newline at all: line-based reading would
        // accumulate the whole thing before a single callback; the fixed-size chunk drain
        // must flow it and still answer the request.
        if (tokens.Contains("newline-free", StringComparer.Ordinal))
        {
            Console.Out.Write(new string('X', 5 * 1024 * 1024));
            Console.Out.Flush();
        }

        if (tokens.Contains("noresponse", StringComparer.Ordinal))
            return Finish(thenExit, "clean exit with no response file");

        bool badversion = tokens.Contains("badversion", StringComparer.Ordinal);
        bool badrequestid = tokens.Contains("badrequestid", StringComparer.Ordinal);
        bool extra = tokens.Contains("extra", StringComparer.Ordinal);

        var results = new List<PartRecognitionResult>(request.Inputs.Length);
        foreach (PartRequestInput input in request.Inputs)
        {
            // Drop only the input that carries the token — every other input still answers.
            if (Tokenize(input.Name).Contains("drop", StringComparer.Ordinal))
                continue;
            results.Add(Success(input, hugeDims));
        }

        if (extra)
            results.Add(Success(
                new PartRequestInput("unexpected#1", "Extra", "/parts/unexpected.step"), hugeDims));

        var response = new RecognitionResponse(
            badversion ? "tpna-recognition-v0" : RecognitionProtocol.ProtocolVersion,
            badrequestid ? request.CorrelationId + "-tampered" : request.CorrelationId,
            results.ToArray());
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(response, RecognitionProtocol.SharedOptions);

        if (tokens.Contains("garbage", StringComparer.Ordinal))
        {
            File.WriteAllText(responsePath, "this is not a response {{{");
            return Finish(thenExit, "garbage response written");
        }

        if (tokens.Contains("truncated", StringComparer.Ordinal))
        {
            File.WriteAllBytes(responsePath, payload.AsSpan(0, Math.Max(1, payload.Length / 3)).ToArray());
            return Finish(thenExit, "truncated response written");
        }

        File.WriteAllBytes(responsePath, payload);
        return Finish(thenExit, "valid response written");
    }

    /// <summary>Deferred-exit helper: reports the abnormal exit on stderr (captured by the
    /// parent's drain) and returns the requested code — 0 stays a clean exit.</summary>
    private static int Finish(int thenExit, string context)
    {
        if (thenExit == 0)
            return 0;

        Console.Error.WriteLine(
            $"test-worker: exiting abnormally with code {thenExit} after: {context}");
        return thenExit;
    }

    private static string[] Tokenize(string? name) =>
        (name ?? string.Empty).Split(';',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string? Opt(string[] args, string option)
    {
        for (int i = 0; i + 1 < args.Length; i++)
            if (string.Equals(args[i], option, StringComparison.Ordinal))
                return args[i + 1];
        return null;
    }

    /// <summary>A structurally valid synthetic observation: RECT 60x40x3.2 tube, square ends,
    /// uniform 360-ray profiles (outer 60 > inner 53.6 pointwise) so the parent's contour
    /// evidence assignment succeeds and a group-ready definition is produced. With
    /// <paramref name="hugeDims"/> the dimensions become 1e30 — still finite and positive,
    /// so they PASS structural validation and only the domain conversion (double → decimal)
    /// overflows, exercising the parent's narrow mapping-failure boundary.</summary>
    private static PartRecognitionResult Success(PartRequestInput input, bool hugeDims) =>
        new(
            input.PartDefinitionId,
            input.Name,
            input.SourcePath,
            "Observed",
            null,
            "STEP",
            100.0,
            new SectionWireDto("RECT",
                hugeDims ? 1e30 : 60.0,
                hugeDims ? 1e30 : 40.0,
                3.2, 3.2, 0.0,
                Enumerable.Repeat(60.0, 360).ToArray(),
                Enumerable.Repeat(53.6, 360).ToArray(),
                50.0),
            new EndWireDto("SQUARE", null, Array.Empty<CutFaceRegionWireDto>(), ""),
            new EndWireDto("SQUARE", null, Array.Empty<CutFaceRegionWireDto>(), ""),
            true,
            new[] { "synthetic worker observation" });
}
