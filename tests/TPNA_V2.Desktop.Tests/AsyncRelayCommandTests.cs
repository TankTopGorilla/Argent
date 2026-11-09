using System.Threading.Tasks;
using TPNA_V2.Desktop.Mvvm;

namespace TPNA_V2.Desktop.Tests;

public sealed class AsyncRelayCommandTests
{
    [Fact]
    public async Task Refuses_reentrant_execution_while_a_run_is_in_flight()
    {
        var started = 0;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var command = new AsyncRelayCommand(async () =>
        {
            started++;
            await gate.Task;
        });

        Task first = command.ExecuteAsync();

        Assert.True(command.IsExecuting);
        Assert.False(command.CanExecute(null));

        await command.ExecuteAsync();
        Assert.Equal(1, started);

        gate.SetResult();
        await first;

        Assert.False(command.IsExecuting);
        Assert.True(command.CanExecute(null));
    }
}
