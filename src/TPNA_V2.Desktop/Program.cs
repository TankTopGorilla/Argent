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
        // App.xaml now carries the merged palette, so the generated InitializeComponent() has to run
        // or Application.Resources would be empty and every window-level StaticResource would throw.
        app.InitializeComponent();
        string? initialJobPath = args.Length > 0
            && !args[0].StartsWith("--", StringComparison.Ordinal)
            && System.IO.File.Exists(args[0])
            ? args[0]
            : null;
        return app.Run(new MainWindow(initialJobPath));
    }
}
