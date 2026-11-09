using System;
using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;
using TPNA_V2.Application;
using TPNA_V2.Desktop.ViewModels;

namespace TPNA_V2.Desktop.Tests;

public sealed class RunViewModelTests
{
    private static readonly PrototypeOptions Options = new(
        PartsDirectory: @"C:\parts",
        CuttingListPath: @"C:\parts.csv",
        StockLengthMm: 6000,
        StartGapMm: 0,
        InterPartGapMm: 3,
        RightClampDeadzoneMm: 0,
        Strategy: "best-fit",
        Format: "STEP",
        WorkerPath: "worker.exe",
        Timeout: TimeSpan.FromMinutes(1),
        OutputDirectory: @"C:\out");

    [Fact]
    public async Task Progress_reports_update_status_text()
    {
        var reported = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var vm = new RunViewModel(Options, async (_, _, progress) =>
        {
            progress!.Report(new RunProgress("recognizing", "19 parts"));
            reported.SetResult();
            await release.Task;
            return EmptyResult();
        });

        Task run = vm.RunAsync();
        await reported.Task;

        Assert.Contains("recognizing", vm.StatusText);
        Assert.Contains("19 parts", vm.StatusText);

        release.SetResult();
        await run;
    }

    [Fact]
    public async Task Cancel_requests_the_injected_token_and_finishes_cleanly()
    {
        var cancellation = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var vm = new RunViewModel(Options, async (_, token, _) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return EmptyResult();
        }, cancellation);

        Task run = vm.RunAsync();
        await started.Task;

        Assert.True(vm.IsRunning);
        Assert.True(vm.CancelCommand.CanExecute(null));

        vm.CancelCommand.Execute(null);

        Assert.True(cancellation.IsCancellationRequested);
        await run;

        Assert.True(vm.IsCancelled);
        Assert.False(vm.HasError);
        Assert.False(vm.IsRunning);
        Assert.True(vm.IsFinished);
        Assert.True(vm.BackCommand.CanExecute(null));
    }

    [Fact]
    public async Task Failing_runner_surfaces_the_message_instead_of_throwing()
    {
        var vm = new RunViewModel(
            Options,
            (_, _, _) => Task.FromException<PrototypeResult>(new InvalidOperationException("worker crashed")));

        await vm.RunAsync();

        Assert.True(vm.HasError);
        Assert.Equal("worker crashed", vm.ErrorMessage);
        Assert.False(vm.IsRunning);
        Assert.True(vm.IsFinished);
        Assert.True(vm.BackCommand.CanExecute(null));
    }

    [Fact]
    public async Task Successful_run_raises_completed_with_the_result()
    {
        PrototypeResult expected = EmptyResult();
        var vm = new RunViewModel(Options, (_, _, _) => Task.FromResult(expected));
        PrototypeResult? completed = null;
        vm.Completed += (_, result) => completed = result;

        await vm.RunAsync();

        Assert.Same(expected, completed);
        Assert.Same(expected, vm.Result);
        Assert.False(vm.HasError);
        Assert.False(vm.IsRunning);
    }

    private static PrototypeResult EmptyResult() => new(
        new PrototypeRunSettings("best-fit", 6000, 0, 3, 0, "STEP", 0),
        ImmutableArray<DefinitionReport>.Empty,
        ImmutableArray<JobReport>.Empty,
        ImmutableArray<BlockedDefinition>.Empty,
        ImmutableArray<string>.Empty);
}
