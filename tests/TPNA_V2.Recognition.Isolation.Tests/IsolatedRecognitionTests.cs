using System.Diagnostics;
using System.Text.RegularExpressions;
using TPNA_V2.Domain;
using TPNA_V2.Geometry.Mapping;

namespace TPNA_V2.Recognition.Isolation.Tests;

/// <summary>
/// Fast synthetic-worker tests for the process-isolated parent entry point
/// (<see cref="IsolatedPartRecognizer"/>): abnormal exit, timeout, cancellation, malformed
/// and truncated responses, correlation/version/id validation failures, stderr flooding,
/// start failures, and success-after-failure — all against the controlled
/// TPNA_V2.TestWorker stand-in (no OCCT, no CAD files). Real-OCCT worker behavior is
/// covered separately by the real-worker suite in the geometry integration tests.
///
/// <para>Every failure test asserts the two invariants of the reliability contract: a
/// failed request never yields a group-ready definition, and a worker/protocol/runtime
/// failure is never reported as evidence that the part's geometry is invalid.</para>
/// </summary>
public class IsolatedRecognitionTests
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    private static string TestWorkerPath =>
        Path.Combine(AppContext.BaseDirectory, "TPNA_V2.TestWorker.exe");

    private static Task<IReadOnlyList<RecognitionOutcome>> RunAsync(
        string directives,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default,
        int count = 1)
    {
        var recognizer = new IsolatedPartRecognizer(new IsolatedRecognitionOptions
        {
            WorkerPath = TestWorkerPath,
            Timeout = timeout ?? DefaultTimeout,
        });

        var parts = Enumerable.Range(1, count)
            .Select(i => (
                new PartDefinitionId($"SYN/{i}#1"),
                i == 1 ? directives : "ok",
                @"C:\parts\synthetic.step"))
            .ToArray();
        return recognizer.RecognizeBatchAsync(parts, cancellationToken);
    }

    private static void AssertNotGroupReady(RecognitionOutcome outcome)
    {
        Assert.True(outcome.Definition is null,
            $"a failed/abnormal request must never produce a group-ready definition (got {outcome.Definition?.GetType().Name})");
        Assert.True(outcome.IsReview);
        Assert.NotNull(outcome.ReviewReason);
    }

    // ---------------------------------------------------------------- success

    [Fact]
    public async Task SuccessfulRequestYieldsObservedGroupReadyDefinition()
    {
        IReadOnlyList<RecognitionOutcome> outcomes = await RunAsync("ok");
        RecognitionOutcome outcome = Assert.Single(outcomes);

        Assert.Equal(RecognitionStatus.Observed, outcome.Observation.Status);
        Assert.NotNull(outcome.Definition);
        Assert.Null(outcome.ReviewReason);
        Assert.False(outcome.IsReview);

        // Evidence was transported, and identity was minted parent-side from it.
        Assert.Contains("synthetic worker observation", outcome.Observation.Evidence);
        Assert.NotNull(outcome.Observation.Contour?.Identity);
        Assert.False(string.IsNullOrEmpty(outcome.Observation.Contour?.CanonicalForm));
        Assert.Equal(@"C:\parts\synthetic.step", outcome.Observation.SourcePath);
    }

    [Fact]
    public async Task ValidRequestSucceedsAfterAFailedOne()
    {
        IReadOnlyList<RecognitionOutcome> failed = await RunAsync("garbage");
        Assert.Equal(RecognitionStatus.ProtocolFailed, failed[0].Observation.Status);
        AssertNotGroupReady(failed[0]);

        IReadOnlyList<RecognitionOutcome> ok = await RunAsync("ok");
        RecognitionOutcome outcome = Assert.Single(ok);
        Assert.Equal(RecognitionStatus.Observed, outcome.Observation.Status);
        Assert.NotNull(outcome.Definition);
        Assert.False(outcome.IsReview);
    }

    // ---------------------------------------------------------- abnormal exit

    [Fact]
    public async Task AbnormalWorkerExitIsReportedAsCrashNotGeometry()
    {
        IReadOnlyList<RecognitionOutcome> outcomes = await RunAsync("exit:7");
        RecognitionOutcome outcome = Assert.Single(outcomes);

        Assert.Equal(RecognitionStatus.WorkerCrashed, outcome.Observation.Status);
        Assert.Contains("exit code 7", outcome.Observation.FailureReason);
        AssertNotGroupReady(outcome);
        // A crash says nothing about the part's geometry — the reason must not claim invalidity.
        Assert.DoesNotContain("geometry", outcome.ReviewReason!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task BatchFailureReportsEveryInputNeverSilentlyDropsOne()
    {
        IReadOnlyList<RecognitionOutcome> outcomes = await RunAsync("exit:7", count: 3);

        Assert.Equal(3, outcomes.Count);
        foreach (RecognitionOutcome outcome in outcomes)
        {
            Assert.Equal(RecognitionStatus.WorkerCrashed, outcome.Observation.Status);
            AssertNotGroupReady(outcome);
        }
    }

    // ---------------------------------------------------- timeout / cancellation

    [Fact]
    public async Task TimeoutTerminatesWorkerAndReportsWorkerTimeout()
    {
        var stopwatch = Stopwatch.StartNew();
        IReadOnlyList<RecognitionOutcome> outcomes =
            await RunAsync("hang", timeout: TimeSpan.FromSeconds(3));
        stopwatch.Stop();

        RecognitionOutcome outcome = Assert.Single(outcomes);
        Assert.Equal(RecognitionStatus.WorkerTimeout, outcome.Observation.Status);
        Assert.Contains("timeout", outcome.Observation.FailureReason);
        Assert.Contains("termination confirmed", outcome.Observation.FailureReason);
        AssertNotGroupReady(outcome);
        // Control must come back promptly after the kill — a hung child would run away.
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(25),
            $"expected prompt termination after the 3s timeout, took {stopwatch.Elapsed}");
    }

    [Fact]
    public async Task CancellationTerminatesWorkerAndReportsWorkerCancelled()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1200));
        IReadOnlyList<RecognitionOutcome> outcomes =
            await RunAsync("hang", timeout: TimeSpan.FromSeconds(60), cancellationToken: cts.Token);

        RecognitionOutcome outcome = Assert.Single(outcomes);
        Assert.Equal(RecognitionStatus.WorkerCancelled, outcome.Observation.Status);
        Assert.Contains("termination confirmed", outcome.Observation.FailureReason);
        AssertNotGroupReady(outcome);
    }

    [Fact]
    public async Task AlreadyCancelledTokenNeverStartsWorker()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        IReadOnlyList<RecognitionOutcome> outcomes =
            await RunAsync("ok", cancellationToken: cts.Token);

        RecognitionOutcome outcome = Assert.Single(outcomes);
        Assert.Equal(RecognitionStatus.WorkerCancelled, outcome.Observation.Status);
        AssertNotGroupReady(outcome);
    }

    // ---------------------------------------------------- protocol violations

    [Fact]
    public async Task GarbageResponseIsProtocolFailure()
    {
        IReadOnlyList<RecognitionOutcome> outcomes = await RunAsync("garbage");
        RecognitionOutcome outcome = Assert.Single(outcomes);

        Assert.Equal(RecognitionStatus.ProtocolFailed, outcome.Observation.Status);
        Assert.Contains("protocol validation", outcome.Observation.FailureReason);
        Assert.Contains("UnparseableJson", outcome.Observation.FailureReason);
        AssertNotGroupReady(outcome);
    }

    [Fact]
    public async Task TruncatedResponseIsProtocolFailure()
    {
        IReadOnlyList<RecognitionOutcome> outcomes = await RunAsync("truncated");
        RecognitionOutcome outcome = Assert.Single(outcomes);

        Assert.Equal(RecognitionStatus.ProtocolFailed, outcome.Observation.Status);
        Assert.Contains("protocol validation", outcome.Observation.FailureReason);
        AssertNotGroupReady(outcome);
    }

    [Fact]
    public async Task CleanExitWithoutResponseIsProtocolFailure()
    {
        IReadOnlyList<RecognitionOutcome> outcomes = await RunAsync("noresponse");
        RecognitionOutcome outcome = Assert.Single(outcomes);

        Assert.Equal(RecognitionStatus.ProtocolFailed, outcome.Observation.Status);
        Assert.Contains("exited cleanly but wrote no response", outcome.Observation.FailureReason);
        AssertNotGroupReady(outcome);
    }

    [Fact]
    public async Task WrongProtocolVersionIsProtocolFailure()
    {
        IReadOnlyList<RecognitionOutcome> outcomes = await RunAsync("badversion");
        RecognitionOutcome outcome = Assert.Single(outcomes);

        Assert.Equal(RecognitionStatus.ProtocolFailed, outcome.Observation.Status);
        Assert.Contains("VersionMismatch", outcome.Observation.FailureReason);
        AssertNotGroupReady(outcome);
    }

    [Fact]
    public async Task WrongCorrelationIdIsProtocolFailure()
    {
        IReadOnlyList<RecognitionOutcome> outcomes = await RunAsync("badrequestid");
        RecognitionOutcome outcome = Assert.Single(outcomes);

        Assert.Equal(RecognitionStatus.ProtocolFailed, outcome.Observation.Status);
        Assert.Contains("RequestIdMismatch", outcome.Observation.FailureReason);
        AssertNotGroupReady(outcome);
    }

    [Fact]
    public async Task MissingInputIdIsProtocolFailure()
    {
        IReadOnlyList<RecognitionOutcome> outcomes = await RunAsync("drop", count: 2);
        Assert.Equal(2, outcomes.Count);
        foreach (RecognitionOutcome outcome in outcomes)
        {
            Assert.Equal(RecognitionStatus.ProtocolFailed, outcome.Observation.Status);
            Assert.Contains("MissingInputIds", outcome.Observation.FailureReason);
            AssertNotGroupReady(outcome);
        }
    }

    [Fact]
    public async Task UnexpectedInputIdIsProtocolFailure()
    {
        IReadOnlyList<RecognitionOutcome> outcomes = await RunAsync("extra");
        RecognitionOutcome outcome = Assert.Single(outcomes);

        Assert.Equal(RecognitionStatus.ProtocolFailed, outcome.Observation.Status);
        Assert.Contains("UnexpectedInputIds", outcome.Observation.FailureReason);
        AssertNotGroupReady(outcome);
    }

    // ------------------------------------------------------------ environment

    [Fact]
    public async Task MissingWorkerExecutableIsStartFailureNotGeometry()
    {
        string missing = Path.Combine(Path.GetTempPath(), "tpna-definitely-missing-worker.exe");
        Assert.False(File.Exists(missing));

        var recognizer = new IsolatedPartRecognizer(new IsolatedRecognitionOptions
        {
            WorkerPath = missing,
            Timeout = DefaultTimeout,
        });
        IReadOnlyList<RecognitionOutcome> outcomes = await recognizer.RecognizeBatchAsync(
            new[] { (new PartDefinitionId("SYN/1#1"), "ok", @"C:\parts\synthetic.step") });

        RecognitionOutcome outcome = Assert.Single(outcomes);
        Assert.Equal(RecognitionStatus.WorkerStartFailed, outcome.Observation.Status);
        AssertNotGroupReady(outcome);
    }

    // ---------------------------------------------------------- stdio handling

    [Fact]
    public async Task StderrFloodDoesNotDeadlockParentOrWorker()
    {
        // The controlled worker writes 20k stderr lines BEFORE responding. If the parent did
        // not drain continuously the pipe would fill, the worker would block, and this call
        // would end in WorkerTimeout instead of Observed.
        IReadOnlyList<RecognitionOutcome> outcomes =
            await RunAsync("stderr-flood", timeout: TimeSpan.FromSeconds(60));
        RecognitionOutcome outcome = Assert.Single(outcomes);

        Assert.Equal(RecognitionStatus.Observed, outcome.Observation.Status);
        Assert.NotNull(outcome.Definition);
    }

    // ------------------------------------------- bounded shutdown (kill-refusal seam)

    [Fact]
    public async Task UnconfirmedTerminationIsReportedAndFilesRetainedUntilWorkerReaped()
    {
        int capturedPid = 0;
        var recognizer = new IsolatedPartRecognizer(new IsolatedRecognitionOptions
        {
            WorkerPath = TestWorkerPath,
            Timeout = TimeSpan.FromMilliseconds(500),
            ShutdownBudget = TimeSpan.FromMilliseconds(500),
        });
        // Controlled simulated kill failure: the seam captures the live worker's pid
        // instead of killing it. The parent must then report that termination could NOT be
        // confirmed — within the bounded shutdown budget, never an unbounded wait — and
        // must NOT delete files the still-running worker may be using. This test itself
        // reaps the worker afterwards, so no real orphan is left behind.
        recognizer.TerminateOverride = p => { capturedPid = p.Id; return false; };

        IReadOnlyList<RecognitionOutcome> outcomes = await recognizer.RecognizeBatchAsync(
            new[] { (new PartDefinitionId("SYN/1#1"), "hang", @"C:\parts\synthetic.step") });

        RecognitionOutcome outcome = Assert.Single(outcomes);
        Assert.Equal(RecognitionStatus.WorkerTimeout, outcome.Observation.Status);
        Assert.Contains("NOT CONFIRMED", outcome.Observation.FailureReason);
        Assert.Contains("may still be alive", outcome.Observation.FailureReason);
        Assert.Contains("retained at", outcome.Observation.FailureReason);
        AssertNotGroupReady(outcome);

        Assert.True(capturedPid != 0, "the seam must have seen the worker process");

        // Retained while the worker lived — now that we are about to reap it, verify and
        // then clean up ourselves.
        Match m = Regex.Match(outcome.Observation.FailureReason!, @"tpna-iso-[0-9a-f]+");
        Assert.True(m.Success, "the retained path must be reported to the operator");
        string retainedDir = Path.Combine(Path.GetTempPath(), m.Value);
        Assert.True(Directory.Exists(retainedDir),
            "temp files must be retained while the worker may still be using them");

        using Process reap = Process.GetProcessById(capturedPid);
        if (!reap.HasExited)
            reap.Kill(entireProcessTree: true);
        Assert.True(reap.WaitForExit(5000), "the test must reap the simulated-surviving worker");

        Directory.Delete(retainedDir, recursive: true);
    }

    // ------------------------------------------------------------- bounded output

    [Fact]
    public async Task NewlineFreeOutputCompletesWithoutDeadlock()
    {
        // The controlled worker writes 5 MB on stdout with NO newline before responding.
        // Line-based reading would buffer it all before a single callback; the fixed-size
        // chunk drain must keep emptying the pipe so the worker finishes and answers.
        IReadOnlyList<RecognitionOutcome> outcomes =
            await RunAsync("newline-free", timeout: TimeSpan.FromSeconds(60));
        RecognitionOutcome outcome = Assert.Single(outcomes);

        Assert.Equal(RecognitionStatus.Observed, outcome.Observation.Status);
        Assert.NotNull(outcome.Definition);
    }

    [Fact]
    public void RetainedStreamDiagnosticsAreBounded()
    {
        var collector = new IsolatedPartRecognizer.OutputCollector();
        collector.AppendChunk(new string('X', 5 * 1024 * 1024));   // one huge, newline-free chunk

        string? snapshot = collector.Snapshot();
        Assert.NotNull(snapshot);

        // Head + tail retention only — asserted on the actual retained text (a retention
        // bound, NOT a claim about peak memory, which was not measured).
        Assert.True(snapshot!.Length <= 2 * IsolatedPartRecognizer.StreamRetentionChars + 64,
            $"retained diagnostics were {snapshot.Length} chars — retention must stay bounded");
        Assert.Contains((5L * 1024 * 1024).ToString(), snapshot);   // the true total is still reported
    }

    // -------------------------------------- response + abnormal exit (explicit policy)

    [Fact]
    public async Task ValidResponseWithAbnormalExitIsRetainedWithExecutionDiagnostics()
    {
        // Documented policy: a fully validated response is retained even when the worker
        // exits abnormally afterwards — but the execution must never be presented as
        // clean: the abnormal exit code and the drained stderr ride along as evidence.
        IReadOnlyList<RecognitionOutcome> outcomes = await RunAsync("then-exit:9");
        RecognitionOutcome outcome = Assert.Single(outcomes);

        Assert.Equal(RecognitionStatus.Observed, outcome.Observation.Status);
        Assert.NotNull(outcome.Definition);
        Assert.False(outcome.IsReview);

        Assert.Contains(outcome.Observation.Evidence,
            e => e.Contains("exit code 9") && e.Contains("not a geometry verdict"));
        Assert.Contains(outcome.Observation.Evidence,
            e => e.Contains("test-worker: exiting abnormally"));   // drained stderr tail
    }

    [Fact]
    public async Task TruncatedResponseFailsClosedEvenWhenWorkerExitsAbnormally()
    {
        IReadOnlyList<RecognitionOutcome> outcomes = await RunAsync("truncated;then-exit:9");
        RecognitionOutcome outcome = Assert.Single(outcomes);

        Assert.Equal(RecognitionStatus.ProtocolFailed, outcome.Observation.Status);
        Assert.Contains("protocol validation", outcome.Observation.FailureReason);
        AssertNotGroupReady(outcome);
    }

    // -------------------------------------------------------- caller contract + mapping

    [Fact]
    public async Task DuplicateRequestIdsAreRejectedBeforeAnyWorkerIsLaunched()
    {
        var recognizer = new IsolatedPartRecognizer(new IsolatedRecognitionOptions
        {
            WorkerPath = TestWorkerPath,
            Timeout = DefaultTimeout,
        });
        var duplicates = new[]
        {
            (new PartDefinitionId("DUP/1"), "ok", @"C:\parts\a.step"),
            (new PartDefinitionId("DUP/1"), "ok", @"C:\parts\b.step"),
        };

        // Documented caller-contract behavior: duplicates are a caller programming error —
        // ArgumentException, thrown BEFORE staging/spawn, so no worker process is started.
        var ex = await Assert.ThrowsAsync<ArgumentException>(
            () => recognizer.RecognizeBatchAsync(duplicates));
        Assert.Contains("Duplicate part-definition id", ex.Message);
        Assert.Contains("no worker was launched", ex.Message);
    }

    [Fact]
    public async Task StructurallyValidButUnmappablePayloadFailsClosedAsProtocolFailure()
    {
        // 1e30 dimensions pass structural validation (finite, positive, 360 samples) and
        // only overflow the double→decimal domain conversion. The narrow mapping boundary
        // must turn that into ProtocolFailed with no group-ready definition — not an
        // escaping exception, and not a swallowed success.
        IReadOnlyList<RecognitionOutcome> outcomes = await RunAsync("huge-dims");
        RecognitionOutcome outcome = Assert.Single(outcomes);

        Assert.Equal(RecognitionStatus.ProtocolFailed, outcome.Observation.Status);
        Assert.Contains("could not be mapped", outcome.Observation.FailureReason);
        Assert.Contains("OverflowException", outcome.Observation.FailureReason);
        AssertNotGroupReady(outcome);
    }

    [Fact]
    public async Task ExitRacingCancellationAlwaysClassifiesExactlyOnce()
    {
        // The crash fires in ~100 ms while cancellation lands at ~2 ms: whichever side of
        // the race wins, exactly one valid classification must come back — never an
        // exception, never a group-ready definition, never an unclassified outcome.
        for (int i = 0; i < 5; i++)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(2));
            IReadOnlyList<RecognitionOutcome> outcomes = await RunAsync(
                "exit:7", timeout: TimeSpan.FromSeconds(10), cancellationToken: cts.Token);

            RecognitionOutcome outcome = Assert.Single(outcomes);
            Assert.Null(outcome.Definition);
            Assert.Contains(outcome.Observation.Status, new[]
            {
                RecognitionStatus.WorkerCancelled,
                RecognitionStatus.WorkerCrashed,
                RecognitionStatus.WorkerTimeout,
                RecognitionStatus.ProtocolFailed,
                RecognitionStatus.WorkerStartFailed,
            });
        }
    }
}
