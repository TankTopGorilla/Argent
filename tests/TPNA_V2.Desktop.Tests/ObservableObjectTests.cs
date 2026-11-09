using System.Collections.Generic;
using TPNA_V2.Desktop.Mvvm;

namespace TPNA_V2.Desktop.Tests;

public sealed class ObservableObjectTests
{
    private sealed class Sample : ObservableObject
    {
        private string? _name;

        public string? Name
        {
            get => _name;
            set => SetProperty(ref _name, value);
        }
    }

    [Fact]
    public void SetProperty_raises_PropertyChanged_only_when_the_value_changes()
    {
        var sample = new Sample();
        var raised = new List<string?>();
        sample.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        sample.Name = "first";
        sample.Name = "first";

        Assert.Equal(new[] { nameof(Sample.Name) }, raised);
        Assert.Equal("first", sample.Name);
    }
}
