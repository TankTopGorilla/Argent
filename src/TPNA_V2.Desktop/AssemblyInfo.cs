using System.Runtime.CompilerServices;

// Exposes internal orchestration seams (such as ShellViewModel.WriteRunOutputs) to the desktop
// test suite without widening the public surface.
[assembly: InternalsVisibleTo("TPNA_V2.Desktop.Tests")]
