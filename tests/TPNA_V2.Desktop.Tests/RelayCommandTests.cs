using TPNA_V2.Desktop.Mvvm;

namespace TPNA_V2.Desktop.Tests;

public sealed class RelayCommandTests
{
    [Fact]
    public void CanExecute_gates_Execute()
    {
        var executions = 0;
        var allowed = false;
        var command = new RelayCommand(() => executions++, () => allowed);

        Assert.False(command.CanExecute(null));
        command.Execute(null);
        Assert.Equal(0, executions);

        allowed = true;
        Assert.True(command.CanExecute(null));
        command.Execute(null);
        Assert.Equal(1, executions);
    }
}
