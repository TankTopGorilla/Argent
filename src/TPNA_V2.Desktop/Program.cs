namespace TPNA_V2.Desktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0 && string.Equals(args[0], "--smoke", StringComparison.OrdinalIgnoreCase))
        {
            // No window, no dispatcher: the smoke is the console-less end-to-end path.
            return SmokeRun.RunAsync(args[1..]).GetAwaiter().GetResult();
        }

        if (args.Contains("--selftest", StringComparer.OrdinalIgnoreCase))
        {
            return SelfTest.Run();
        }

        var app = new App();
        // App.xaml is empty, so the markup compiler emits no App.InitializeComponent();
        // WPF's own generated Main runs the app the same way. Revisit when App.xaml
        // starts carrying resources.
        return app.Run(new MainWindow());
    }
}
