using TPNA_V2.Desktop.Mvvm;

namespace TPNA_V2.Desktop.ViewModels;

/// <summary>Placeholder export screen; the phase that drives a real export arrives later.</summary>
public sealed class ExportViewModel : ObservableObject
{
    public string Headline => "Export";

    public string Detail => "Export options arrive in a later phase.";
}
